'use strict';
// Reuse the current stats poll. No second RTC polling loop or saved connection log.
const Meter=(()=>{
 const states=new WeakMap(),keys=['stable','gameGuard','smart'];
 let shown=null;
 const num=Number.isFinite;
 function options(){
  const raw=pref('uploadMbps')||'0';
  const uploadMbps=[...ui.uploadMbps.options].some(o=>o.value===raw)?Number(raw):0;
  return {stable:pref('stable')!=='0',gameGuard:pref('gameGuard')!=='0',smart:pref('smart')!=='0',uploadMbps};
 }
 function read(){
  const o=options();
  for(const name of keys)ui[name].checked=o[name];
  ui.uploadMbps.value=String(o.uploadMbps);ui.uploadMbps.disabled=!o.smart;
 }
 function save(){
  for(const name of keys)localStorage.setItem('tp_'+name,ui[name].checked?'1':'0');
  localStorage.setItem('tp_uploadMbps',ui.uploadMbps.value);
  choose(selected);
 }
 function fold(open){
  ui.meter.hidden=!open;
  ui.statsToggle.setAttribute('aria-expanded',String(!!open));
  ui.statsToggle.title=open?'收起网络和性能数据':'查看网络和性能数据';
 }
 function init(){
  ui.smart.onchange=()=>{ui.uploadMbps.disabled=!ui.smart.checked};
  ui.statsToggle.onclick=()=>{if(current?.ready){fold(ui.meter.hidden);render(current)}};
  fold(false);
 }
 function sample(x,peers,policy){
  const host=x.role==='share';
  const record=states.get(x),prev=record?.sdk===x.sdk?record.prev:new Map(),next=new Map();
  const heights=[],losses=[],decodes=[];
  let kbps=0,valid=0,streams=0,limited=false,hot=false,stalled=false,late=false;
  if(!x.paused&&!x.lost&&!x.queued)for(const {id,stats} of peers){
   if(host&&x.assist?.peers?.get(id)?.off)continue;
   ++streams;
   const v=stats.find(t=>t.type===(host?'outbound-rtp':'inbound-rtp')&&(t.kind||t.mediaType)==='video'&&t.active!==false);
   if(!v)continue;
   const last=prev.get(id);
   const old=last?.v?.id===v.id&&last?.v?.ssrc===v.ssrc?last?.v:null;
   const dt=v.timestamp-old?.timestamp;
   const ok=dt>0&&dt<9000;
   const b=host?'bytesSent':'bytesReceived',diff=v[b]-old?.[b];
   const record={v,stall:0};
   next.set(id,record);
   if(ok&&num(diff)&&diff>=0){kbps+=diff*8/dt;valid++}
   if(host){
    if(num(v.frameHeight)&&v.frameHeight>0&&(!ok||diff>0))heights.push(v.frameHeight);
    const remote=stats.find(t=>t.type==='remote-inbound-rtp'&&(v.remoteId?t.id===v.remoteId:(t.kind||t.mediaType)==='video'));
    if(num(remote?.fractionLost)&&remote.fractionLost>=0&&remote.fractionLost<=1&&
        (!num(remote.timestamp)||!num(v.timestamp)||Math.abs(v.timestamp-remote.timestamp)<6500))losses.push(100*remote.fractionLost);
    limited ||=v.qualityLimitationReason==='bandwidth';hot ||=v.qualityLimitationReason==='cpu';
   }else if(ok){
    const good=v.packetsReceived-old.packetsReceived,loss=v.packetsLost-old.packetsLost;
    if(num(good)&&num(loss)&&good>=0&&good+Math.max(0,loss)>0)losses.push(100*Math.max(0,loss)/(good+Math.max(0,loss)));
    const decoded=v.framesDecoded-old.framesDecoded,secs=v.totalDecodeTime-old.totalDecodeTime;
    const dropped=v.framesDropped-old.framesDropped;
    if(decoded>=0&&dropped>=3&&dropped/(decoded+dropped)>.1)late=true;
    if(num(decoded)&&decoded>0&&num(secs)&&secs>=0)decodes.push(1000*secs/decoded);
    if(decoded===0&&diff>5000)record.stall=(last?.stall||0)+1;
    stalled ||=record.stall>=2;
   }
  }
  const rate=valid&&valid===streams?kbps/1000:null;
  const loss=losses.length&&losses.length===streams?Math.max(...losses):null;
  const height=heights.length&&heights.length===streams?Math.min(...heights)+(new Set(heights).size>1?'–'+Math.max(...heights):'')+'p':'—';
  const work=host?'实发 '+height:'解码 '+(decodes.length?(Math.max(...decodes)<1?'<1':Math.round(Math.max(...decodes)))+' ms':'—');
  const reasons=[];
  if(x.paused)reasons.push('已暂停');
  else if(x.lost)reasons.push('正在重连');
  else if(host&&x.idleSaving)reasons.push('无人观看，采集降至 2 帧。有人进入即恢复。');
  else if(host&&!x.peers.size)reasons.push('等待队友加入');
  else if(streams>1&&(valid<streams||heights.length<streams||losses.length<streams))reasons.push('部分线路等待统计');
  else if(!valid)reasons.push('正在统计');
  if(!x.paused&&!x.lost){
   if(policy?.reason)reasons.push(policy.reason);
   if(stalled)reasons.push('收到数据，画面未更新');
   else if(loss>=3)reasons.push('近期丢包偏高');
   else if(hot&&!policy?.reason)reasons.push('编码负载较高');
   else if(limited&&!policy?.limited)reasons.push('上行带宽受限');
   else if(!host&&decodes.length&&x.observedFPS>0&&Math.max(...decodes)*x.observedFPS>950)reasons.push('单帧解码耗时较长');
   if(host&&policy?.totalBps>0&&x.smart&&!policy.unsupported)reasons.push('视频目标 '+(policy.totalBps/1e6).toFixed(1)+' Mbps');
  }
  const hint=reasons.join(' · ')||(valid?'按最近采样计算':'等待统计');
  const out={rate:(host?'上行 ':'下行 ')+(num(rate)?(rate>=.1||!rate?rate.toFixed(1)+' Mbps':Math.round(rate*1000)+' kbps'):'—'),
   loss:(streams>1?'最高丢包 ':'丢包 ')+(num(loss)?loss.toFixed(1)+'%':'—'),work,hint};
  states.set(x,{sdk:x.sdk,prev:next,out});
  Diagnostics.sample(x,{rate,loss,limited,hot,late,stalled,slow:!!(decodes.length&&x.observedFPS>0&&Math.max(...decodes)*x.observedFPS>920)});
  return out;
 }
 function render(x){
  if(x!==shown){shown=x;fold(false)}
  ui.statsToggle.disabled=!x?.ready;
  if(!x?.ready){fold(false);return}
  if(ui.meter.hidden)return;
  const host=x.role==='share';
  const data=states.get(x)?.out;
  const blank=x.paused||x.lost;
  ui.meterRate.textContent=!blank&&data?data.rate:host?'上行 —':'下行 —';
  ui.meterLoss.textContent=!blank&&data?data.loss:'丢包 —';
  ui.meterWork.textContent=!blank&&data?data.work:host?'实发 —':'解码 —';
  ui.meterHint.title=ui.meterHint.textContent=x.paused?'已暂停':x.lost?'正在重连':data?.hint||'正在统计';
  ui.healthLive.textContent=Diagnostics.short(x)+' ›';
  ui.healthLive.title='查看诊断详情与脱敏报告';
 }
 return {init,options,read,save,sample,render,reset:x=>{states.delete(x);Diagnostics.reset(x)}};
})();

