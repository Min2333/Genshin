'use strict';
const assert=require('node:assert/strict'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
let n=0,paused=0;
const team={list:()=>Array.from({length:n},(_,i)=>({p:{attributes:{tpPaused:i<paused?'1':'0'}}}))};
const controller=vm.runInNewContext(fs.readFileSync(path.join(__dirname,'../adaptive.js'),'utf8')+';Adaptive',{team,pref:()=>''});
function start(h=1080,fps=60){
 let enc={encodings:[{active:true,maxBitrate:6000000}]},frames=0,input=0,t=0;
 const sender={track:{kind:'video'},getParameters:()=>structuredClone(enc),setParameters:async obj=>{enc=obj}};
 const x={sfuVideo:{track:{sender}},profile:controller.profile({h,fps,rate:6000000}),captureHeight:h,peers:new Set(['server'])};
 return async(count,sent=fps,incoming=fps,repeat=1)=>{
  n=count-1;
  while(repeat-->0){
   frames+=sent;input+=incoming;t+=1000;
   const s={id:'v',kind:'video',type:'outbound-rtp',timestamp:t,framesSent:frames,packetsSent:frames,bytesSent:frames*1000};
   const meter=await controller.tick(x,[{stats:[s,{kind:'video',type:'media-source',frames:input}]}]);
   const e=enc.encodings[0];
   assert.equal(enc.degradationPreference,'maintain-resolution');
   assert.ok(meter.capFps===fps);
   assert.equal(Math.round(h/(e.scaleResolutionDownBy||1)),x.outputHeight);
   assert.ok(x.outputHeight>=Math.min(h,720));
  }
  return x.outputHeight;
 };
}
(async()=>{
 const tick=start();
 assert.equal(await tick(2,25,60,6),1080);
 assert.equal(await tick(3,1,1,8),1080);
 assert.equal(await tick(3,48),1080);
 assert.equal(await tick(3,52),1080);
 assert.equal(await tick(3,48,60,2),960);
 assert.equal(await tick(3,45,60,4),720);
 assert.equal(await tick(3,5,50,8),720);
 assert.equal(await tick(2,60,60,12),1080);
 assert.equal(await tick(4),960);
 assert.equal(await tick(5),720);
 assert.equal(await tick(9,55,60,24),720);
 paused=7;assert.equal(await tick(9,60,60,20),1080);paused=0;
 const ramp=start();
 assert.equal(await ramp(3,10,60,3),1080);
 assert.equal(await ramp(3,55,60,6),1080);
 assert.equal(await start()(3,10,60,5),720);
 assert.equal(await start()(3,50,60,28),1080);
 assert.equal(await start(1080,30)(4,30,30,5),960);
 assert.equal(await start(720)(7,8,60,5),720);
 assert.equal(await start(540)(6),540);
 console.log('PASS count, active motion, 50fps, severe overload, profile/floor, recovery, paused and small sources');
})().catch(e=>{console.error(e);process.exitCode=1});
