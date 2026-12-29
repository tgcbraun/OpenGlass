// Synthetic X-Plane GPU throughput. No live simulator mapping or inputs.
import {spawn} from "node:child_process";
import {setTimeout as delay} from "node:timers/promises";
import assert from "node:assert/strict";
import {resolve} from "node:path";

const port=19845, base="http://127.0.0.1:"+port;
const host=spawn(resolve(process.argv[2]??"bin/OpenGlass.exe"),
  ["--offline-test","--headless","--port",String(port),"--xp-fps","30"],{windowsHide:true});
let output="",xp;
host.stdout.on("data",chunk=>output+=chunk);
host.stderr.pipe(process.stderr);
try {
  for(let i=0;i<100&&!output.includes("/#")&&host.exitCode===null;i++)await delay(80);
  const token=output.match(/19845\/#([0-9a-f]{24})/);
  assert(token,"host startup");
  const auth="?k="+token[1];
  const state=async()=>await (await fetch(base+"/state"+auth)).json();
  xp=spawn("xplane/build/Fixture.exe",[],{windowsHide:true});
  xp.stderr.pipe(process.stderr);
  for(const [command,prefix,total] of [["h","Q4XP",5],["e","E-Jet",7],["m","MD-11",10],["t","ToLiss",7],["j","A330-900",6],["C","CL650",9]]){
    xp.stdin.write(command);
    let views=[];
    for(let i=0;i<100 && views.length!==total;i++){
      await delay(80);
      views=(await state()).targets.filter(t=>t.hint.startsWith(prefix+" · ") && t.display &&
        (command!=="j" || (t.flags>>>17)>=90));
    }
    assert.equal(views.length,total);
    assert.equal((await state()).fps,12,"Keep the legacy X-Plane window and FlightFactor limit");
    for(const group of [views.slice(0,2),views]){
      const bytes=group.reduce((sum,t)=>sum+4*t.width*t.height,0);
      const counts=group.map(()=>0);
      const sockets=group.map((t,i)=>{
        const ws=new WebSocket(base.replace("http:","ws:")+"/stream"+auth+"&id="+t.id);
        ws.onmessage=e=>{
          if(typeof e.data!=="string")counts[i]++;
          if(ws.readyState===1)ws.send("1");
        };
        return ws;
      });
      try{
        await delay(550);
        counts.fill(0);
        let matched=false;
        const start=performance.now();
        for(let i=0;i<10;i++){
          await delay(200);
          const s=await state();
          assert.equal(s.diagnostics,0);
          if(s.regionCapture && s.readbackBytes===bytes) matched=true;
        }
        const elapsed=(performance.now()-start)/1000;
        console.log(prefix,group.length,bytes,"bytes, fps",counts.map(n=>(n/elapsed).toFixed(1)).join(", "));
        assert(matched,"Expected packed byte count for all subscribed views");
        assert(counts.every(n=>n>0),"A live viewer was starved");
      }finally{for(const socket of sockets)socket.close()}
      await delay(250);
    }
  }
  const exit=new Promise(resolve=>xp.once("exit",resolve));
  xp.stdin.write("q");
  assert.equal(await exit,0);
}finally{
  for(const p of [xp,host]) if(p && p.exitCode===null && !p.killed)p.kill();
}
