'use strict';
// One controller per publication. Only touch the existing video sender.
// All bitrates below are video targets, excluding audio and transport overhead.
const Adaptive=(()=>{
 const sessions=new WeakMap();
 const number=n=>Number.isFinite(n)&&n>0?n:0;
 // Settings use integer kbps. Snapshot the effective bps once, before SDK
 // publication, so a new viewer and the periodic controller use the same cap.
 function parseLimit(raw){
  const text=String(raw??'').trim();
  if(!text)return 0;
  if(!/^\d+$/.test(text))return null;
  const kbps=Number(text);
  return kbps===0||(kbps>=500&&kbps<=20000)?kbps:null;
 }
 function limit(){
  try{return parseLimit(pref('videoLimit'))??0}catch{return 0}
 }
 function read(){
  const input=ui.videoLimit;
  input.value=String(limit());
  input.setCustomValidity('');
  input.oninput=()=>input.setCustomValidity('');
 }
 function save(){
  const input=ui.videoLimit,kbps=input.validity.badInput?null:parseLimit(input.value);
  input.setCustomValidity('');
  if(kbps!==null){
   try{
    localStorage.setItem('tp_videoLimit',String(kbps));
    return true;
   }catch{input.setCustomValidity('码率上限保存失败，请重试。')}
  }else input.setCustomValidity('请输入 500 到 20000 的整数，填 0 或留空可恢复自动。');
  input.reportValidity();
  return false;
 }
 function profile(base){
  const videoLimit=limit(),rate=videoLimit?videoLimit*1000:base.rate;
  return {...base,videoLimit,locked:base.h===1080&&base.fps===60,rate};
 }
 // Use publisher count, never spectator count. One encoder feeds every viewer.
 // Keep the original capture intact so an upshift doesn't require reselecting a source.
 function chooseScale(p,x,stats,count){
  const sizes=[1080,960,720];
  const r=stats.find(t=>t.type==='outbound-rtp'&&t.kind==='video'&&t.active!==false);
  const camera=stats.find(t=>t.type==='media-source'&&t.kind==='video');
  const prev=p.scaleSample;
  p.scaleSample={r,camera};
  const source=x.captureHeight||camera?.height||p.sender?.track?.getSettings?.().height||0;
  if(x.profile.h!==1080||!source||source<=720)return {scale:1,height:source};
  const minLevel=count>=5?2:count>=4?1:0;
  p.level=Math.max(p.level||0,minLevel);
  // The bandwidth estimate ramps from zero when the sender first goes live.
  // Avoid treating these first frames as evidence of sustained overload.
  if(r&&Number.isFinite(r.timestamp)&&(p.origin===undefined||p.origin>r.timestamp||r.id!==prev?.r?.id))p.origin=r.timestamp;
  const warming=count===3&&Number.isFinite(p.origin)&&r?.timestamp-p.origin<4000;
  const dt=r?.timestamp-prev?.r?.timestamp;
  const input=camera?.frames-prev?.camera?.frames;
  const incoming=Number.isFinite(input)&&dt>0?input*1000/dt:x.captureFPS;
  const sent=(r?.framesSent-prev?.r?.framesSent)*1000/dt;
  const reliable=dt>500&&dt<3600&&r?.id===prev?.r?.id&&Number.isFinite(sent)&&sent>=0;
  if(x.paused||!reliable||warming){p.under=p.fast=0}
  else if(p.hold>0){p.hold--}
  else{
   // A still desktop should never be mistaken for an overloaded video encoder.
   const constrained=r.qualityLimitationReason==='cpu'||r.qualityLimitationReason==='bandwidth';
   const motion=incoming>=24||sent>=24||constrained&&incoming>5;
   p.under=count>=3&&motion&&sent<(x.profile.fps===60?50:25)?(p.under||0)+1:0;
   p.fast=(count<3||sent>=(x.profile.fps===60?55:28)&&!constrained)?(p.fast||0)+1:0;
   const severe=sent<x.profile.fps*.5;
   if(p.under>=(x.stable===false||severe?1:2)&&p.level<2){
    // A large shortfall warrants one keyframe at 720p instead of two rapid changes.
    p.level=severe?2:p.level+1;p.hold=1;p.under=p.fast=0;
   }
   else if(p.level>minLevel&&p.fast>=(count<3?3:x.stable===false?16:12)){
    p.level--;p.hold=4;p.under=p.fast=0;
   }
  }
  const height=Math.min(source,sizes[p.level]);
  return {height,scale:Math.max(1,source/height)};
 }
 function sample(p,stats,rate,smart){
  const v=stats.find(t=>t.type==='outbound-rtp'&&(t.kind||t.mediaType)==='video'&&t.active!==false);
  const old=p.prev;
  p.prev=v;
  if(!v||(old&&((v.timestamp!=null&&v.timestamp<=old.timestamp)||v.packetsSent<=old.packetsSent))){
   p.bad=p.good=0;return false;
  }
  if(!smart)return v.qualityLimitationReason==='cpu';
  const tr=stats.find(t=>t.type==='transport'&&t.selectedCandidatePairId&&(!v?.transportId||v.transportId===t.id));
  const pair=stats.find(t=>t.type==='candidate-pair'&&(tr?t.id===tr.selectedCandidatePairId:t.nominated&&t.state==='succeeded'));
  const remote=stats.find(t=>t.type==='remote-inbound-rtp'&&(v?.remoteId?t.id===v.remoteId:(t.kind||t.mediaType)==='video'));
  const sent=v.packetsSent-old?.packetsSent;
  const queue=sent>0?(v.totalPacketSendDelay-old.totalPacketSendDelay)/sent:0;
  const stale=remote?.timestamp!=null&&(remote.timestamp===p.report||Math.abs(v.timestamp-remote.timestamp)>6500);
  const loss=stale?0:remote?.fractionLost;
  p.report=remote?.timestamp;
  const rtt=number(pair?.currentRoundTripTime)||number(remote?.roundTripTime);
  if(rtt)p.base=p.base?Math.min(rtt,p.base*1.015):rtt;
  const bwe=number(pair?.availableOutgoingBitrate)||(v.qualityLimitationReason==='bandwidth'?number(v.targetBitrate):0);
  const target=p.target||rate;
  // A low frame rate on a static screen, or a distant peer alone, is not congestion.
  const used=8000*(v.bytesSent-old?.bytesSent)/(v.timestamp-old?.timestamp);
  const slow=bwe>0&&bwe<target*.82&&(!Number.isFinite(used)||used>=bwe*.65||v.qualityLimitationReason==='bandwidth');
  const queued=queue>.055||(v.qualityLimitationReason==='bandwidth'&&rtt>p.base+.08);
  // WebRTC already adapts to bandwidth. A falling estimate alone must not
  // permanently ratchet our own ceiling down, especially on a long RTT.
  const bad=queued&&(slow||loss>=.03||queue>.10)||(loss>=.075&&loss<=1);
  p.bad=bad?p.bad+1:0;p.good=bad?0:p.good+1;
  if(p.cool>0)p.cool--;
  if(p.bad>=3&&!p.cool){
   const cut=p.cap*(loss>=.15||queue>.15 ? .82 : .90);
   p.cap=Math.min(p.cap,Math.max(rate*.5,Math.floor(cut/25000)*25000));
   p.bad=0;p.cool=5;
  }else if(p.good>=3&&p.cap<rate){
   p.cap=Math.min(rate,p.cap+Math.max(100000,Math.round(rate*.18)));
   p.good=0;
  }
  return v.qualityLimitationReason==='cpu';
 }
 function guard(s,x,fps,encoderHot){
  const hot=x.cpuHot===true||encoderHot;
  if(x.profile.locked||fps===60&&x.multiActive||x.gameGuard===false||x.paused||!x.peers.size)s.level=s.heat=s.cool=0;
  else if(s.level===1&&!encoderHot&&hot)s.heat=s.cool=0;
  else{
   s.heat=hot?s.heat+1:0;s.cool=hot?0:s.cool+1;
   if(s.heat>=(s.level?8:5)){s.level=Math.min(2,s.level+1);s.heat=0}
   if(s.cool>=3){s.level=Math.max(0,s.level-1);s.cool=0}
  }
  const levels=fps===60?[60,50,45]:[30,27,24];
  return Math.max(1,levels[s.level]);
 }
 async function apply(p,x,capFps,controlRate){
  const sender=p.sender;
  const stable=x.profile.h>=720||x.stable!==false,lower=capFps<x.profile.fps;
  if(!controlRate&&!stable&&!lower&&!p.original)return true;
  if(!sender||!sender.getParameters||!sender.setParameters)return false;
  const request=[controlRate?p.target:'',lower?capFps:'',stable,x.profile.locked,p.scale].join('/');
  if(p.request===request){
   if(p.ok)return true;
   if(p.retry>0){p.retry--;return false}
  }
  p.request=request;
  try{
   const params=sender.getParameters(),enc=params.encodings;
   if(enc?.length!==1||enc[0].active===false)throw Error();
   const e=enc[0];
   // Remember only the settings currently owned by enabled features.
   const base={...p.original};
   let changed=false;
   function set(obj,key,enabled,value){
    if(enabled){
     if(!(key in base))base[key]=obj[key];
     if(number(base[key]))value=Math.min(base[key],value);
    }else{
     if(!(key in base))return;
     value=base[key];delete base[key];
    }
    if(obj[key]===value)return;
    if(value===undefined)delete obj[key];else obj[key]=value;
    changed=true;
   }
   if(x.profile.h===1080&&p.scale>=1&&(e.scaleResolutionDownBy||1)!==p.scale){
    e.scaleResolutionDownBy=p.scale;changed=true;
   }
   set(e,'maxBitrate',controlRate,p.target);
   set(e,'maxFramerate',lower||x.profile.locked===true,capFps);
   set(params,'degradationPreference',stable,'maintain-resolution');
   if(changed&&sender.track?.kind==='video')await sender.setParameters(params);
   p.original=Object.keys(base).length?base:null;
   p.ok=true;
  }catch{p.ok=false;p.retry=4}
  return p.ok;
 }
 async function run(s,x,peers){
  const {rate,fps}=x.profile,smart=x.smart!==false;
  const sender=x.sfuVideo?.track?.sender;
  if(!s.lane||s.lane.sender!==sender)s.lane={sender,cap:rate,bad:0,good:0};
  const p=s.lane;
  const count=1+team.list().filter(m=>m.p?.attributes?.tpPaused!=='1').length;
  x.multiActive=count>=3;
  const target=chooseScale(p,x,peers[0]?.stats||[],count);
  p.scale=target.scale;
  const hot=!x.paused&&sample(p,peers[0]?.stats||[],rate,smart&&!x.profile.locked);
  const capFps=guard(s,x,fps,hot);
  const budget=smart?Math.floor(number(+x.uploadMbps)*1e6):0;
  const scaledRate=fps===60?(target.height<=720?3400000:4700000):(target.height<=720?2100000:3100000);
  const cap=p.scale>1&&!x.profile.videoLimit?scaledRate:rate;
  p.target=Math.min(p.cap,budget||rate,cap);
  const applied=await apply(p,x,capFps,true);
  const notes=[];
  x.outputHeight=applied?target.height:0;
  if(applied&&p.scale>1)notes.push('多人保帧 · '+target.height+'p');
  if(capFps<fps)notes.push('游戏保护 '+capFps+' 帧');
  if(!applied)notes.push('部分限制未生效');
  if(p.cap<rate)notes.push('上行拥塞，降低码率');
  return {capFps,totalBps:p.target,reason:notes.join(' · '),limited:p.cap<rate,unsupported:!applied};
 }
 function tick(x,peers=[]){
  let s=sessions.get(x);
  if(!s){s={level:0,heat:0,cool:0};sessions.set(x,s)}
  if(!s.work)s.work=run(s,x,peers).finally(()=>{s.work=null});
  return s.work;
 }
 return {read,save,limit,profile,tick,stop:x=>sessions.delete(x)};
})();
