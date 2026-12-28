'use strict';
// Limit WebRTC to the one SFU endpoint supplied over the native control channel.
// Neither provider defaults nor a reconnection config can inject external STUN.
let serverIP='',attempt=null;
const BasePC=window.RTCPeerConnection;
window.RTCPeerConnection=class extends BasePC{
 constructor(conf){
  super(pathing.config(conf));this.destination=serverIP;this.localPort=pathing.localPort||0;
  this.routeEpoch=pathing.state.epoch;this.rtcRoute=pathing.route;this.pinned=pathing.pin();
  // Host candidates of the private browser hop have no use at the SFU.
  if(this.localPort)this.addEventListener?.('icecandidate',e=>{if(e.candidate)e.stopImmediatePropagation()});
  const a=attempt;
  if(!a)return;
  // Keep only enum values, never SDP, candidate addresses or certificate data.
  const view={ice:'-',pc:'-',dtls:'-',version:''};
  if((a.links??=[]).length<4)a.links.push(view);
  const state=v=>['new','checking','connecting','connected','completed','disconnected','failed','closed'].includes(v)?v:'-';
  const sample=(final=false)=>{
   if(a!==attempt)return;
   view.ice=state(this.iceConnectionState);view.pc=state(this.connectionState);
   const dtls=this.sctp?.transport?.state;
   if(dtls)view.dtls=state(dtls);
   if(!this.getStats||!a.paired||view.pending&&!final)return;
   const generation=view.generation=(view.generation||0)+1;
   view.pending=true;
   return (async()=>{
    try{
     const stats=await this.getStats();
     if(a!==attempt||view.generation!==generation)return;
     for(const t of stats.values())if(t.type==='transport'){
      if(t.dtlsState)view.dtls=state(t.dtlsState);
      const id=String(t.tlsVersion||'').toUpperCase();
      if(id==='FEFC'||id==='FEFD')view.version=id==='FEFC'?'1.3':'1.2';
      if(t.selectedCandidatePairId)break;
     }
    }catch{}finally{if(view.generation===generation)view.pending=false}
   })();
  };
  (a.samples??=[]).push(sample);
  const on=(event,fn)=>this.addEventListener?.(event,e=>{if(a===attempt)fn(e)});
  on('icecandidate',e=>{if(e.candidate?.type==='relay')a.relay=true});
  on('icecandidateerror',e=>{
   if(Number.isInteger(e.errorCode)&&e.errorCode>=300&&e.errorCode<=799)a.iceError=e.errorCode;
  });
  on('iceconnectionstatechange',()=>{
   const ice=this.iceConnectionState;
   if(['checking','connected','completed','failed'].includes(ice))a.ice=true;
   if(ice==='connected'||ice==='completed')a.paired=true;
   if(ice==='failed')a.iceFailed=true;
   sample();a.update?.();
  });
  on('connectionstatechange',()=>{
   if(this.connectionState==='connected')a.pcReady=true;
   if(this.connectionState==='failed')a.pcFailed=true;
   sample();a.update?.();
  });
 }
 sameRoute(){
  return this.routeEpoch===pathing.state.epoch&&this.rtcRoute===pathing.route&&this.pinned===pathing.pin()&&
   (pathing.localPort||0)===this.localPort;
 }
 setConfiguration(conf){
  if(!this.sameRoute())throw Error('Route changed');
  return super.setConfiguration(pathing.config(conf))
 }
 valid(c){
  if(!c||!c.candidate)return true;
  if(!this.sameRoute()||typeof c.candidate!=='string'||/[\x00-\x1f\x7f]/.test(c.candidate))return false;
  const fields=c.candidate.trim().split(/\s+/);
  return !!this.destination&&fields[4]===this.destination&&(
   fields[2]?.toLowerCase()==='udp'&&fields[5]==='7882'||
   fields[2]?.toLowerCase()==='tcp'&&fields[5]==='7881'&&
   (!this.pinned||this.localPort>0&&/\btcptype passive\b/i.test(c.candidate)));
 }
 // Replace only the trusted room's allowlisted public ICE candidates with our own
 // RFC 4571 listener. Neither a remote SDP nor an ICE trickle message can
 // supply the loopback destination. Browser ICE and DTLS still end at the SFU.
 convert(c){
  if(!this.valid(c))return null;
  if(!this.localPort||!c.candidate)return c;
  const f=c.candidate.trim().split(/\s+/);
  if(!/^candidate:[A-Za-z0-9+/._-]{1,64}$/.test(f[0])||f[1]!=='1'||f[6]!=='typ'||f[7]!=='host')return null;
  const candidate='candidate:175 1 tcp 1518280447 127.0.0.1 '+this.localPort+' typ host tcptype passive';
  return {candidate,sdpMid:c.sdpMid,sdpMLineIndex:c.sdpMLineIndex,usernameFragment:c.usernameFragment??undefined};
 }
 addIceCandidate(c,...args){
  if(!c||!c.candidate)return super.addIceCandidate(c,...args);
  const dest=this.convert(c);
  return dest?super.addIceCandidate(dest,...args):Promise.resolve();
 }
 setRemoteDescription(s,...args){
  if(s?.sdp)s={type:s.type,sdp:s.sdp.split(/\r?\n/).flatMap(line=>{
   if(!line.startsWith('a=candidate:'))return [line];
   const dest=this.convert({candidate:line.slice(2)});
   return dest?['a='+dest.candidate]:[];
  }).join('\r\n')};
  return super.setRemoteDescription(s,...args);
 }
};
const team=(()=>{
 const LK=LivekitClient,E=LK.RoomEvent,S=LK.Track.Source;
 LK.setLogLevel?.('error');
 let identified=false,selfName='',cpu=false,agent=null,retryAt=0,retries=0,timer=0,previousRows='',closed=false;
 let ticket=0,lastCode='',lastInfo='',sequence=0;
 const history=[];
 const paths={nat:'主线路',secureTCP:'8443 · 本机 TCP',secure:'8443 · 本机 UDP',localTLS:'8443 · 本机直通'};
 const count=()=>Math.min(4,Math.max(1,Number.isInteger(pathing.routeCount)?pathing.routeCount:3));
 const counters={accepted:'mediaAccepted',sent:'mediaAttempts',flows:'directFlows',rejected:'rejected',
  routeBlocks:'routeBlocks',iceSent:'iceSent',iceReceived:'iceReceived',dtlsSent:'dtlsSent',
  dtlsReceived:'dtlsReceived',iceTimeouts:'iceTimeouts',iceRetried:'iceRetried',
  rtcDropped:'rtcDropped',mediaTx:'mediaTx',mediaRx:'mediaRx'};
 const safe=n=>Number.isSafeInteger(n)&&n>=0?n:null;
 function baseline(a,source={}){
  // An authentication response is sampled before media starts. It supersedes
  // the less frequent UI counters from a preceding failed route.
  for(const [k,v] of Object.entries(counters))a.base[k]=safe(source?.[k])??a.base[k]??safe(pathing.state[v])??0;
 }
 function delta(a,key){
  return Math.max(0,(safe(pathing.state[counters[key]])??0)-a.base[key]);
 }
 function stage(a){
  if(a.recovering)return '房间重连';
  if(a.online||a.pcReady)return '媒体已连';
  if(a.paired)return 'ICE 已通';
  if(a.ice)return 'ICE 检查';
  if(a.signalled)return '信令已通';
  if(a.room)return '房间信令';
  return a.code==='N1'?'准备网卡':'登录';
 }
 function detail(a){
  if(a.pcReady)return '媒体已连，房间未就绪';
  if(a.paired)return 'ICE 已通，媒体连接未就绪';
  if(delta(a,'dtlsReceived')>0)return '已收媒体握手回复，连接未就绪';
  if(delta(a,'dtlsSent')>0)return '已发媒体握手，未见回复';
  if(delta(a,'iceReceived')>0)return '已收 ICE 包，未确认配对';
  if(delta(a,'iceSent')>0)return '已发 ICE 包，未见回复';
  if(a.iceFailed)return 'ICE 配对失败';
  return a.secure?'加密通道已打开，未确认 ICE 配对':'未能建立可用的音视频线路';
 }
 function trace(a,result){
  const elapsed=Math.max(0,Math.round(performance.now()-a.started));
  const tags=[a.signalled?'信令✓':'',a.relay?'本地中转✓':'',a.paired?'ICE✓':'',
   a.iceFailed?'ICE 失败':'',a.pcFailed?'媒体失败':'',a.iceError?'ICE 错误 '+a.iceError:''].filter(Boolean);
  for(const [i,v] of (a.links||[]).entries()){
   tags.push('PC'+(i+1)+' '+v.pc+' ICE '+v.ice+' DTLS '+v.dtls+(v.version?' '+v.version:''));
  }
  const d=k=>delta(a,k);
  const stats=a.online&&!d('iceReceived')&&!d('dtlsReceived')?' · 音视频已通，计数待采样':
   ' · ICE 发/收 '+d('iceSent')+'/'+d('iceReceived')+' · DTLS 发/收 '+d('dtlsSent')+'/'+d('dtlsReceived');
  return '#'+a.id+' '+a.label+' · '+result+' · '+stage(a)+' · '+elapsed+' ms'+
   (tags.length?' · '+tags.join(' / '):'')+' · 8443 接通/请求 '+d('accepted')+'/'+d('sent')+stats+
   ' · 线路拦截 '+d('routeBlocks')+' · RTC 丢弃 '+d('rtcDropped');
 }
 function remember(a,result){
  history.push(trace(a,result));
  if(history.length>6)history.shift();
 }
 function attempts(){
  const entries=history.slice();
  if(agent&&!agent.online)entries.push(trace(agent,'进行中'));
  return entries.slice(-6);
 }
 const faults={
  N1:['网卡绑定失败','检查所选网卡是否有 IPv4，在网络详情点「测试绑定」。若绑定正常，请检查同屏媒体组件是否完整。'],
  N2:['登录未连通','未能完成北京服 TCP 8443 登录。请用手机热点对比测试，检查网络是否限制此端口。'],
  N3:['加密校验失败','核对 Windows 日期和时间，并确认使用同一份新版安装包。'],
  N4:['队伍验证失败','请从队友处重新获取同一份安装包。'],
  N5:['房间未连通','已登录，未能完成房间连接。检查网络是否限制 WebSocket，或稍后再试。'],
  N6:['主线路媒体未通','已登录，将自动换线。若反复失败，请点「自检」复制报告。'],
  N11:['本机媒体未接通','请检查同屏媒体组件和 WebView2 是否正常运行。'],
  N12:['加密线路未接通','已登录，8443 音视频通道未建立。请点「自检」复制报告。'],
  N13:['8443 媒体未就绪','已打开加密通道，将自动重试。若反复失败，请点「自检」复制报告。'],
  N7:['网卡线路受限','请在网络详情核对物理网卡、IPv4 和实际出口。'],
  N8:['请求过于频繁','请等一分钟后自动重试。'],
  N9:['本地连接失败','未能确认面板连接。请完全退出同屏，再打开重试。'],
  N10:['服务器连接中断','正在恢复北京服务器连接，请稍候。']
 };
 function issue(){
  if(online())return '';
  if(lastCode)return lastCode+' '+faults[lastCode][0]+'。'+(lastInfo?lastInfo+'。':'')+faults[lastCode][1];
  if(!pathing.canDiscover()&&!pathing.state.checking)return '请在网络详情确认可用线路。';
  return '';
 }
 function failure(a){
  if(delta(a,'routeBlocks'))return 'N7';
  if(a.code)return a.code;
  if(a.recovering||a.online)return 'N10';
  if(delta(a,'rejected'))return 'N9';
  // Old media pumps can finish between authentication and the next poll.
  // Without signal or ICE progress, never blame their late counters for a new
  // signal timeout.
  if(!a.signalled&&!a.ice&&!a.pcReady)return 'N5';
  if(a.secure){
   if(delta(a,'accepted'))return 'N13';
   if(delta(a,'sent'))return 'N12';
   if(a.ice||a.signalled||delta(a,'flows'))return 'N11';
  }
  return (delta(a,'flows')||a.ice||a.signalled)?'N6':'N5';
 }
 const mates=new Map(),requests=new Map();
 const cleanName=v=>typeof v==='string'?v.replace(/[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069]/g,'').trim().slice(0,64).replace(/[\ud800-\udfff]/gu,''):'';
 function renderName(node,name,mask,fallback='',prefix=''){
  const next=prefix+(name||fallback);
  if(node.textContent!==next)node.textContent=next;
 }
 const list=()=>[...mates.values()];
 const online=()=>!!agent?.online;
 function state(){
  if(pathing.state.checking)return '正在检查网络…';
  if(!pathing.canDiscover())return '等待可用线路 · 查看网络详情';
  if(online())return mates.size?mates.size+' 位队友正在共享':'自动发现中 · 暂无队友开屏';
  if(agent?.recovering)return '北京服务器连接中断 · 正在恢复';
  if(agent){
   const progress=(retries?'重试 '+retries+' · ':'')+agent.label+' · '+stage(agent);
   return progress;
  }
  if(lastCode){
   const sec=Math.ceil((retryAt-Date.now())/1000);
   return lastCode+' '+faults[lastCode][0]+' · '+(sec>1?sec+' 秒后':'')+'自动重试';
  }
  return '正在连接北京服务器…';
 }
 function join(id){
  const m=mates.get(id);
  change('watch');
  if(!m){net();return}
  confirmNetwork(()=>{if(mates.get(id)?.k===m.k)watch(m.k,m.alias)});
 }
 function credentials(a){
  return new Promise((resolve,reject)=>{
   const requestId=++ticket;
   const timeout=setTimeout(()=>{requests.delete(requestId);reject(Error('sign-in timeout'))},12500);
   requests.set(requestId,d=>{
    clearTimeout(timeout);requests.delete(requestId);
    if(d.error&&/^N[23478]$/.test(d.error))a.code=d.error;
    if(!d.token||d.error||!/^ws:\/\/127\.0\.0\.1:\d+(?:\/|$)/.test(d.url)||!/^\d+\.\d+\.\d+\.\d+$/.test(d.serverIp))reject(Error('sign-in failed'));
    else resolve(d);
   });
   post('sfu|'+JSON.stringify({name:selfName,requestId}));
  });
 }
 window.receiveSfu=d=>requests.get(Number(d?.requestId))?.(d);
 const isLive=a=>a&&agent===a&&a.online;
 const attrs=p=>p?.attributes||{};
 const displayName=p=>cleanName('tpAlias' in attrs(p)?attrs(p).tpAlias:p.name);
 function syncAttributes(){
  const a=agent;if(!isLive(a))return;
  a.dirty=true;
  if(a.writing)return;
  a.writing=true;
  (async()=>{
   while(isLive(a)&&a.dirty){
    a.dirty=false;
    const x=publishing?.ready?publishing:null;
    const watching=[...watchers.values()].filter(v=>!!v.sfuVideo?.track&&v.sfuVideo.isSubscribed).map(v=>v.code);
    const values={tpAlias:selfName||' ',tpWatching:watching.join(','),
     tpSound:x?.audio?'1':'0',tpPaused:x?.paused?'1':'0'};
    const key=JSON.stringify(values);if(key===a.written)continue;
    try{await a.room.localParticipant.setAttributes(values);a.written=key}
    catch{clearTimeout(a.attrRetry);a.attrRetry=setTimeout(()=>{if(isLive(a))syncAttributes()},2000);break}
   }
  })().finally(()=>{a.writing=false;if(isLive(a)&&a.dirty)syncAttributes()});
 }
 function audience(x){
  if(!x||publishing!==x||!x.code||!agent?.room)return [];
  const rows=[];
  for(const p of agent.room.remoteParticipants.values()){
   const values=attrs(p).tpWatching;
   if(typeof values==='string'&&values.length<500&&values.split(',').includes(x.code))
    rows.push({id:p.identity,alias:displayName(p),g:''});
  }
  return rows;
 }
 function describe(p){
  const v=p.getTrackPublication(S.ScreenShare);
  if(!v)return;
  const m=/^tp-([A-Z2-9]{26})-(720|1080)-(30|60)$/.exec(v.trackName);
  if(!m)return;
  return {k:m[1],id:p.identity,h:Number(m[2]),fps:Number(m[3]),alias:displayName(p),g:'',p,v,
   audio:p.getTrackPublication(S.ScreenShareAudio)};
 }
 function unsubscribe(pub){
  if(pub?.isDesired||pub?.isSubscribed)try{pub.setSubscribed(false)}catch{}
 }
 function detach(x){
  clearTimeout(x.missing);clearTimeout(x.subscriptionTimer);
  unsubscribe(x.sfuVideo);unsubscribe(x.sfuAudio);
  x.sfuVideo=x.sfuAudio=null;
  syncAttributes();
 }
 function attach(x,m){
  if(!m||!active(x)||m.k!==x.code)return;
  clearTimeout(x.missing);x.missing=null;
  const changed=x.sfuVideo!==m.v||x.sfuAudio!==m.audio;
  if(x.sfuVideo!==m.v)unsubscribe(x.sfuVideo);
  if(x.sfuAudio!==m.audio)unsubscribe(x.sfuAudio);
  x.sdk=agent.room;x.sfuVideo=m.v;x.sfuAudio=m.audio;
  const p=attrs(m.p);
  x.paused=p.tpPaused==='1';x.remoteAudio=p.tpSound==='1';
  let modified=false;
  for(const pub of [m.v,m.audio]){
   if(!pub)continue;
   if(!pub.isDesired||changed&&!pub.isSubscribed)pub.setSubscribed(true);
  }
  const media=[m.v,m.audio].filter(pub=>pub?.isSubscribed).map(pub=>pub.track?.mediaStreamTrack).filter(Boolean);
  for(const t of x.stream.getTracks())if(!media.includes(t)){x.stream.removeTrack(t);modified=true}
  for(const t of media)if(!x.stream.getTracks().includes(t)){x.stream.addTrack(t);modified=true}
  if(m.v.isSubscribed&&m.v.track){
   clearTimeout(x.subscriptionTimer);x.subscriptionTimer=null;
   x.peers.clear();x.peers.add(m.id);x.lost=false;
   if(x.paused&&!x.ready){clearTimeout(x.deadline);x.ready=true;x.start=Date.now()}
  }else if(x.ready){
   x.lost=true;
   if(!x.subscriptionTimer)x.subscriptionTimer=setTimeout(()=>{
    x.subscriptionTimer=null;
    if(active(x)&&online()&&x.lost)stopSession(x,'画面未恢复，请重新点击队友观看。');
   },15000);
  }
  if(modified){updateSound();playRemote(x)}
 }
 function refresh(a){
  if(!isLive(a))return;
  const roster=new Map();
  for(const p of a.room.remoteParticipants.values()){
   const m=describe(p);
   if(m&&m.k!==publishing?.code&&!roster.has(m.k))roster.set(m.k,m);
  }
  mates.clear();
  for(const m of roster.values())mates.set(m.id,m);
  for(const x of watchers.values()){
   const m=roster.get(x.code);
   if(m){attach(x,m);continue}
   if(!x.missing){
    x.lost=true;
    x.missing=setTimeout(()=>{
     x.missing=null;
     if(active(x)&&isLive(a)&&!list().some(m=>m.k===x.code))stopSession(x,x.alias+' 的共享已结束。',true);
    },1800);
   }
  }
  syncAttributes();
  if(publishing)publicationActivity(publishing);
  draw();rosterChanged();
 }
 function cadence(x,m){
  if(!online()||x!==publishing||!audience(x).length)return;
  agent.room.localParticipant.publishData(new TextEncoder().encode(JSON.stringify({...m,k:x.code})),{reliable:false,topic:'tp.fps'}).catch(()=>{});
 }
 function listen(a){
  const room=a.room;
  const on=(e,fn)=>room.on(e,(...args)=>{if(agent===a)fn(...args)});
  const touch=()=>{if(!a.pending){a.pending=true;queueMicrotask(()=>{a.pending=false;refresh(a)})}};
  for(const event of [E.ParticipantConnected,E.ParticipantDisconnected,E.TrackPublished,E.TrackUnpublished,E.TrackSubscribed,
   E.TrackUnsubscribed,E.ParticipantAttributesChanged,E.ParticipantNameChanged,E.TrackMuted,E.TrackUnmuted])on(event,touch);
  on(E.DataReceived,(buf,p,kind,topic)=>{
   if(topic!=='tp.fps'||!p||buf.length>300)return;
   try{
    const m=JSON.parse(new TextDecoder().decode(buf)),x=watchers.get(m.k);
    if(!x||mates.get(p.identity)?.k!==x.code||![30,60].includes(m.fps))return;
    const safe=v=>Number.isInteger(v)&&v>=0&&v<=240?v:null;
    x.fromHost={time:performance.now(),cap:safe(m.cap),capture:safe(m.capture),sent:safe(m.sent),reason:safe(m.reason),fps:m.fps};
   }catch{}
  });
  on(E.TrackSubscriptionFailed,(sid,p)=>{
   const x=watchers.get(mates.get(p?.identity)?.k);
   if(x?.sfuVideo?.trackSid===sid)stopSession(x,'未能接收画面，请确认双方都使用新版同屏后重试。');
  });
  const interrupted=()=>{
   if(!a.recovering)a.recoverTimer=setTimeout(()=>failed(a),30000);
   a.recovering=true;a.online=false;
   for(const x of watchers.values()){clearTimeout(x.missing);x.missing=null;clearTimeout(x.subscriptionTimer);x.subscriptionTimer=null;x.lost=true}
   if(publishing)publishing.lost=true;
   draw();
  };
  on(E.Reconnecting,interrupted);on(E.SignalReconnecting,interrupted);
  on(E.Reconnected,()=>{
   clearTimeout(a.recoverTimer);lastCode='';a.online=true;a.recovering=false;a.written='';
   let note='已恢复北京服务器连接。';
   if(publishing){
    const x=publishing,who=room.localParticipant;
    x.lost=false;
    if(x.ready){
     x.sfuVideo=who.getTrackPublication(S.ScreenShare);
     x.sfuAudio=who.getTrackPublication(S.ScreenShareAudio);
     if(!x.sfuVideo?.track){
      stopSession(x);note='已重连，画面未恢复，请重新开屏。';
     }else if(wrongCodec(x.sfuVideo)){
      stopSession(x);note='重连后未能协商 H.264，已停止开屏。仍可观看队友。';
     }else if(x.outTrack&&!x.sfuAudio?.track){
      stopSound(x);x.wantSound=false;x.audioUnavailable=true;
      note='画面已恢复，声音未恢复。请重新开屏以共享声音。';
     }
    }
   }
   refresh(a);status(note,note==='已恢复北京服务器连接。');
  });
  on(E.SignalConnected,()=>{
   if(a.signalled||agent!==attempt)return;
   a.signalled=true;a.beginMedia?.();display();
  });
  on(E.Disconnected,()=>failed(a,'连接断开'));
 }
 function close(routeChanged=false){
  const a=agent;agent=null;clearTimeout(timer);clearTimeout(a?.attrRetry);
  clearTimeout(a?.recoverTimer);clearTimeout(a?.connectTimer);a?.cancelConnect?.();
  if(attempt===a)attempt=null;
  if(a){clearInterval(a.sampler);a.samples=null}
  if(routeChanged){retryAt=Date.now()+450;retries=0;lastCode=lastInfo=''}
  for(const cb of [...requests.values()])cb({});
  mates.clear();
  if(a?.room)a.room.disconnect(false).catch(()=>{});
  display();
 }
 function failed(a,kind='连接失败'){
  if(agent!==a)return;
  lastCode=failure(a);
  lastInfo=lastCode==='N13'||lastCode==='N6'?detail(a):'';
  remember(a,lastCode+' '+(a.expired||kind));
  post('net-snapshot');
  const switched=['N5','N6','N10','N11','N12','N13'].includes(lastCode)&&pathing.nextRoute();
  ++retries;
  a.tryNext=switched&&retries<count()&&!a.online&&!a.recovering;
  retryAt=Date.now()+(lastCode==='N8'?60000:switched&&retries<count()?380:Math.min(30000,1500*2**Math.min(5,retries-1)));
  close();
  // A source can already be selected while the initial ICE handshake is in flight.
  // Only carry a never-published source through the bounded initial route changes.
  const pending=a.tryNext&&publishing&&!publishing.ready&&!publishing.sdk&&!watchers.size&&pathing.ok();
  if(busy()&&!pending)endAll(issue()+' 重新连入后请再次选择共享或观看。');
  net();
 }
 async function connect(){
  if(online())return agent.room;
  if(agent?.recovering)throw Error('reconnecting');
  if(agent)return agent.promise;
  if(!pathing.canDiscover()||closed)throw Error('network');
  clearTimeout(timer);
  const a=agent={id:++sequence,started:performance.now(),online:false,base:{},code:'N1',
   secure:false,label:pathing.pin()?(paths[pathing.route]||'备用线路'):'系统线路'};
  baseline(a);display();
  a.promise=(async()=>{
   try{
    await pathing.prepare();
    if(agent!==a)throw Error('cancelled');
    a.code='N2';display();
    const auth=await credentials(a);
    if(agent!==a)throw Error('cancelled');
    baseline(a,auth.mediaBaseline);
    serverIP=auth.serverIp;a.code='';
    const rtcConfig=pathing.config({});
    a.secure=pathing.pin()&&pathing.route!=='nat';
    a.label=pathing.pin()?(paths[pathing.route]||'备用线路'):'系统线路';
    const room=a.room=new LK.Room({adaptiveStream:false,dynacast:false,stopLocalTrackOnUnpublish:false,
     disconnectOnPageLeave:false,publishDefaults:{videoCodec:'h264',simulcast:false,backupCodec:false}});
    listen(a);attempt=a;a.update=display;display();
    a.sampler=setInterval(()=>{if(a===attempt)for(const fn of a.samples||[])fn()},650);
    // The SDK resolves signaling first, then waits for the PC. A slow WebSocket
    // must not spend the separate ICE/DTLS budget; a stalled primary should
    // still switch promptly. Arm before connect() so no synchronous event races.
    const mediaMs=pathing.pin()?(a.secure?17000:8500):22000;
    const deadline=new Promise((_,reject)=>{
     const arm=(ms,why)=>{
      clearTimeout(a.connectTimer);
      a.connectTimer=setTimeout(()=>{
       if(agent!==a||attempt!==a)return;
       a.expired=why;reject(Error('room timeout'));
      },ms);
     };
     a.cancelConnect=()=>reject(Error('cancelled'));
     a.beginMedia=()=>arm(mediaMs,'媒体等待超时');
     arm(16000,'信令等待超时');
    });
    try{
     const pending=room.connect(auth.url,auth.token,{autoSubscribe:false,rtcConfig,maxRetries:0,
      websocketTimeout:15000,peerConnectionTimeout:mediaMs+1000});
     pending.then(()=>{if(agent!==a)room.disconnect(false).catch(()=>{})},()=>{});
     await Promise.race([pending,deadline]);
     // A final local snapshot avoids reporting a stale 'connecting' on success.
     // Never hold up the room for an unresponsive diagnostics provider.
     clearInterval(a.sampler);clearTimeout(a.connectTimer);
     const finalStats=(a.samples||[]).map(fn=>fn(true)).filter(Boolean);
     if(finalStats.length){
      let cap;
      try{await Promise.race([Promise.allSettled(finalStats),new Promise(res=>{cap=setTimeout(res,130)})])}
      finally{clearTimeout(cap)}
     }
    }finally{
     clearTimeout(a.connectTimer);clearInterval(a.sampler);a.samples=null;a.cancelConnect=a.beginMedia=a.update=null;
     if(attempt===a)attempt=null;
    }
    if(agent!==a)throw Error('cancelled');
    a.online=true;retryAt=0;retries=0;lastCode=lastInfo='';remember(a,'成功');
    refresh(a);return room;
   }catch(e){failed(a);throw e}
  })();
  return a.promise;
 }
 function net(){
  if(agent){if(!agent.online)display();return}
  if(!identified||closed||pathing.testing||!pathing.canDiscover()){display();return}
  clearTimeout(timer);
  const wait=retryAt-Date.now();
  if(wait>0){timer=setTimeout(net,wait+20);display();return}
  connect().catch(()=>{});
 }
 function closeHost(x){
  if(!x?.sdk)return;
  for(const t of x.stream?.getTracks()||[])x.sdk.localParticipant.unpublishTrack(t,false).catch(()=>{});
  syncAttributes();
 }
 async function ready(x){
  const epoch=pathing.state.epoch;
  for(let i=0;;i++){
   if(closed||epoch!==pathing.state.epoch||!pathing.canDiscover()||x&&(!active(x)||!pathing.ok()))throw Error('cancelled');
   const promise=connect(),current=agent;
   try{return await promise}
   catch(e){
    if(i>=count()-1||!current?.tryNext)throw e;
    await new Promise(resolve=>setTimeout(resolve,420));
   }
  }
 }
 function excludesH264(list,key){
  if(!Array.isArray(list)||!list.length)return false;
  const names=list.map(c=>String(c?.[key]||'').trim().toLowerCase().split(';')[0]);
  return names.some(n=>n.startsWith('video/')&&LK.isVideoCodec?.(n.slice(6)))&&
   names.every(n=>/^video\/[a-z0-9.-]+$/.test(n))&&!names.includes('video/h264');
 }
 function wrongCodec(pub){
  // Publication metadata can arrive before the first frame. A missing MIME is
  // normal while idle. Do not use frame counters, a sender's offered codecs or
  // receiver capabilities as evidence of an actual encoder mismatch.
  return excludesH264([pub],'mimeType');
 }
 function verifyCodec(x,codec,frames){
  if(x!==publishing||x.paused||x.idleSaving||!x.ready||!Number.isFinite(frames)||frames<=0)return true;
  const kind=typeof codec==='string'?codec.toLowerCase():'';
  if(!kind||kind==='h264'||!LK.isVideoCodec?.(kind))return true;
  stopSession(x,'实际发送格式与 H.264 不符，已停止本次开屏。仍可观看队友。');
  return false;
 }
 async function publish(x){
  const room=await ready(x);
  if(!active(x)||!pathing.ok()||room!==agent?.room)throw Error('cancelled');
  const p=x.profile,who=room.localParticipant;
  x.sdk=room;x.code=genCode();
  const video=x.stream.getVideoTracks()[0],encoding={maxBitrate:Math.min(p.rate,x.smart&&x.uploadMbps?x.uploadMbps*1000000:p.rate),maxFramerate:p.fps};
  const videoCodec='h264';
  // A missing/empty report is inconclusive. Only stop a publisher if a known
  // nonempty video codec list rules H.264 out. Receiving older peers stays open.
  let capabilities;
  try{capabilities=globalThis.RTCRtpSender?.getCapabilities?.('video')?.codecs}catch{}
  if(excludesH264(capabilities,'mimeType'))return stopSession(x,'本机缺少 H.264 视频编码支持。请更新 WebView2 和显卡驱动后再开屏。仍可观看队友。');
  if(excludesH264(who.enabledPublishVideoCodecs,'mime'))return stopSession(x,'北京服务器未提供 H.264 发送能力，已停止开屏。仍可观看队友。');
  const send=async(t,opt)=>{
   const pub=await who.publishTrack(t,opt);
   if(!active(x)||room!==agent?.room){
    if(pub.track)await who.unpublishTrack(pub.track,false).catch(()=>{});
    throw Error('cancelled');
   }
   return pub;
  };
  x.sfuVideo=await send(video,{source:S.ScreenShare,name:'tp-'+x.code+'-'+p.h+'-'+p.fps,videoCodec,
   screenShareEncoding:encoding,simulcast:false,backupCodec:false,degradationPreference:'maintain-resolution'});
  if(wrongCodec(x.sfuVideo))return stopSession(x,'服务器未能协商 H.264，已停止开屏。仍可观看队友。');
  x.peers.add('beijing');
  if(x.outTrack){
   try{
    x.sfuAudio=await send(x.outTrack,{source:S.ScreenShareAudio,name:'tp-audio',audioPreset:{maxBitrate:128000},forceStereo:true,dtx:false});
    x.outTrack.enabled=!!x.audio&&!x.paused;
   }
   catch(e){
    if(!active(x))throw e;
    x.audioUnavailable=true;stopSound(x);x.wantSound=false;
    status('声音通道未能连接，本次只共享画面。');
   }
  }
 }
 async function subscribe(x){
  const room=await connect();
  if(!active(x)||!pathing.ok()||room!==agent?.room)throw Error('cancelled');
  const m=list().find(y=>y.k===x.code);
  if(!m)throw Error('missing');
  attach(x,m);syncAttributes();draw();
 }
 function displaySelf(){
  const badge=ui.heroName.parentElement;
  ui.selfDisplay.textContent=selfName||'暂未获取';
  ui.heroName.textContent=selfName||'暂未获取 Oopz 昵称';
  ui.selfDisplay.title=badge.title=selfName||ui.selfHint.textContent;
  ui.selfDisplay.toggleAttribute('data-pending',!selfName);
  badge.toggleAttribute('data-pending',!selfName);
  badge.hidden=false;
  ui.selfHint.hidden=!!selfName;
 }
 function display(){
  const online=agent?.online,summary=state();
  if(online&&/^N\d+ /.test(ui.probeText.textContent))ui.probeText.textContent='已恢复北京服务器连接。';
  ui.teamState.title=issue()||summary;
  if(ui.teamState.textContent!==summary)ui.teamState.textContent=summary;
  ui.teamState.dataset.phase=!pathing.canDiscover()?'offline':online?'online':'connecting';
  ui.prefs.disabled=busy()||pathing.testing;
  const roster=list();
  ui.nameHelp.hidden=!roster.some(m=>!m.alias&&!m.g);
  const rows=JSON.stringify([summary,!!agent,roster.map(m=>[m.id,m.alias,m.g,m.h,m.fps,watchers.has(m.k)])]);
  if(previousRows!==rows){
   previousRows=rows;
   ui.roster.replaceChildren();
   if(!mates.size)ui.roster.textContent=online&&pathing.canDiscover()?'还没有队友开屏。请确认大家使用的是同一份工具。':summary;
   let count=0;
   for(const m of roster){
    const id=m.id;count++;
    const b=document.createElement('button'),go=document.createElement('b'),watching=watchers.has(m.k);
    const name=document.createElement('span'),quality=document.createElement('span');
    const fallback=m.g?'队友 '+count:'等待昵称 · '+count;
    name.className='name';renderName(name,m.alias,m.g,fallback);
    quality.className='quality';quality.textContent=m.h+'p · '+m.fps;
    b.type='button';b.title=(m.alias||fallback)+' · '+quality.textContent+' 帧';
    b.setAttribute('aria-pressed',String(watching));go.textContent=watching?'观看中':watchers.size?'切换  ›':'观看  ›';
    b.append(name,quality,go);
    b.onclick=()=>join(id);ui.roster.append(b);
   }
  }
 }
 function init(){
  if(native)native.addEventListener('message',e=>{
   const d=e.data||{};
   if(d.group){identified=true;cpu=!!d.cpu;net()}
   if(typeof d.selfName==='string'){
    const name=cleanName(d.selfName);
    if(selfName!==name){
     selfName=name;displaySelf();syncAttributes();
    }
   }
   if(d.action==='own')change('share');
  });
  ui.prefs.onclick=()=>{
   if(busy()||pathing.testing)return;
   ui.effects.checked=pref('effects')!=='0';
   Meter.read();Adaptive.read();
   ui.soundScope.value=pref('soundScope')==='system'?'system':'app';
   ui.decode.value=cpu?'cpu':'auto';
   ui.settings.showModal();
  };
  ui.done.onclick=()=>ui.settings.close();
  ui.save.onclick=()=>{
   if(busy()||pathing.testing){ui.settings.close();return}
   if(!Adaptive.save())return;
   localStorage.setItem('tp_soundScope',ui.soundScope.value==='system'?'system':'app');
   ui.sound.onchange();
   localStorage.setItem('tp_effects',ui.effects.checked?'1':'0');

   Meter.save();
   syncSignal();
   ui.settings.close();
   if((ui.decode.value==='cpu')!==cpu){close();post('decoder:'+ui.decode.value)}
   else status('设置已保存，将用于下次连接。',true);
  };
  displaySelf();display();post('ident');
 }
 window.addEventListener('pagehide',()=>{closed=true;close()});
 return {init,display,net,close,closeHost,list,join,renderName,cleanName,connect,ready,publish,subscribe,attempts,verifyCodec,get progress(){return state()},
  detach,syncAttributes,audience,cadence,get selfName(){return selfName},get cpu(){return cpu},get running(){return !!agent},get online(){return online()},get issue(){return issue()}};
})();

