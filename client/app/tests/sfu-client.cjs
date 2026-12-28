'use strict';
// node app/tests/sfu-client.cjs · no credentials, no media devices, no network
const assert=require('node:assert/strict'), fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),{EventEmitter}=require('node:events');
const app=path.join(__dirname,'..'),read=f=>fs.readFileSync(path.join(app,f),'utf8');
const html=read('index.html'),idMap=new Map();
const no=()=>{};
class NodeStub {
 constructor(){
  this.style={};this.classList={toggle:no};this.dataset={};this.value='';this.textContent='';this.children=[];
  this.validity={};this.options=[];this.paused=false;this.muted=true;
 }
 append(...nodes){this.children.push(...nodes)}
 querySelector(){return new NodeStub()}
 setAttribute(){}getAttribute(){return ''}
 setCustomValidity(){}remove(){}removeAttribute(){}toggleAttribute(){}
 getClientRects(){return []}addEventListener(){}removeEventListener(){}
 play(){return Promise.resolve()}
 replaceChildren(...a){this.children=a}
 showModal(){this.open=true}close(){this.open=false}
 get parentElement(){return new NodeStub()}
}
for(const m of html.matchAll(/\bid="([^"]+)"/g))idMap.set(m[1],new NodeStub());
idMap.get('sound').checked=true;
const tabs=[0,1,2,3].map(n=>Object.assign(new NodeStub(),{dataset:{profile:String(n)}}));
class Stream {
 constructor(tracks=[]){this.ts=tracks}
 getTracks(){return [...this.ts]}
 getVideoTracks(){return this.ts.filter(t=>t.kind==='video')}
 getAudioTracks(){return this.ts.filter(t=>t.kind==='audio')}
 addTrack(t){this.ts.push(t)}
 removeTrack(t){this.ts=this.ts.filter(v=>v!==t)}
}
const track=kind=>({kind,enabled:true,readyState:'live',stop(){this.readyState='ended'},getSettings(){return {height:1080}}});
const web=new EventEmitter();
web.addEventListener=web.on;web.removeEventListener=web.off;
const sent=[],msg=data=>web.emit('message',{data});
let ctx,room,mediaBaseline;
web.postMessage=s=>{
 sent.push(s);
 if(s.startsWith('sfu|'))queueMicrotask(()=>ctx.receiveSfu({requestId:JSON.parse(s.slice(4)).requestId,serverIp:'192.0.2.1',url:'ws://127.0.0.1:56543',token:'MOCK',mediaBaseline}));
 if(s.startsWith('card-rtc|'))queueMicrotask(()=>msg({epoch:1,token:+s.split('|')[2],directPorts:['nat','secureTCP','secure'].map((Kind,i)=>({Kind,Port:4321+i,Username:'fake',Credential:'secret'}))}));
};
// With --stub the state-machine tests can run before restoring SDK artifacts.
const LK=process.argv.includes('--stub')?{
 Track:{Source:{ScreenShare:'screen_share',ScreenShareAudio:'screen_share_audio'}},
 RoomEvent:new Proxy({}, {get:(_,key)=>key[0].toLowerCase()+key.slice(1)}),
 isVideoCodec:name=>['vp8','vp9','av1','h264','h265'].includes(name)
}:require('../livekit-client.umd.min.js');
const source=LK.Track.Source;
class Room extends EventEmitter{
 constructor(options){
  super();room=this;this.options=options;this.remoteParticipants=new Map();this.published=[];
  this.localParticipant={
   getTrackPublication:k=>this.published.find(p=>p.o.source===k),setAttributes:async v=>{this.attrs=v},
   publishTrack:async(t,o)=>{const p={track:{mediaStreamTrack:t,getRTCStatsReport:async()=>new Map()},o};this.published.push(p);return p},
   unpublishTrack:async t=>{this.published=this.published.filter(p=>p.track.mediaStreamTrack!==t)},
   publishData:async()=>{}
  };
 }
 async connect(url,tok,opts){this.opts=opts}
 async disconnect(){this.disconnected=true}
}
const pc=class extends EventEmitter{
 constructor(c){super();this.config=c;this.added=[]}
 addEventListener(k,f){this.on(k,f)}
 setConfiguration(c){this.config=c}
 async addIceCandidate(c){this.added.push(c)}
 async setRemoteDescription(s){this.remote=s}
};
ctx=vm.createContext({
 console,tpSavedChoice:'2w',window:null,document:{body:new NodeStub(),getElementById:id=>idMap.get(id),createElement:()=>new NodeStub(),createDocumentFragment:()=>new NodeStub(),querySelector:()=>null,querySelectorAll:q=>q==='[data-profile]'?tabs:[],addEventListener:no},
 chrome:{webview:web},LivekitClient:{...LK,Room},MediaStream:Stream,RTCPeerConnection:pc,
 localStorage:{getItem:k=>k==='tp_memberUpload'?'0':'',setItem:no},addEventListener:no,scrollTo:no,
 setInterval:no,clearInterval:no,setTimeout:no,clearTimeout:no,queueMicrotask,TextEncoder,TextDecoder,performance,crypto:require('crypto').webcrypto,matchMedia:()=>({matches:false,addEventListener:no}),
 AudioContext:class{resume(){return Promise.resolve()}createMediaStreamDestination(){return {stream:new Stream([track('audio')])}}close(){return Promise.resolve()}},
 fixturePick:async()=>new Stream([track('video')])
});
ctx.window=ctx;
const run=s=>vm.runInContext(s,ctx);
for(const [,file] of html.matchAll(/<script src="([^"]+)"/g)){
 if(file.startsWith('livekit-'))continue;
 const src=read(file);
 for(const [,key] of src.matchAll(/\bui\.(\w+)/g))assert.ok(idMap.has(key),file+' unknown ui.'+key);
 vm.runInContext(src,ctx,{filename:file});
}
const flush=()=>new Promise(resolve=>setImmediate(resolve));
function addPeer(suffix){
 const code=suffix.repeat(26),p={identity:suffix,name:suffix,attributes:{tpSound:'1',tpWatching:''}};
 const pub=kind=>({trackName:'tp-'+code+'-1080-60',isDesired:false,isSubscribed:false,
  setSubscribed(v){
   this.isDesired=this.isSubscribed=v;
   this.track=v?{mediaStreamTrack:track(kind),getRTCStatsReport:async()=>new Map()}:null;
   room.emit(v?'trackSubscribed':'trackUnsubscribed',this.track,this,p);
  }
 });
 p.v=pub('video');p.a=pub('audio');
 p.getTrackPublication=k=>k===source.ScreenShare?p.v:p.a;
 room.remoteParticipants.set(suffix,p);room.emit('trackPublished',p.v,p);
 return p;
}
(async()=>{
 assert.equal(run('selected'),2);
 assert.equal(run('ui.shareChoices.dataset.previous'),'w');
 tabs[3].onclick();assert.equal(sent.at(-1),'choice|3w');
 assert.equal(run('busy()'),false);
 msg({group:'sfu',cpu:false});msg({selfName:'测试昵称'});
 msg({net:true,epoch:1,card:'LAN',v4:true,bound:true,checking:false,cards:[]});await flush();
 assert.equal(run('team.online'),true);assert.equal(room.opts.autoSubscribe,false);
 const rt=run("new RTCPeerConnection({iceServers:[{urls:'stun:external.test'}]})");
 assert.equal(rt.config.iceServers[0].urls,'turn:127.0.0.1:4321?transport=udp');assert.equal(rt.config.iceTransportPolicy,'relay');
 assert.equal(rt.valid({candidate:'candidate:0 1 UDP 100 192.0.2.1 7882 typ host'}),true);
 assert.equal(rt.valid({candidate:'candidate:0 1 UDP 100 192.0.2.2 7882 typ host'}),false);
 assert.equal(rt.valid({candidate:'candidate:0 1 UDP 100 192.0.2.1 8888 typ host'}),false);
 run("NativeVideo.pick=fixturePick;choose(3)");await run('share(true)');await flush();
 assert.equal(run('publishing.ready'),true);
 assert.equal(sent.includes('choice|3d'),true);
 assert.equal(run('ui.shareChoices.dataset.previous'),'d');
 assert.equal(room.published.length,2);assert.equal(room.published[0].o.source,source.ScreenShare);
 assert.equal(room.published[1].o.source,source.ScreenShareAudio);assert.equal(room.published[0].o.simulcast,false);
 assert.equal(room.published[0].o.screenShareEncoding.maxFramerate,60);
 assert.equal(room.options.publishDefaults.videoCodec,'h264');assert.equal(room.options.publishDefaults.backupCodec,false);
 assert.equal(room.published[0].o.videoCodec,'h264');assert.equal(room.published[0].o.backupCodec,false);
 const a=addPeer('A'),b=addPeer('B');await flush();
 assert.equal(run('team.list().length'),2);assert.equal(a.v.isSubscribed,false);
 run("change('watch')");await run("watch('A'.repeat(26))");await flush();
 assert.equal(a.v.isSubscribed,true);assert.equal(b.v.isSubscribed,false);
 await run("watch('B'.repeat(26))");await flush();
 assert.equal(a.v.isSubscribed,false);assert.equal(b.v.isSubscribed,true);
 assert.equal(run('publishing.ready'),true);
 assert.equal(run('watchers.size'),1);
 assert.equal(room.attrs.tpWatching,'B'.repeat(26));
 run('for(const x of watchers.values()){x.video.videoWidth=1920;x.video.onplaying()}');await flush();
 a.attributes.tpWatching=run('publishing.code');
 room.emit('participantAttributesChanged',a.attributes,a);await flush();
 assert.equal(run('audienceRows(publishing)[0].alias'),'A');
 assert.equal(run('focused.video.muted'),false);
 room.emit('reconnecting');await flush();
 assert.equal(run('focused.lost && publishing.lost'),true);
 room.emit('reconnected');await flush();
 assert.equal(run('focused.lost || publishing.lost'),false);
 assert.equal(run('watchers.size'),1);
 assert.equal(room.attrs.tpWatching,'B'.repeat(26));
 run('ui.mute.onclick()');assert.equal(run('focused.video.muted'),true);
 run("change('share');ui.pause.onclick()");await flush();
 assert.equal(room.attrs.tpPaused,'1');assert.equal(room.published[0].track.mediaStreamTrack.enabled,false);
 run('ui.pause.onclick();stopSession(focused)');await flush();
 assert.equal(room.attrs.tpWatching,'');assert.equal(a.v.isSubscribed,false);
 assert.equal(room.published.length,2);assert.equal(run('watchers.size'),0);
 run('ui.ownStop.onclick()');await flush();
 assert.equal(room.published.length,0);assert.equal(run('busy()'),false);assert.equal(run('team.online'),true);
 msg({net:true,epoch:2,checking:false,bound:true,card:'LAN',risk:'VPN test',v4:true});
 assert.equal(run('team.online'),false);assert.equal(run('pathing.ok()'),false);
 run('ui.startMonitor.onclick()');assert.equal(run('ui.warn.open'),true);
 run('ui.cancelRisk.onclick()');assert.equal(run('publishing'),null);
 const postOK=web.postMessage;
 const fakeLogin=error=>{web.postMessage=s=>{
  if(!s.startsWith('sfu|'))return postOK(s);
  queueMicrotask(()=>ctx.receiveSfu({requestId:JSON.parse(s.slice(4)).requestId,error}));
 }};
 msg({net:true,epoch:1,card:'LAN',v4:true,bound:true,checking:false,cards:[]});
 for(const code of ['N2','N3','N4','N7','N8','PRIVATE']) {
  fakeLogin(code);
  await assert.rejects(run('team.connect()'));await flush();
  assert.equal(run('team.online'),false);
  assert.equal(run('ui.teamState.textContent').split(' ')[0],code==='PRIVATE'?'N2':code);
  assert.equal(run('team.issue.includes("PRIVATE")'),false);
 }
 web.postMessage=postOK;
 const join=Room.prototype.connect;
 Room.prototype.connect=async()=>{throw Error('unexpected')};
 await assert.rejects(run('team.connect()'));await flush();
 assert.match(run('team.issue'),/^N5 /);
 assert.equal(run('pathing.route'),'secureTCP');
 assert.equal(run('pathing.config({}).iceServers[0].urls'),'turn:127.0.0.1:4322?transport=tcp');
 assert.equal(run('pathing.config({}).iceTransportPolicy'),'relay');
 assert.equal(run('pathing.nextRoute();pathing.route'),'secure');
 assert.equal(run('pathing.config({}).iceServers[0].urls'),'turn:127.0.0.1:4323?transport=udp');
 assert.equal(run('pathing.nextRoute();pathing.route'),'nat');
 await run('team.close(true)');
 Room.prototype.connect=async()=>{run('attempt.ice=true');throw Error('unexpected')};
 await assert.rejects(run('team.connect()'));await flush();
 assert.match(run('team.issue'),/^N6 /);
 assert.equal(run('pathing.route'),'secureTCP');
 run('ui.probeText.textContent=team.issue');
 Room.prototype.connect=()=>new Promise(()=>{});
 const stalled=run('team.connect()');await flush();room.emit('disconnected');
 await assert.rejects(stalled);await flush();
 Room.prototype.connect=join;
 await run('team.connect()');await flush();
 assert.equal(run('team.online'),true);assert.equal(run('team.issue'),'');
 assert.equal(run('ui.probeText.textContent'),'已恢复北京服务器连接。');
 run("team.close(true);if(pathing.route!=='nat'){pathing.nextRoute();if(pathing.route!=='nat')pathing.nextRoute()}");
 const calls=[];
 ctx.setTimeout=(cb,ms)=>{if(ms===420)queueMicrotask(cb)};
 Room.prototype.connect=async function(...args){
  calls.push(run('pathing.route'));
  if(calls.length<3){run('attempt.ice=true');throw Error('unreachable')}
  return join.apply(this,args);
 };
 await run('share(true)');await flush();
 assert.deepEqual(calls,['nat','secureTCP','secure']);
 assert.equal(run('publishing.ready'),true);
 assert.equal(room.published.length,2);
 run('ui.ownStop.onclick();team.close(true)');
 let resume;
 ctx.setTimeout=(cb,ms)=>{if(ms===420)resume=cb};
 calls.length=0;
 const pendingShare=run('share(true)');await flush();
 assert.equal(run('!!publishing&&!publishing.ready'),true);
 run('stopSession(publishing)');resume();await pendingShare;await flush();
 assert.equal(calls.length,1);
 assert.equal(run('publishing'),null);
 // Deterministic fake WebRTC events. Only the SDK's type definitions are used.
 Room.prototype.connect=join;
 const clocks=new Map();let timerId=0;
 ctx.setTimeout=(cb,ms)=>{clocks.set(++timerId,{cb,ms});return timerId};
 ctx.clearTimeout=id=>clocks.delete(id);
 const hasTimer=ms=>[...clocks.values()].some(t=>t.ms===ms);
 const fire=ms=>{
  const match=[...clocks].find(([,t])=>t.ms===ms);
  assert.ok(match,'no active timer for '+ms+' ms');clocks.delete(match[0]);match[1].cb();
 };
 function resetRoute(route){
  run('team.close(true)');
  for(let i=0;i<4&&run('pathing.route')!==route;i++)run('pathing.nextRoute()');
  assert.equal(run('pathing.route'),route);
 }
 const net=extra=>msg({net:true,epoch:1,card:'LAN',v4:true,bound:true,checking:false,cards:[],...extra});
 const defer=()=>{let resolve;const promise=new Promise(r=>{resolve=r});return {promise,resolve}};
 let gate;
 Room.prototype.connect=function(url,tok,opts){this.opts=opts;gate=defer();return gate.promise};
 resetRoute('secureTCP');
 // Native sequence counters arrived in the login callback before the slower
 // network UI poll. A late snapshot for a previous attempt must not imply N13.
 mediaBaseline={sent:5,accepted:4,flows:11,iceSent:40,iceReceived:32,rejected:2,routeBlocks:1};
 const old=run('team.connect()');await flush();
 assert.equal(hasTimer(16000),true);assert.equal(room.opts.peerConnectionTimeout,18000);
 const oldRoom=room,oldGate=gate;
 room.emit(LK.RoomEvent.SignalConnected);
 assert.equal(hasTimer(16000),false);assert.equal(hasTimer(17000),true);
 net({mediaAccepted:4,mediaAttempts:5,iceSent:40,iceReceived:32,directFlows:11,routeBlocks:1,rejected:2});
 room.emit(LK.RoomEvent.Disconnected,'PRIVATE');
 await assert.rejects(old);await flush();
 assert.match(run('team.issue'),/^N11 /);
 assert.equal(sent.includes('net-snapshot'),true);
 const tls=run('team.connect()');await flush();
 assert.match(run('ui.teamState.textContent'),/重试 1/);
 oldRoom.emit(LK.RoomEvent.SignalConnected);oldGate.resolve();await flush();
 assert.equal(hasTimer(16000),true);assert.equal(run('team.online'),false);
 room.emit(LK.RoomEvent.SignalConnected);
 const peer=run('new RTCPeerConnection({})');
 peer.connectionState='connecting';
 peer.sctp={transport:{state:'connecting'}};
 peer.emit('icecandidate',{candidate:{type:'relay',candidate:'PRIVATE'}});
 peer.emit('icecandidateerror',{errorCode:701,errorText:'PRIVATE'});
 peer.iceConnectionState='checking';peer.emit('iceconnectionstatechange');
 net({mediaAccepted:5,mediaAttempts:6,iceSent:42,iceReceived:33,dtlsSent:1,dtlsReceived:0,mediaTx:235,mediaRx:137,directFlows:12});
 fire(17000);await assert.rejects(tls);await flush();
 assert.match(run('team.issue'),/^N13 /);
 assert.match(run('team.issue'),/已发媒体握手，未见回复/);
 assert.match(run('team.attempts().at(-1)'),/N13 媒体等待超时/);
 assert.match(run('team.attempts().at(-1)'),/ICE 发\/收 2\/1/);
 assert.match(run('team.attempts().at(-1)'),/ICE 错误 701/);
 assert.equal(run('team.attempts().length'),6);
 run('ui.healthOpen.onclick()');
 const report=run('ui.reportText.value');
 assert.match(report,/8443 累计字节 发 235 \/ 收 137/);
 assert.match(report,/N13/);
 assert.match(report,/PC1 connecting ICE checking DTLS connecting/);
 assert.doesNotMatch(report,/PRIVATE|MOCK|192\.0\.2\.1|127\.0\.0\.1|secret|测试昵称/);
 run('ui.healthClose.onclick()');
 resetRoute('nat');
 const fallback=run('team.connect()');await flush();
 room.emit(LK.RoomEvent.SignalConnected);
 assert.equal(hasTimer(16000),false);assert.equal(hasTimer(8500),true);
 assert.equal(room.opts.peerConnectionTimeout,9500);
 fire(8500);await assert.rejects(fallback);await flush();
 assert.match(run('team.issue'),/^N6 /);
 resetRoute('secureTCP');
 const slowSignal=run('team.connect()');await flush();
 fire(16000);await assert.rejects(slowSignal);await flush();
 assert.match(run('team.issue'),/^N5 /);
 assert.match(run('team.attempts().at(-1)'),/信令等待超时/);
 resetRoute('secureTCP');
 const success=run('team.connect()');await flush();
 room.emit(LK.RoomEvent.SignalConnected);gate.resolve();await success;await flush();
 assert.equal(hasTimer(17000),false);assert.equal(run('team.online'),true);assert.equal(run('team.issue'),'');
 assert.match(run('team.attempts().at(-1)'),/成功/);
 console.log('PASS split signal/media timers, retry history, ICE and DTLS diagnostics, redaction and late counters');

 // Publishing H.264 only must never turn a decoder or a silent source into a
 // false encoder failure. Unsupported senders can still watch their teammates.
 ctx.RTCRtpSender={getCapabilities:()=>({codecs:[{mimeType:'video/VP8'}]})};
 await run('share(true)');await flush();
 assert.equal(run('publishing'),null);assert.equal(room.published.length,0);
 assert.match(run('ui.notice.textContent'),/本机缺少 H\.264/);
 assert.equal(run('team.online'),true);
 ctx.RTCRtpSender.getCapabilities=()=>({codecs:[{mimeType:'video/H264'},{mimeType:'video/rtx'}]});
 room.localParticipant.enabledPublishVideoCodecs=[{mime:'video/VP8'}];
 await run('share(true)');await flush();
 assert.equal(run('publishing'),null);
 assert.match(run('ui.notice.textContent'),/服务器未提供 H\.264/);
 room.localParticipant.enabledPublishVideoCodecs=[{mime:'video/h264'}];
 const publish=room.localParticipant.publishTrack;
 room.localParticipant.publishTrack=async(...args)=>Object.assign(await publish(...args),{mimeType:'video/VP8'});
 await run('share(true)');await flush();
 assert.equal(run('publishing'),null);assert.equal(room.published.length,0);
 assert.match(run('ui.notice.textContent'),/未能协商 H\.264/);
 room.localParticipant.publishTrack=publish;
 ctx.RTCRtpSender.getCapabilities=()=>null;
 ctx.localStorage.getItem=key=>{assert.notEqual(key,'tp_codec');return ''};
 await run('share(true)');await flush();
 assert.equal(run('publishing.ready'),true);
 assert.equal(room.published[0].o.videoCodec,'h264');assert.equal(room.published[0].o.backupCodec,false);
 for(const [name,frames] of [['H264',15],['VP8',0],['unknown',10],['',10],['rtx',8]]){
  assert.equal(run('team.verifyCodec(publishing,'+JSON.stringify(name)+','+frames+')'),true);
 }
 assert.equal(run('team.verifyCodec(publishing,"VP8",14)'),false);
 assert.equal(run('publishing'),null);assert.equal(run('team.online'),true);
 assert.equal(room.published.length,0);
 console.log('PASS H.264 publish policy, no unknown or idle false positive, fallback rejection without leaving');
 // Use the real route selector and RTCPeerConnection subclass. No SDK network,
 // device, external address or native process is available in this VM.
 run('team.close(true)');
 const activePorts=['nat','secureTCP','secure'].map((Kind,i)=>({Kind,Port:4321+i,Username:'fake',Credential:'secret'}));
 const directPorts=[...activePorts,
  ...[0,-1,1023,65536,4200.5,'8080',null].map(Port=>({Kind:'localTLS',Port})),
  {Kind:'untrusted',Port:9999,Username:'fake',Credential:'secret'},
  {Kind:'localTLS',Port:4324}];
 let epoch=3;
 const reportCard=(extra={})=>net({epoch,card:'LAN '+epoch,directAvailable:true,...extra});
 web.postMessage=s=>{
  if(!s.startsWith('card-rtc|'))return postOK(s);
  const [,key,id]=s.split('|');
  queueMicrotask(()=>{
   // A stale reply with the same request token must be ignored.
   msg({epoch:+key-1,token:+id,directPorts:[{Kind:'localTLS',Port:6789}]});
   msg({epoch:+key,token:+id,directPorts});
  });
 };
 mediaBaseline={sent:0,accepted:0};
 reportCard();await run('pathing.prepare()');
 assert.equal(run('pathing.routeCount'),4);
 const routes=[],sockets=[];
 const eventCandidate=()=>({candidate:{type:'host'},stopImmediatePropagation(){this.stopped=true}});
 const udp='candidate:abc 1 udp 2130706431 192.0.2.1 7882 typ host';
 const tcp='candidate:abc 1 tcp 1234 192.0.2.1 7881 typ host tcptype passive';
 let succeedOn='localTLS';
 Room.prototype.connect=async function(...args){
  routes.push(run('pathing.route'));
  const socket=run("new RTCPeerConnection({iceServers:[{urls:'stun:external.test'}],iceCandidatePoolSize:5})");
  sockets.push(socket);
  this.emit(LK.RoomEvent.SignalConnected);
  socket.iceConnectionState='checking';socket.emit('iceconnectionstatechange');
  if(routes.at(-1)!==succeedOn){
   if(routes.at(-1)!=='nat'){
    mediaBaseline={sent:mediaBaseline.sent+1,accepted:mediaBaseline.accepted+1};
    reportCard({mediaAccepted:mediaBaseline.accepted,mediaAttempts:mediaBaseline.sent});
   }
   throw Error('simulated blocked media');
  }
  socket.iceConnectionState='connected';socket.emit('iceconnectionstatechange');
  return join.apply(this,args);
 };
 const connectWithRetries=async attempts=>{
  const operation=run('share(true)');await flush();
  for(let i=1;i<attempts;i++){
   assert.equal(hasTimer(420),true);
   assert.equal(run('publishing.ready'),false);
   fire(420);await flush();
  }
  assert.equal(run('publishing.ready'),true);
  await operation;
 };
 await connectWithRetries(2);
 assert.deepEqual(routes,['nat','localTLS']);
 assert.match(run('team.attempts().at(-2)'),/N6 /);
 assert.match(run('team.attempts().at(-1)'),/本机直通.*成功/);
 assert.equal(room.published.length,2);
 const [primary,local]=sockets;
 assert.equal(primary.sameRoute(),false);
 assert.throws(()=>primary.setConfiguration({}),/Route changed/);
 await primary.addIceCandidate({candidate:udp});assert.equal(primary.added.length,0);
 assert.equal(local.localPort,4324);
 for(const reset of [false,true]){
  if(reset)local.setConfiguration({iceServers:[{urls:'turn:external.test'}],iceCandidatePoolSize:10});
  assert.equal(local.config.iceServers.length,0);assert.equal(local.config.iceTransportPolicy,'all');
  assert.equal(local.config.iceCandidatePoolSize,0);
 }
 const localEvent=eventCandidate();
 local.emit('icecandidate',localEvent);assert.equal(localEvent.stopped,true);
 const invalid=[
  udp.replace('192.0.2.1','192.0.2.8'),udp.replace('192.0.2.1','127.0.0.1'),
  udp.replace('7882','7881'),udp.replace('7882','4324'),tcp.replace('7881','7882'),
  tcp.replace('passive','active'),tcp.replace(' tcptype passive',''),tcp.replace('host','relay'),
  udp.replace(' 1 udp ',' 2 udp '),udp.replace('host','srflx'),udp.replace('udp','sctp'),
  udp.replace('candidate:abc','candidate:'),udp.replace('192.0.2.1','host.invalid')
 ];
 for(const candidate of invalid.concat([udp+'\r\na='+tcp,{candidate:udp}]))await local.addIceCandidate({candidate});
 assert.equal(local.added.length,0);
 for(const candidate of [udp,tcp,udp+' generation 0 network-cost 50']){
  const original={candidate,sdpMid:'v',sdpMLineIndex:1,usernameFragment:'fixture'};
  await local.addIceCandidate(original);
  const result=local.added.at(-1);
  assert.ok(result!==original);
  assert.ok(/^candidate:\S+ 1 tcp \d+ 127\.0\.0\.1 4324 typ host tcptype passive$/.test(result.candidate));
  for(const key of ['sdpMid','sdpMLineIndex','usernameFragment'])assert.equal(result[key],original[key]);
 }
 const expected=local.added[0].candidate;
 await local.addIceCandidate(null);await local.addIceCandidate({candidate:''});
 assert.equal(local.added.length,5);assert.equal(local.added[3],null);assert.equal(local.added[4].candidate,'');
 for(const candidate of [udp,tcp]){
  const sdp=['v=0','a=mid:v',...[...invalid,candidate].map(c=>'a='+c),'a=end-of-candidates',''].join('\n');
  await local.setRemoteDescription({type:'answer',sdp});
  assert.equal(local.remote.type,'answer');
  assert.ok(local.remote.sdp===['v=0','a=mid:v','a='+expected,'a=end-of-candidates',''].join('\r\n'));
 }
 const beforeCard=room,trackBeforeCard=run('publishing.stream.getVideoTracks()[0]');
 epoch++;reportCard();await flush();
 assert.equal(beforeCard.disconnected,true);assert.equal(beforeCard.published.length,0);
 assert.equal(run('publishing'),null);assert.equal(trackBeforeCard.readyState,'ended');
 assert.equal(run('pathing.localPort'),0);assert.equal(run('team.online'),false);
 assert.equal(sent.includes('card-end'),true);
 // Same kind and same local port, different NIC generation. The old PC must
 // not be allowed to inherit the next generation's bridge.
 await run('pathing.prepare()');resetRoute('localTLS');
 assert.equal(run('pathing.localPort'),local.localPort);assert.equal(local.sameRoute(),false);
 assert.throws(()=>local.setConfiguration({}),/Route changed/);
 await local.addIceCandidate({candidate:udp});assert.equal(local.added.length,5);
 await local.setRemoteDescription({type:'answer',sdp:'v=0\r\na='+udp+'\r\n'});
 assert.ok(!local.remote.sdp.includes('a=candidate:'));
 routes.length=0;resetRoute('nat');succeedOn='secure';
 await connectWithRetries(4);
 assert.deepEqual(routes,['nat','localTLS','secureTCP','secure']);
 assert.equal(run('team.online'),true);assert.equal(room.published.length,2);
 assert.equal(run("team.attempts().slice(-4).filter(v=>v.includes('N13 ')).length"),2);
 run('ui.ownStop.onclick()');await flush();
 // A source chosen before the first handshake may be cancelled from either
 // tab, and a late sign-in may never republish a cancelled selection.
 let resolveRoom;
 Room.prototype.connect=function(){return new Promise(resolve=>resolveRoom=resolve)};
 for(const action of ['share','watch','deadline','adapter']){
  resetRoute('nat');
  const start=run("change('share');share(true)");await flush();
  assert.equal(hasTimer(68000),true);
  const video=run('publishing.stream.getVideoTracks()[0]');
  const staleRoom=room;
  if(action==='deadline'){fire(68000);assert.match(run('ui.notice.textContent'),/开屏超时/)}
  else if(action==='watch')run("change('watch');ui.ownStop.onclick()");
  else if(action==='adapter'){epoch++;reportCard()}
  else run('ui.stop.onclick()');
  await flush();
  assert.equal(run('publishing'),null);assert.equal(hasTimer(68000),false);
  assert.equal(video.readyState,'ended');
  resolveRoom();await start;await flush();
  assert.equal(staleRoom.published.length,0);
  if(action==='adapter')assert.equal(staleRoom.disconnected,true);
 }
 console.log('PASS localTLS selection, SDP and trickle restrictions, stale adapter, port reuse and all four startup paths');
 console.log('PASS cancellation from both tabs, 68s deadline and late sign-in after adapter change');
 console.log('PASS automatic 8443 backup, source retained through two retries, cancel stops pending publish');
 console.log('PASS login, room, ICE, stalled connection recovery and redaction');
 console.log('PASS disconnect/reconnect and risk consent');
 console.log('PASS single SFU, ICE allowlist, simultaneous publish and switch single viewer, roster, pause, mute, exit');
})().catch(e=>{console.error(e);process.exitCode=1});

