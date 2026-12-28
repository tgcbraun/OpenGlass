// Published host + real OpenGL readback with synthetic XPLM callbacks.
import {spawn} from "node:child_process";
import assert from "node:assert/strict";
import {setTimeout as delay} from "node:timers/promises";
import {inflateSync} from "node:zlib";
import {resolve} from "node:path";

const timing=process.argv.includes("--xp-timing");
const toliss=process.argv.includes("--toliss");
const host=spawn(resolve(process.argv.slice(2).find(arg=>!arg.startsWith("--")) || "bin/OpenGlass.exe"),
  // Leave time to encode one-shot PNG batches before the next GPU tick.
  // xplane-rate.mjs separately exercises continuous 30 fps subscriptions.
  ["--offline-test","--lan","127.0.0.2","--headless","--port","19845","--xp-fps","8",
    ...(toliss?["--toliss"]:timing?["--xp-timing"]:[])],{windowsHide:true});
let output="",xp,msfs;
host.stdout.on("data",chunk=>output+=chunk);
host.stderr.pipe(process.stderr);
const base="http://127.0.0.1:19845";
let auth;
const state=async()=>await (await fetch(base+"/state"+auth)).json();
async function until(test,label){
  for(let n=0;n<(toliss?200:100);n++){
    if(xp && xp.exitCode!==null) throw Error("OpenGL fixture exited: "+xp.exitCode);
    const data=await state();
    if(test(data))return data;
    await delay(80);
  }
  throw Error(label+" "+JSON.stringify(await state()));
}
async function pixels(target,solid,bottom=solid){
  const res=await fetch(base+"/frame/"+target.id+auth+"&format=png");
  assert.equal(res.status,200);
  const bytes=Buffer.from(await res.arrayBuffer());
  assert.equal(bytes.readUInt32BE(16),target.width);
  assert.equal(bytes.readUInt32BE(20),target.height);
  assert.equal(bytes[24],8);
  const channels=({2:3,6:4})[bytes[25]];
  assert(channels);
  let chunks=[];
  for(let p=8;p<bytes.length;){
    const len=bytes.readUInt32BE(p);
    if(bytes.toString("ascii",p+4,p+8)==="IDAT")chunks.push(bytes.subarray(p+8,p+8+len));
    p+=12+len;
  }
  // Reverse the PNG filter at the left edge only (left and upper-left are zero).
  const data=inflateSync(Buffer.concat(chunks));
  const color=[0,0,0];
  for(let y=0;y<target.height;y++){
    const p=y*(target.width*channels+1),f=data[p];
    for(let i=0;i<3;i++)color[i]=(data[p+1+i]+(f<2?0:f===3?color[i]>>1:color[i]))&255;
    if(y===0||y===target.height-1)
      assert.deepEqual(color,(y===0?solid:bottom) ?? (y===0&&target.width>320?[255,0,0]:[0,0,255]));
  }
}
try {
  for(let i=0;i<100 && !output.includes("/#") && host.exitCode===null;i++)await delay(80);
  const match=output.match(/19845\/#([0-9a-f]{24})/);
  assert(match,"host startup");
  auth="?k="+match[1];
  assert.equal((await state()).simulator,"Waiting for simulator");
  xp=spawn("xplane/build/Fixture.exe",[],{windowsHide:true});
  xp.stderr.pipe(process.stderr);
  if(toliss){
    await until(d=>d.aircraft==="B738"&&d.targets.length===3,"normal callbacks");
    xp.stdin.write("u");
    const unrelated=await until(d=>d.aircraft==="A20N"&&d.targets.length===3,"unrelated A20N");
    assert.deepEqual(unrelated.toLissLayers,[]);
    assert.equal(unrelated.passes,259);
    xp.stdin.write("t");
    const checked=await until(d=>d.toLissLayers?.length===9&&
      d.toLissLayers.every(l=>l.frames===2),"full panel comparison");
    assert.equal(checked.passes,259|(1<<27)|(1<<28)|(1<<29)|(1<<30));
    assert.equal(checked.diagnostics,0);
    assert.deepEqual(checked.toLissLayers.map(l=>l.regions),[0,0,0,0,0,0,6,0,6]);
    await until(d=>d.status.includes("ToLiss panel · late lit"),"layer recommendation");
    assert.deepEqual(checked.shared,[]);
    await delay(800);
    const idle=(await state()).frames;
    await delay(550);
    assert.equal((await state()).frames,idle,"one-shot scan should stop");
    const raw=checked.targets.filter(t=>!t.hint.startsWith("ToLiss · "));
    const [, , , , ,startLit,startUnlit,endLit,endUnlit]=raw;
    assert.deepEqual(raw.slice(5,9).map(t=>t.hint),
      ["Before panel · lit","Before panel · unlit","After panel · lit","After panel · unlit"]);
    await pixels(startLit,[0,255,255]);
    await pixels(startUnlit,[0,0,255]);
    await pixels(endLit,[255,0,255]);
    await pixels(endUnlit,[255,0,0]);
    await pixels(raw[0],[0,0,0]);
    xp.stdin.write("b");
    const partial=await until(d=>d.diagnostics===256&&
      d.toLissLayers?.length===7&&d.toLissLayers.every(l=>l.frames===2),"panel exit unavailable");
    assert.deepEqual(partial.toLissLayers.map(l=>l.regions),[0,0,0,0,0,0,6]);
    assert.equal((await fetch(base+"/frame/"+endLit.id+auth)).status,403);
    xp.stdin.write("u");
    await until(d=>d.aircraft==="A20N"&&d.diagnostics===0&&d.targets.length===3&&
      d.toLissLayers?.length===0,"clear probe results on unload");
    console.log("ToLiss comparison, nested callbacks, partial registration, idle stop and reload passed");
  } else if(timing){
    for (const command of ["","s"]){
      const before=(await state()).targets[0]?.id;
      if(command)xp.stdin.write(command);
      const s=await until(d=>d.targets.length===5&&(!command||d.targets[0].id!==before),"timing catalog");
      assert.equal(s.passes,259|(1<<27)|(1<<28));
      assert.equal(s.diagnostics,0);
      const [lit,unlit,,earlyLit,earlyUnlit]=s.targets;
      assert.equal(earlyLit.hint,"Before gauges · lit");
      assert.equal(earlyUnlit.hint,"Before gauges · unlit");
      await pixels(earlyLit,[0,255,0]);
      await pixels(lit);
      await pixels(earlyUnlit,[255,255,0]);
      await pixels(unlit);
    }
    console.log("Opt-in pre-gauge colors, normal post-gauge colors and reload passed");
  } else {
  let lastId=0;
  for(const [command,code,width,height] of [["","B738",2048,2048],["4","A346",4096,4096],["7","B763",4090,2048]]){
    if(command)xp.stdin.write(command);
    const s=await until(d=>d.aircraft===code&&d.targets.length===3,"missing XP catalog");
    assert.equal(s.simulator,"X-Plane 12");
    assert.equal(s.diagnostics,0);
    assert.equal(s.passes,259); // lit, unlit, G1000 PFD 1
    assert.deepEqual(s.shared,[]);
    const [lit,unlit,pfd]=s.targets;
    assert(lit.display&&lit.hint.endsWith("· lit")&&unlit.hint.endsWith("unlit"));
    assert.equal(lit.width,width);
    assert.equal(lit.height,height);
    assert.equal(pfd.hint,"G1000 PFD · 1");
    assert.notEqual(lastId,lit.id);
    if(lastId)assert.equal((await fetch(base+"/frame/"+lastId+auth)).status,403);
    lastId=lit.id;
    await pixels(lit);
    if(!command){ await pixels(unlit); await pixels(pfd); }
    await until(s=>s.frames>0,"frame counter");
    assert.equal((await fetch(base+"/share/"+lastId+"/true"+auth,{method:"POST"})).status,200);
    assert((await state()).shared.includes(lastId));
    console.log("Synthetic XP",code,width,height,"colors, orientation and source lifecycle passed");
  }
  xp.stdin.write("s");
  const same=await until(s=>s.aircraft==="B763"&&s.targets.length===3&&s.targets[0].id!==lastId,"same-size reload");
  assert.deepEqual(same.shared,[]);
  assert.equal((await fetch(base+"/frame/"+lastId+auth)).status,403);
  xp.stdin.write("e");
  const ej=await until(s=>s.aircraft==="E175" && s.targets.length===10,"E-Jet views missing");
  const views=ej.targets.filter(t=>t.hint.startsWith("E-Jet · "));
  assert.deepEqual(views.map(t=>[t.hint.slice(8),t.width,t.height]),[
    ["PFD",746,1002],["MFD",746,1002],["EICAS",750,1002],["CDU",300,330],
    ["EFB",1024,768],["Standby",504,514],["Clock",306,312]]);
  const parent=ej.targets.find(t=>t.hint==="3D panel · lit");
  const tablet=new URL(output.match(/http:\/\/127\.0\.0\.2:\d+\/#\w+/)[0]);
  const remote=tablet.origin, key="?k="+tablet.hash.slice(1);
  assert.equal((await fetch(base+"/share/"+views[0].id+"/true"+auth,{method:"POST"})).status,200);
  assert.equal((await fetch(remote+"/frame/"+parent.id+key)).status,403);
  assert.equal((await fetch(remote+"/frame/"+views[1].id+key)).status,403);
  await Promise.all(views.map(t=>pixels(t,t.hint.endsWith("EFB")?[0,0,255]:[255,0,0])));
  const result=await until(s=>s.frames>0,"E-Jet readback");
  assert(result.frames<=2,"Named E-Jet crops should share one native capture");
  const tabletImage=await fetch(remote+"/frame/"+views[0].id+key+"&format=png");
  assert.equal(tabletImage.status,200);
  const bytes=Buffer.from(await tabletImage.arrayBuffer());
  assert.equal(bytes.readUInt32BE(16),746);
  assert.equal(bytes.readUInt32BE(20),1002);
  let jet=ej;
  for(const [command,code] of [["c","E190"],["d","E195"],["l","E19L"],["a","E170"],["s","E170"]]){
    // The test host validates touch like a live host but cannot write to X-Plane.
    const mfd=jet.targets.find(t=>t.hint==="E-Jet · MFD").id;
    const pfd=jet.targets.find(t=>t.hint==="E-Jet · PFD").id;
    const post=async(path,local=false)=>(await fetch((local?base:remote)+path+(local?auth:key),
      {method:"POST",headers:{"X-OpenGlass":"touch","X-OpenGlass-Viewer":"fixture"}})).status;
    const grant="/tablet-touch/"+mfd+"/true", plan="/tap/"+mfd+"/375/32";
    const remoteState=async()=>await (await fetch(remote+"/state"+key)).json();
    assert.deepEqual(jet.touch,[mfd]);
    assert.equal(await post(grant,true),403);
    assert.equal(await post("/share/"+mfd+"/true",true),200);
    assert.equal(await post(grant),403);
    assert.equal(await post("/tablet-touch/"+pfd+"/true",true),403);
    assert.deepEqual((await remoteState()).touch,[]);
    assert.equal(await post(plan),403);
    assert.equal(await post(grant,true),204);
    assert.equal(await post(plan),403,"Needs a live viewer");
    const stream=new WebSocket(remote.replace("http:","ws:")+"/stream"+key+"&id="+mfd+"&viewer=fixture");
    try {
      let images=0;
      await new Promise((resolve,reject)=>{
        const timer=setTimeout(()=>reject(Error("No MFD image")),4000);
        // The second binary frame proves the host processed the first ACK.
        // An idle keepalive or a single sent ACK cannot establish freshness.
        stream.onmessage=e=>{
          stream.send("1");
          if(typeof e.data!=="string" && ++images===2){clearTimeout(timer);resolve()}
        };
      });
      assert.deepEqual((await remoteState()).touch,[mfd]);
      assert.equal((await fetch(remote+plan+key,{method:"POST",headers:{"X-OpenGlass":"touch",
        "X-OpenGlass-Viewer":"other"}})).status,403,"Cannot use another viewer's menu");
      assert.equal(await post("/tap/"+mfd+"/300/550"),422);
      assert.equal(await post(plan),204);
      assert.equal(await post(plan),429);
      await delay(275);
      assert.equal(await post("/tap/"+mfd+"/210/111"),422,"Map closed");
      assert.equal(await post("/tap/"+mfd+"/678/453"),422,"Disabled maintenance row");
      assert.equal(await post("/tap/"+mfd+"/678/203"),204,"Systems Hydraulics");
      await delay(275);
      assert.equal(await post("/tap/"+mfd+"/40/758"),204,"Weather WX");
      if(command==="c"){
        xp.stdin.write("x");
        await until(s=>s.targets.some(t=>t.id===mfd && t.paused),"E-Jet camera pause");
        const stopped=images;
        const outside=await remoteState();
        assert.deepEqual(outside.targets.map(t=>[t.id,t.paused]),[[pfd,true],[mfd,true]]);
        assert.deepEqual(outside.touch,[]);
        assert.equal(await post(plan),403,"Paused MFD must not accept tablet input");
        await delay(3300);
        assert.equal(images,stopped,"Heartbeats must not replay old images");
        assert.equal(stream.readyState,1);
        xp.stdin.write("i");
        await until(s=>s.touch.includes(mfd) && images>=stopped+2,"Same tablet stream did not resume");
        assert.equal(await post(plan),204,"Input after fresh frames");
      }
      if(command==="d"){
        xp.stdin.write("x");
        const suspended=await until(s=>s.targets.some(t=>t.id===mfd && t.paused),"Pause before revoke");
        assert.deepEqual(suspended.tabletTouch,[mfd],"Owner can see suspended permission");
        assert.equal(await post("/tablet-touch/"+mfd+"/false",true),204);
        assert.equal(await post(grant,true),403,"Cannot grant input on a paused image");
        xp.stdin.write("i");
        await until(s=>s.touch.includes(mfd),"Resume after revocation");
        assert.deepEqual((await remoteState()).touch,[],"Revoked input must stay off on resume");
      } else assert.equal(await post("/tablet-touch/"+mfd+"/false",true),204);
      assert.equal(await post(plan),403);
      assert.equal(await post(grant,true),204);
      assert.equal(await post("/share/"+mfd+"/false",true),200);
      assert.equal((await fetch(base+"/share/"+mfd+"/true"+auth+"&touch=true",
        {method:"POST",headers:{"X-OpenGlass":"touch"}})).status,200);
      assert.deepEqual((await remoteState()).touch,[mfd]);
      assert.equal(await post("/share/"+mfd+"/false",true),200);
      assert.equal(await post("/share/"+mfd+"/true",true),200);
      assert.deepEqual((await remoteState()).touch,[]);
      assert.equal(await post(grant,true),204);
    } finally {stream.close()}
    xp.stdin.write(command);
    const previous=jet;
    jet=await until(s=>s.aircraft===code && s.targets.length===10 &&
      !s.targets.some(t=>t.id===mfd),"Stale MFD after loading "+code);
    assert.deepEqual(jet.shared,[]);
    assert.deepEqual(jet.tabletTouch,[]);
    assert.equal(await post(plan),403);
    assert.equal((await fetch(base+"/frame/"+pfd+auth)).status,403);
    console.log(previous.aircraft,"tablet touch, revoke and handover to",code,"passed");
  }
  console.log("E-Jet shared readback, seven views, LAN crop isolation and reload passed");
  xp.stdin.write("h");
  const q4=await until(s=>s.aircraft==="DH8D" && s.targets.length===9,"Q4XP displays missing");
  assert(q4.targets.some(t=>t.hint==="Q4XP panel · late lit" && t.xPlane));
  const dash=q4.targets.filter(t=>t.hint.startsWith("Q4XP · "));
  assert.deepEqual(dash.map(t=>t.hint.slice(7)),["Captain PFD","Captain MFD","Engine display",
    "First officer MFD","First officer PFD"]);
  assert(dash.every(t=>t.xPlane&&t.width===512&&t.height===691));
  assert.deepEqual(q4.touch,[]);
  assert.deepEqual(q4.shared,[]);
  assert.equal(q4.frames,0);
  await Promise.all(dash.map((t,i)=>pixels(t,i===1?[0,255,255]:[255,(i+1)*51,0],[0,(i+1)*51,255])));
  assert((await until(s=>s.frames>0,"Q4XP readback")).frames<=2,"Five crops share the 4K readback");
  const engine=dash[2].id;
  assert.equal((await fetch(base+"/share/"+engine+"/true"+auth,{method:"POST"})).status,200);
  assert.equal((await fetch(base+"/tablet-touch/"+engine+"/true"+auth,{method:"POST"})).status,403);
  const tabletQ4=await (await fetch(remote+"/state"+key)).json();
  assert.deepEqual(tabletQ4.targets.map(t=>t.id),[engine]);
  assert.deepEqual(tabletQ4.touch,[]);
  for(const other of q4.targets.filter(t=>t.id!==engine))
    assert.equal((await fetch(remote+"/frame/"+other.id+key)).status,403);
  const engineFrame=Buffer.from(await (await fetch(remote+"/frame/"+engine+key+"&format=png")).arrayBuffer());
  assert.deepEqual([engineFrame.readUInt32BE(16),engineFrame.readUInt32BE(20)],[512,691]);
  xp.stdin.write("x");
  const held=await until(s=>s.status.includes("External view") &&
    dash.every(d=>s.targets.some(t=>t.id===d.id && t.paused)) && s.shared.includes(engine),"camera pause");
  assert(!held.targets.find(t=>t.hint==="GNS 430 · 1").paused);
  assert.equal((await fetch(base+"/share/"+dash[0].id+"/true"+auth,{method:"POST"})).status,400);
  const heldTablet=await (await fetch(remote+"/state"+key)).json();
  assert.deepEqual(heldTablet.targets.map(t=>[t.id,t.paused]),[[engine,true]]);
  assert.equal((await fetch(base+"/frame/"+engine+auth)).status,504,"No frozen frame during a long exterior view");
  assert.equal((await state()).frames,held.frames);
  const gns=held.targets.find(t=>t.hint==="GNS 430 · 1");
  assert.equal((await fetch(base+"/frame/"+gns.id+auth)).status,200,"Independent avionics stay active");
  xp.stdin.write("i");
  const q4Resumed=await until(s=>dash.every(d=>s.targets.some(t=>t.id===d.id && !t.paused &&
    t.updates>d.updates)),"resume same panel slots");
  assert.deepEqual(q4Resumed.shared,[engine]);
  await pixels(dash[1],[0,255,255],[0,102,255]);
  assert.equal((await fetch(base+"/share/"+engine+"/true"+auth,{method:"POST"})).status,200);
  xp.stdin.write("s");
  const dashReload=await until(s=>s.aircraft==="DH8D" && s.targets.length===9 &&
    !s.targets.some(t=>t.id===engine),"Q4XP same-model reload");
  assert.deepEqual(dashReload.shared,[]);
  assert.equal((await fetch(base+"/frame/"+engine+auth)).status,403);
  console.log("Q4XP late map, five crops, exterior timeout, recovery, sharing and reload passed");
  xp.stdin.write("m");
  const md=await until(s=>s.aircraft==="MD11" && s.targets.length===14,"Rotate late panel missing");
  const rotate=md.targets.filter(t=>t.hint.startsWith("MD-11 · "));
  assert.deepEqual(rotate.map(t=>[t.hint.slice(8),t.width,t.height]),[
    ["Captain PFD",534,540],["Captain ND",535,540],["EAD",535,540],["SD",535,540],
    ["First officer ND",535,540],["First officer PFD",534,540],["Captain MCDU",291,240],
    ["First officer MCDU",291,240],["Center MCDU",291,241],["EFB",800,579]]);
  assert.deepEqual(md.touch,[]);
  assert.equal(md.frames,0);
  assert.equal(md.diagnostics,0);
  const sheet=md.targets.find(t=>t.hint==="Rotate panel · late lit");
  assert(sheet.xPlane);
  await Promise.all(rotate.map((t,i)=>pixels(t,[255,(i+1)*17,0])));
  const count=await until(s=>s.frames>0,"MD-11 readback");
  assert(count.frames<=2,"MD-11 crops should share one native capture");
  await pixels(md.targets.find(t=>t.hint==="3D panel · lit"),[0,0,0]);
  const captain=rotate[0].id;
  assert.equal((await fetch(base+"/share/"+captain+"/true"+auth,{method:"POST"})).status,200);
  assert.equal((await fetch(remote+"/frame/"+sheet.id+key)).status,403);
  assert.equal((await fetch(remote+"/frame/"+rotate[1].id+key)).status,403);
  const shared=await (await fetch(remote+"/state"+key)).json();
  assert.deepEqual(shared.targets.map(t=>t.id),[captain]);
  assert.deepEqual(shared.touch,[]);
  const crop=Buffer.from(await (await fetch(remote+"/frame/"+captain+key+"&format=png")).arrayBuffer());
  assert.deepEqual([crop.readUInt32BE(16),crop.readUInt32BE(20)],[534,540]);
  xp.stdin.write("s");
  const reloaded=await until(s=>s.aircraft==="MD11" && s.targets.length===14 &&
    !s.targets.some(t=>t.id===captain),"Rotate same-code reload");
  assert.deepEqual(reloaded.shared,[]);
  assert.equal((await fetch(base+"/frame/"+captain+auth)).status,403);
  console.log("Rotate late draw, ten view-only crops, shared readback, grants and reload passed");
  xp.stdin.write("K");
  await until(s=>s.aircraft==="CL60" && s.targets.length===3 &&
    !s.targets.some(t=>t.hint.startsWith("CL650")),"CL60 without Hot Start");
  xp.stdin.write("C");
  const cl=await until(s=>s.aircraft==="CL60" && s.targets.length===13,"Challenger displays missing");
  const clViews=cl.targets.filter(t=>t.hint.startsWith("CL650 · "));
  assert.deepEqual(clViews.map(t=>[t.hint.slice(8),t.width,t.height]),[
    ["Captain PFD",1534,2046],["Captain MFD",1534,2046],["First officer MFD",1534,2046],
    ["First officer PFD",1534,2046],["CDU 1",718,538],["CDU 2",718,538],["CDU 3",718,538],
    ["Standby",638,638],["Clock",505,510]]);
  assert(clViews.every(t=>t.display && t.xPlane));
  assert.deepEqual(cl.touch,[]);
  assert.equal(cl.frames,0);
  await Promise.all(clViews.map((t,i)=>pixels(t,[255,(i+1)*17,0],[0,(i+1)*17,255])));
  const pfd=clViews[0].id;
  assert.equal((await fetch(base+"/share/"+pfd+"/true"+auth,{method:"POST"})).status,200);
  assert.deepEqual((await (await fetch(remote+"/state"+key)).json()).targets.map(t=>t.id),[pfd]);
  assert.equal((await fetch(remote+"/frame/"+cl.targets.find(t=>t.hint==="CL650 panel · late lit").id+key)).status,403);
  xp.stdin.write("x");
  await until(s=>clViews.every(t=>s.targets.some(d=>t.id===d.id && d.paused)),"CL650 exterior");
  xp.stdin.write("i");
  await until(s=>clViews.every(t=>s.targets.some(d=>t.id===d.id && !d.paused)),"CL650 cockpit");
  await pixels(clViews[0],[255,17,0],[0,17,255]);
  xp.stdin.write("s");
  await until(s=>s.aircraft==="CL60" && s.targets.length===13 && !s.shared.length &&
    !s.targets.some(t=>t.id===pfd),"CL650 same-model reload");
  console.log("CL650 signature, auxiliary viewport, nine late displays, pause, recovery, isolation and reload passed");
  for (const [command,model] of [["H","A321"],["F","A21N"],["G","A319"]]) {
    xp.stdin.write(command);
    const unrelated=await until(s=>s.aircraft===model && s.targets.length===3,model+" without matching systems");
    assert(!unrelated.targets.some(t=>t.hint.startsWith("ToLiss")));
  }
  let prior=0;
  for (const [command,model,width] of [
    ["D","A319",748],["f","A319",498],["9","A319",748],
    ["1","A321",748],["f","A321",498],["V","A21N",498],["N","A21N",748],
    ["0","A320",748],["t","A20N",748],["f","A20N",498],["s","A20N",498],["w","A346",750]
  ]) {
    xp.stdin.write(command);
    const catalog=await until(s=>s.aircraft===model && s.targets[0]?.width===width &&
      s.targets[0].id!==prior && s.targets[0].hint==="ToLiss · Captain PFD","ToLiss timed source");
    const displays=catalog.targets.filter(t=>t.hint.startsWith("ToLiss · "));
    assert.deepEqual(displays.map(t=>t.hint.slice(9)),["Captain PFD","Captain ND","Upper ECAM",
      "Lower ECAM","First officer ND","First officer PFD","Standby"]);
    assert(displays.every(t=>t.xPlane&&t.display));
    assert.equal(catalog.diagnostics,0);
    assert.deepEqual(catalog.touch,[]);
    assert.deepEqual(catalog.shared,[]);
    if(prior) assert.equal((await fetch(base+"/frame/"+prior+auth)).status,403);
    prior=displays[0].id;
    await Promise.all(displays.map((t,i)=>pixels(t,[255,(i+1)*17,0],[0,(i+1)*17,255])));
    assert.equal((await fetch(base+"/share/"+prior+"/true"+auth,{method:"POST"})).status,200);
    const late=catalog.targets.find(t=>t.hint.startsWith("ToLiss panel · late lit"));
    assert.equal((await fetch(remote+"/frame/"+late.id+key)).status,403);
    assert.equal((await fetch(remote+"/frame/"+displays[1].id+key)).status,403);
    assert.equal((await fetch(base+"/tablet-touch/"+prior+"/true"+auth,{method:"POST",headers:{"X-OpenGlass":"touch"}})).status,403);
    if(command==="t" || command==="9" || command==="N"){
      await pixels(catalog.targets.find(t=>t.hint==="3D panel · lit"),[0,0,0]);
      xp.stdin.write("x");
      await until(s=>displays.every(d=>s.targets.some(t=>t.id===d.id && t.paused)),"ToLiss pause");
      xp.stdin.write("i");
      await until(s=>displays.every(d=>s.targets.some(t=>t.id===d.id && !t.paused)),"ToLiss resume");
      await pixels(displays[1],[255,34,0],[0,34,255]);
    }
  }
  console.log("ToLiss A319/A320/A20N/A321/A21N/A346 signatures, delayed startup, variant switch, crops, reload and LAN isolation passed");
  xp.stdin.write("k");
  await until(s=>s.aircraft==="A339" && s.targets.length===3,"A339 without ToLiss systems");
  xp.stdin.write("j");
  const airbus=await until(s=>s.aircraft==="A339" && s.targets.length===10,"A339 separate attachments");
  const units=airbus.targets.filter(t=>t.flags>>>17>=90);
  assert.equal(airbus.diagnostics,0);
  assert.deepEqual(airbus.touch,[]);
  assert.deepEqual(units.map(t=>t.hint),["Captain PFD","Captain ND","First officer PFD",
    "First officer ND","Upper ECAM","Lower ECAM"].map(n=>"A330-900 · "+n));
  assert(units.every(t=>t.width===750 && t.height===750));
  assert(units.every(t=>t.xPlane&&t.display));
  assert(!airbus.targets.some(t=>t.flags>>>17===89));
  assert.equal(airbus.frames,0);
  await Promise.all(units.map((t,i)=>pixels(t,[255,(i+1)*17,0],[0,(i+1)*17,255])));
  const du=units[0].id;
  assert.equal((await fetch(base+"/share/"+du+"/true"+auth,{method:"POST"})).status,200);
  assert.equal((await fetch(remote+"/frame/"+units[1].id+key)).status,403);
  const single=await fetch(remote+"/frame/"+du+key+"&format=png");
  assert.equal(single.status,200);
  assert.equal((await state()).readbackBytes,750*750*4);
  xp.stdin.write("x");
  await until(s=>units.every(d=>s.targets.some(t=>t.id===d.id && t.paused)),"A339 exterior");
  xp.stdin.write("i");
  await until(s=>units.every(d=>s.targets.some(t=>t.id===d.id && !t.paused)),"A339 return");
  await pixels(units[4],[255,85,0],[0,85,255]);
  xp.stdin.write("-");
  await until(s=>s.aircraft==="A339" && s.targets.length===4 && !s.shared.length &&
    !s.targets.some(t=>t.flags>>>17>=89),"A339 incomplete group removed");
  xp.stdin.write("+");
  const recovered=await until(s=>s.aircraft==="A339" && s.targets.length===10 &&
    !s.shared.length && !s.targets.some(t=>t.id===du),"A339 attachment restored");
  const replacement=recovered.targets.find(t=>t.flags>>>17===90);
  await pixels(replacement,[255,17,0],[0,17,255]);
  assert.equal((await fetch(base+"/share/"+replacement.id+"/true"+auth,{method:"POST"})).status,200);
  xp.stdin.write("s");
  await until(s=>s.aircraft==="A339" && s.targets.length===10 && !s.shared.length &&
    !s.targets.some(t=>t.id===replacement.id),"A339 reload");
  console.log("A339 custom screens, packed readback, exterior hold, isolation and reload passed");
  xp.stdin.write("7");
  await until(s=>s.aircraft==="B763" && s.targets.length===3,"leave MD-11");
  xp.stdin.write("n");
  const inaccessible=await until(s=>s.connected&&s.diagnostics===1&&s.passes===259,"missing framebuffer");
  assert.deepEqual(inaccessible.targets,[]);
  assert.equal(inaccessible.frames,0);
  xp.stdin.write("s");
  const resumed=await until(s=>s.aircraft==="B763"&&s.targets.length===3,"restored framebuffer");
  assert.equal((await fetch(base+"/share/"+resumed.targets[0].id+"/true"+auth,{method:"POST"})).status,200);
  console.log("Same-size reload and unavailable bridge framebuffer passed");
  if(process.argv.includes("--xp-only")){
    console.log("XP-only run. Skipping the MSFS WARP handover.");
  } else {
    // Hold XP while Direct connects, then fail over when XP's heartbeat expires.
    msfs=spawn("graphics/build/standalone-test/FlightSimulator2024.exe",["--warp"],{windowsHide:true});
    msfs.stderr.pipe(process.stderr);
    await delay(1400);
    assert.equal((await state()).simulator,"X-Plane 12");
    xp.stdin.write("p");
    const direct=await until(s=>s.simulator==="MSFS 2024"&&s.targets.length,"Direct failover");
    assert.deepEqual(direct.shared,[]);
    assert(direct.targets.every(t=>!t.xPlane));
    xp.stdin.write("r");
    await delay(600);
    assert.equal((await state()).simulator,"MSFS 2024");
    msfs.kill();
    await until(s=>s.simulator==="X-Plane 12"&&s.targets.length,"XP failover");
  }
  }
  const exit=new Promise(resolve=>xp.once("exit",resolve));
  xp.stdin.write("q");
  assert.equal(await exit,0);
  xp=null;
  await until(s=>!s.connected&&!s.targets.length,"Shutdown");
  console.log("X-Plane shutdown and plugin cleanup passed");
} finally {
  for(const p of [xp,msfs,host]) if(p && p.exitCode===null && !p.killed)p.kill();
}
