// Exercise our own embedded gauge agent with disposable simulated pages.
// No SDK, browser, simulator, network or actual input is used here.
import {readFile} from "node:fs/promises";
import assert from "node:assert/strict";
const source=await readFile(new URL("../host/GaugeAgent.js",import.meta.url),"utf8");
const run=new Function("document","location","innerWidth","innerHeight","MouseEvent","window","setTimeout","Date","SimVar","BaseInstrument","return ("+source+")");
const url="coui://html_UI/Pages/VCockpit/Core/VCockpit.html";
function fixture(wasm) {
  const events=[],timers=[];
  let now=0;
  function element(tagName){
    return {tagName,style:{},children:[],
      appendChild(c){this.children.push(c);c.parentNode=c.parentElement=this},
      removeChild(c){this.children.splice(this.children.indexOf(c),1);c.parentNode=c.parentElement=null},
      contains(c){for(let p=c;p;p=p.parentElement)if(p===this)return true;return false},
      dispatchEvent(e){events.push([tagName,e.type,e.clientX,e.clientY,e.buttons])}
    };
  }
  const body=element("BODY"),target=element(wasm?"WASM-SIM-CANVAS":"BUTTON");
  body.appendChild(target);
  let hit=target;
  if(wasm){hit=element("IMG");target.appendChild(hit)}
  const document={body,createElement:element,getElementById:id=>body.children.find(c=>c.id===id),elementFromPoint:()=>hit,
    querySelectorAll:()=>body.children.filter(c=>c.tagName==="WASM-SIM-CANVAS")};
  class Mouse {constructor(type,fields){Object.assign(this,fields,{type})}}
  const location={href:url};
  class BaseInstrument {}
  body.getElementsByTagName=()=>body.children;
  body.addInstrument=()=>body.appendChild(Object.assign(new BaseInstrument(),{instrumentIdentifier:"PFD",instrumentIndex:2}));
  const agent=run(document,location,400,300,Mouse,{},(fn,ms)=>timers.push({fn,due:now+ms}),{now:()=>now},
    {GetSimVarValue:()=>"Offline jet"},BaseInstrument);
  const tick=ms=>{now+=ms;for(const t of timers)if(t.fn&&t.due<=now){t.fn();t.fn=null}};
  const colors=[11,21,31,9,13,35,8,18,28,12,14,16];
  const send=(phase,x=201,y=27,w=400,h=300,code=colors,previous)=>agent(phase,w,h,x,y,code,previous);
  return {events,send,tick,location,body,colors,replace:()=>{hit=element("BUTTON");body.appendChild(hit)}};
}
{
  const {body,send,events}=fixture(true);
  body.children[0].getAttribute=name=>name==="gauge-name"?"PFD L":null;
  assert.deepEqual(JSON.parse(send(5)),["Offline jet",[["WASM-SIM-CANVAS","PFD L"]]]);
  assert.equal(send(6),1);
  assert.deepEqual(events,[]);
  const html=fixture(false);
  html.body.addInstrument();
  assert.deepEqual(JSON.parse(html.send(5)),["Offline jet",[["instrument","PFD",2]]]);
}
{
  const {events,send,tick,body,colors}=fixture(true);
  const fresh=colors.map(n=>n+1);
  assert.equal(send(5),1);
  assert.equal(send(1),0,"A recovery check must never send a hover");
  assert.equal(send(4),0);
  assert.equal(send(6),1);
  assert.equal(body.children.length,1);
  const recover=(call,prior)=>call(7,0,0,400,300,fresh,prior);
  assert.equal(recover(send,fresh),0,"Wrong page token");
  assert.equal(recover(fixture(true).send,colors),0,"Same-size reloaded document");
  assert.equal(recover(send,colors),1);
  assert.equal(body.children[1].style.left,"11px");
  tick(1900);
  assert.equal(body.children.length,1);
  body.children[0]={tagName:"WASM-SIM-CANVAS"};
  assert.equal(recover(send,colors),0,"Replacement instrument in same page");
  assert.deepEqual(events,[]);
  console.log("Recovery challenge, reload, canvas replacement, expiry and touch separation passed.");
}
for(const wasm of [true,false]){
  const {events,send,tick,location,body}=fixture(wasm);
  location.href="coui://html_UI/Pages/VCockpit/Core/VCockpitLogic.html";
  assert.equal(send(0),0);
  location.href=url;
  assert.equal(send(0,400),0);
  assert.equal(send(0,0,0,401),0);
  assert.equal(send(0),1);
  assert.equal(body.children[1].children.length,4);
  assert.equal(send(2),0,"A press without a hover is rejected");
  assert.equal(send(1),1);
  assert.equal(send(2),1);
  assert.equal(send(2),0,"Can't reuse a mark");
  tick(100);
  assert.deepEqual(events.map(e=>e[1]),["mouseover","mousemove","mousedown","mouseup","click"]);
  assert(events.every(e=>e[0]===(wasm?"WASM-SIM-CANVAS":"BUTTON")&&e[2]===201&&e[3]===27));
  assert.equal(body.children.length,1);
  assert.equal(send(0),1);
  tick(2000);
  assert.equal(body.children.length,1,"Automatic marker expiry");
  assert.equal(send(1),0);
  assert.equal(send(0),1);
  assert.equal(send(3),1);
  assert.equal(send(1),0,"Cleared mark cannot be used");
}
const switched=fixture(false);
switched.send(0);switched.send(1);switched.replace();
assert.equal(switched.send(2),0,"Reject changed DOM target after hover");
assert.equal(switched.events.length,2);
const cursor=fixture(true);
assert.equal(cursor.send(4),0,"Unmatched movement is ignored");
assert.equal(cursor.send(0),1);
for(let x=10;x<310;x+=10)assert.equal(cursor.send(4,x,80),1);
assert.equal(cursor.events.length,30);
assert.deepEqual(cursor.events.at(-1),["WASM-SIM-CANVAS","mousemove",300,80,0]);
assert(cursor.events.every(([,event,,,buttons])=>event==="mousemove" && buttons===0));
assert.equal(cursor.send(2),0,"Movement alone cannot authorize a click");
assert.equal(cursor.send(4,400,80),0);
cursor.tick(1801);
assert.equal(cursor.send(4),0,"Motion binding expires even if the cleanup timer is delayed");
cursor.tick(50);
assert.equal(cursor.body.children.length,1);
const continuous=fixture(true);
assert.equal(continuous.send(0),1);
for(let n=0;n<6;n++){
  continuous.tick(1000);
  assert.equal(continuous.send(4),1,"Sustained movement reuses a hidden tag");
  assert.equal(continuous.body.children[1].style.visibility,"hidden");
}
continuous.tick(1900);
assert.equal(continuous.body.children.length,1,"Idle movement expires without another event");
const other=fixture(false);
assert.equal(other.send(0),1);
assert.equal(other.send(4),0,"No passive movement on ordinary buttons");
assert.equal(other.events.length,0);
console.log("Movement-only canvas tracking, expiry and button isolation passed.");
console.log("Direct instrument event order, viewport, document checks, target changes and automatic cleanup passed.");
