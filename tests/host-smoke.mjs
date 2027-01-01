// Exercise a published single-file host without starting the WARP executable.
import {spawn} from "node:child_process";
import assert from "node:assert/strict";
import {setTimeout as delay} from "node:timers/promises";
import {resolve} from "node:path";
import {readFile} from "node:fs/promises";
const exe=resolve(process.argv[2] || "bin/OpenGlass.exe");
async function checkFirstDisplay(script){
  const init=new Function("document","location","ResizeObserver","Option",script.split("setInterval(()=>{if(last")[0]+`
    let response,opened=0;
    const fetch=async()=>({ok:true,json:async()=>response});
    connect=()=>{opened++;ws={readyState:1,close(){}}};
    return async(local,targets,off=false)=>{
      if(off)select(0);
      response={local,targets,connected:true,shared:[],touch:[],tabletTouch:[]};
      await refresh();
      return [selected,opened,online];
    };`);
  function visit(){
    const elements={};
    const element=()=>({dataset:{},style:{},replaceChildren(){},add(){},getContext(){},setAttribute(){}});
    return init({body:{classList:{toggle(){}}},querySelector:element,createElement:element,getElementById:id=>elements[id]??=element()},
      {hash:"#fixture"},class{observe(){}},class{});
  }
  const single=[{id:12}],refresh=visit();
  assert.deepEqual(await refresh(false,[]),[0,0,true]);
  assert.deepEqual(await refresh(false,single),[12,1,true]);
  assert.deepEqual(await refresh(false,single,true),[0,1,true],"Respect Capture off");
  assert.deepEqual(await visit()(false,[...single,{id:13}]),[0,0,true]);
  assert.deepEqual(await visit()(false,[{id:12,paused:true}]),[0,0,true]);
  assert.deepEqual(await visit()(true,single),[0,0,true]);
  console.log("Tablet opens one shared display once and respects manual selection.");
}
// Drive the embedded browser's actual pointer handlers with a scaled canvas.
async function checkTouch(script,local,role){
  const calls=[],elements={},classes=new Set(["clean"]);
  const element=()=>({style:{},setAttribute(){},replaceChildren(){},setPointerCapture(){},
    getContext(){},getBoundingClientRect:()=>({left:25,top:50,width:300,height:150})});
  const document={querySelector:()=>element(),createElement:()=>element(),
    getElementById:id=>elements[id]??=element(),
    body:{classList:{contains:k=>classes.has(k),toggle:(k,on)=>on?classes.add(k):classes.delete(k)}}};
  const init=new Function("document","location","ResizeObserver","fetch",script.split("setInterval(()=>{if(last")[0]+`
    info={local:${local},connected:true,targets:[{id:12,flags:${role}<<17}],touch:[12],tabletTouch:[12],shared:[12]};
    info.simulator=info.targets[0].flags===0?'MSFS 2024':'X-Plane 12';
    online=true;selected=12;ws={readyState:1,viewer:"tablet"};last=performance.now();
    rendered=[250,0,240,100];controls();status();
    return {canvas,revoke:()=>{info.touch=[];controls();status()},
      omission:(change)=>{
        const t={id:12,width:128,height:128,flags:66844,updates:5};
        const crop=region=[2,2,64,64];
        original=info.local?{...t,session:1}:null;
        selected=12;ws={readyState:1,close(){}};info.session=1;
        info.targets=[{...t,id:13}];reconcile();status();
        const waiting=selected===12 && region===crop && canvas.hidden && !ws;
        info.targets=[{...t,...change}];info.session=change.session??1;reconcile();
        return [waiting,selected,region===crop];
      },
      gap:()=>{last=performance.now()-2400;status()},
      pause:()=>{checkedAt=performance.now();info.targets[0].paused=true;status();last-=5000;status()},
      resume:()=>{rendered=[250,0,240,100];last=performance.now();info.targets[0].paused=false;holdUntil=0;ws.readyState=1;status()},
      disconnect:()=>{ws.readyState=3;status()}};`);
  const {canvas,revoke,gap,resume,disconnect,pause,omission}=init(document,{hash:"#fixture"},class{observe(){}},
    async(path,opts)=>{calls.push([path,opts.method,opts.headers["X-OpenGlass"],opts.headers["X-OpenGlass-Viewer"]]);return {ok:true,status:204}});
  const point={clientX:175,clientY:98,pointerId:4,pointerType:"touch",isPrimary:true,button:0};
  const mouse={...point,pointerType:"mouse",buttons:0};
  const motion=()=>canvas.onpointermove(mouse);
  canvas.onpointermove({...point,buttons:0});
  canvas.onpointermove({...mouse,buttons:1});
  canvas.onpointermove({...mouse,clientX:325});
  assert.equal(calls.length,0,"Only a free mouse over live pixels can move the cursor");
  const moving=motion();
  for(let i=1;i<=30;i++)canvas.onpointermove({...mouse,clientX:175+i});
  await moving;
  assert.deepEqual(calls.splice(0),role===0?[
    ["/move/12/370/32?k=fixture","POST","touch","tablet"],
    ["/move/12/394/32?k=fixture","POST","touch","tablet"]]:[],"Keep only newest MSFS motion");
  if(role===0){
    const pending=motion();motion();canvas.onpointerleave();await pending;
    assert.equal(calls.splice(0).length,1,"Leave cancels queued movement");
    elements.crop.onclick();motion();elements.crop.onclick();
    assert.equal(calls.length,0,"No tracking during crop");
    resume();
  }
  const tap=async()=>{canvas.onpointerdown(point);await canvas.onpointerup(point)};
  assert.equal(elements.touch.textContent,"Touch on");
  assert(elements.note.textContent.includes(role===0?"Cockpit":role===43?"CHKL":"MFD"));
  elements.touch.onclick();
  resume();await motion();await tap();
  assert.equal(calls.length,0);
  elements.touch.onclick();
  await tap();
  canvas.onclick();
  assert(classes.has("clean"),"Touch must preserve fullscreen");
  assert.deepEqual(calls,[["/tap/12/370/32?k=fixture","POST","touch","tablet"]]);
  assert.equal(elements.tapMark.hidden,false);
  canvas.onpointerdown(point);gap();
  assert(elements.touch.disabled && canvas.hidden);
  resume();await canvas.onpointerup(point);
  gap();await motion();await tap();resume();
  assert.equal(calls.length,1,"Ignore stale and interrupted gestures");
  await tap();
  assert.equal(calls.length,2,"Touch resumes on the same live stream");
  canvas.onpointerdown(point);pause();await canvas.onpointerup(point);await tap();
  assert(!canvas.hidden && elements.wait.hidden && elements.touch.disabled && elements.crop.disabled);
  assert.equal(elements.link.className,"held");
  assert.equal(calls.length,2,"Frozen image cannot send input");
  disconnect();assert(canvas.hidden,"Connection loss clears the held frame");
  resume();assert.equal(elements.link.className,"live");
  canvas.onpointerdown(point);disconnect();resume();await canvas.onpointerup(point);
  assert.equal(elements.touch.textContent,"Touch on");
  assert.equal(calls.length,2,"Reconnect discards pending gesture");
  elements.touch.onclick();
  disconnect();resume();await tap();
  assert.equal(calls.length,2,"Retain opt-out through reconnect");
  elements.touch.onclick();
  canvas.onpointerdown(point);canvas.onpointermove({...point,clientX:210});await canvas.onpointerup(point);
  canvas.onpointerdown(point);canvas.onpointercancel();await canvas.onpointerup(point);
  canvas.onpointerdown(point);revoke();await canvas.onpointerup(point);await motion();
  assert.equal(calls.length,2);
  assert(elements.touch.hidden);
  if(role===0){
    assert.deepEqual(omission({updates:6}),local?[true,12,true]:[false,0,false]);
    if(local)for(const invalid of [{updates:4},{session:2},{width:256},{flags:66845}])
      assert.deepEqual(omission(invalid),[true,0,false],"Reject unsafe local browser recovery");
  }
  console.log("Browser touch, scaled crop, fullscreen, frame gap, disconnect, drag, cancel and revocation passed.");
}
const binary=await readFile(exe);
const pe=binary.readUInt32LE(0x3c);
assert.equal(binary.readUInt16LE(pe+24+68),2,"Windows GUI subsystem required for console-free startup");
const fallback=process.argv[3];
const options=[];
if(fallback){
  const launcher=await readFile(fallback,"utf8");
  const args=launcher.match(/^start "" "%~dp0OpenGlass\.exe" (--panels --fps 12 --xp-fps 30)$/m);
  assert(args,"Expected the standard MSFS fallback launcher with the original X-Plane rate");
  options.push(...args[1].split(" "));
}
const host=spawn(exe,["--offline-test","--headless","--port","19845",...options],{windowsHide:true});
let output="";
host.stdout.on("data",chunk=>output+=chunk);
host.stderr.pipe(process.stderr);
try {
  for(let n=0;n<100 && !output.includes("/#") && host.exitCode===null;n++) await delay(80);
  const match=output.match(/http:\/\/127\.0\.0\.1:19845\/#([0-9a-f]{24})/);
  assert(match,"Test host did not start");
  const base="http://127.0.0.1:19845";
  const auth="?k="+match[1];
  const html=await (await fetch(base)).text();
  assert(html.includes("OpenGlass attitude indicator") && !html.includes("{{OpenGlassIcon}}"));
  assert(html.includes("OpenGlass 0.3.8") && html.includes("Glass Cockpit DLSS Fix by IFreemz"));
  new Function(html.split("<script>")[1].split("</script>")[0]);
  await checkFirstDisplay(html.split("<script>")[1].split("</script>")[0]);
  for(const local of [true,false])for(const role of [43,49,0])
    await checkTouch(html.split("<script>")[1].split("</script>")[0],local,role);
  assert.equal((await fetch(base+"/state")).status,401);
  assert.equal((await fetch(base+"/state"+auth,{headers:{Origin:"http://example.invalid"}})).status,403);
  const state=await (await fetch(base+"/state"+auth)).json();
  assert.equal(state.fps,fallback?12:16,"Shared MSFS capture limit");
  assert.equal(state.xpFps,30,"Independent X-Plane plugin limit");
  assert.equal(state.simulator,"Waiting for simulator");
  assert(state.local && !state.lan && !state.connected && !state.targets.length && !state.shared.length);
  assert.equal((await fetch(base+"/frame/1"+auth)).status,403);
  assert.equal((await fetch(base+"/move/1/5/5"+auth,{method:"POST",headers:{"X-OpenGlass":"touch"}})).status,403);
  assert.equal((await fetch(base+"/share/1/true"+auth,{method:"POST"})).status,400);
  console.log("Published browser, session checks, loopback and disconnected permissions passed.");
} finally {
  if(host.exitCode===null)host.kill();
}
