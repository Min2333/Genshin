'use strict';
const $=id=>document.getElementById(id);
const native=window.chrome?.webview,post=m=>native?.postMessage(m);
const profiles=[
 {w:1280,h:720,fps:30,rate:1600000},{w:1280,h:720,fps:60,rate:3000000},
 {w:1920,h:1080,fps:30,rate:4000000},{w:1920,h:1080,fps:60,rate:6000000}
];
// Each connection owns its callbacks and media for its entire lifetime.
// Changing the visible tab never reassigns or disposes a connection.
let selected=1,mode='share',publishing=null,toastTimer=0;
const watchers=new Map(),preview=$('screen');
let current=null,focused=null;
const playerLevels=new Map();
let appConsent=null;
const ui=new Proxy({}, {get:(_,key)=>{
 if(current?.role==='watch'&&key==='screen')return current.video;
 if(current?.role==='watch'&&key==='assistScreen')return current.canvas;
 return $(key);
}});
let lastTray='',updateReserved=false;
function reserveIdleUpdate(){
 if(busy()||pathing.testing||document.querySelector('dialog[open]')||document.fullscreenElement)return false;
 updateReserved=true;document.body.inert=true;return true;
}
function reportTray(){
 const message='tray|'+watchers.size+'|'+0+'|'+Number(!!publishing?.paused);
 if(message!==lastTray){lastTray=message;post(message)}
}
const busy=()=>!!(publishing||watchers.size);
const active=x=>!!x&&(x===publishing||watchers.get(x.code)===x);
// One very small pre-rendered burst on entering the idle screen. The static
// signal remains when disabled. No animation timer runs during media sessions.
const reducedMotion=matchMedia('(prefers-reduced-motion: reduce)');
let signalExpiry=0,signalMode='',panelAway=false;
function stopSignal(){
 clearTimeout(signalExpiry);signalExpiry=0;
 if(!ui.signalMotion.hidden){ui.signalMotion.hidden=true;ui.signalMotion.removeAttribute('src')}
}
function syncSignal(){
 if(busy()||document.hidden||panelAway||reducedMotion.matches||
    pref('effects')==='0'||matchMedia('(max-height:480px)').matches||!ui.art.getClientRects().length||!ui.signalMotion.parentElement.getClientRects().length){
  signalMode='';stopSignal();return;
 }
 if(signalMode===mode)return;
 stopSignal();signalMode=mode;
 ui.signalMotion.src='signal.gif';ui.signalMotion.hidden=false;
 signalExpiry=setTimeout(stopSignal,2250);
}
document.addEventListener('visibilitychange',syncSignal);
reducedMotion.addEventListener('change',syncSignal);
window.addEventListener('blur',stopSignal);
window.addEventListener('pagehide',stopSignal);
const alphabet='ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
const genCode=()=>Array.from(crypto.getRandomValues(new Uint8Array(26)),v=>alphabet[v&31]).join('');
const status=(msg,ok=false)=>{
 clearTimeout(toastTimer);ui.notice.textContent=msg;ui.notice.className=ok?'info':'';ui.notice.hidden=!msg;
 if(msg&&ok)toastTimer=setTimeout(()=>{ui.notice.hidden=true},6000);
};
function subtitle(x,msg){
 x.note=msg;
 if(current===x){ui.assistNote.hidden=!msg;ui.assistNote.textContent=msg}
}
function choose(k){
 selected=k;
 document.querySelectorAll('[data-profile]').forEach(b=>b.setAttribute('aria-pressed',+b.dataset.profile===k));
 const {smart,uploadMbps}=Meter.options();
 const cap=Adaptive.profile(profiles[k]).rate/1000000;
 ui.bandwidth.textContent=(k===3?'优先 60 帧 · ':'')+'上传约 '+Math.min(cap,smart&&uploadMbps?uploadMbps:cap)+' Mbps';

}
const savedChoice=/^[0-3][wdu]$/.test(window.tpSavedChoice)?window.tpSavedChoice:'1u';
let previousSource=savedChoice[1];
function rememberChoice(source=previousSource){
 previousSource=source;
 ui.shareChoices.dataset.previous=source;
 post('choice|'+selected+source);
}
ui.shareChoices.dataset.previous=previousSource;
document.querySelectorAll('[data-profile]').forEach(b=>b.onclick=()=>{
 choose(+b.dataset.profile);rememberChoice();
});
choose(+savedChoice[0]);
ui.pinPanel.onclick=()=>post(ui.pinPanel.getAttribute('aria-pressed')==='true'?'unpin-panel':'pin-panel');
const risk=pathing.risk,netUI=pathing.paint,confirmNetwork=pathing.guard;
function elapsed(t){const n=Math.max(0,Math.floor((Date.now()-t)/1000));return [Math.floor(n/60),n%60].map(x=>String(x).padStart(2,'0')).join(':')}
function session(role){
 return {role,start:Date.now(),allowed:risk(),peers:new Set(),profile:Adaptive.profile(profiles[selected]),
  ready:false,paused:false};
}
function cover(t='',note='',spin=true){
 ui.cover.hidden=!t;ui.coverTitle.textContent=t;ui.coverNote.textContent=note;
 ui.cover.querySelector('i').hidden=!spin;
}
function updateTime(){
 if(!current&&!publishing&&!ui.time.textContent)return;
 ui.time.textContent=current?elapsed(current.start):'';
 if(publishing){
  const x=publishing;
  if(current===x&&!x.ready&&x.openUntil){
   const remaining=Math.max(0,Math.ceil((x.openUntil-Date.now())/1000));
   ui.coverTitle.textContent=(team.online?'正在开启共享':'正在连接北京服务器')+' · '+remaining+' 秒';
   ui.coverNote.textContent=(x.entire?'整屏可能包含其他窗口和通知。':'仅共享所选窗口。')+'可点「取消开屏」停止采集。';
  }
  ui.ownStatus.textContent=(x.paused?'已暂停':x.ready?(x.idleSaving?'共享中 · 节能':x.entire?'整屏共享中':'窗口共享中'):x.stream?'准备共享':'选屏中')+(x.ready?' '+elapsed(x.start):'');
 }
}
setInterval(updateTime,1000);
function updateStats(){
 const x=current,host=x===publishing&&!!x;
 if(x?.role==='watch')team.renderName(ui.summary,x.displayName,x.g,x.alias);
 else team.renderName(ui.summary,host&&!audienceRows(x).length?(x.idleSaving?'0 人在看 · 节能中':'0 人在看 · 等待队友'):'');
 ui.resolution.textContent=x?.resolution||'';
 ui.route.textContent=x?.route||'';
 ui.traffic.textContent=x?.traffic||'';
 ui.assistNote.hidden=!x?.note;ui.assistNote.textContent=x?.note||'';
 Meter.render(x);
}
function draw(){
 current=mode==='share'?publishing:focused;
 const s=current,local=mode==='share',viewing=mode==='watch';
 for(const n of ['share','watch']){
  const tab=$(n+'Tab');
  tab.setAttribute('aria-pressed',mode===n);
  tab.dataset.live=!!(n==='share'?publishing?.ready:watchers.size);
  if(n==='share'){
   tab.dataset.paused=!!publishing?.paused;
   tab.title=publishing?.paused?'我的共享已暂停':publishing?.ready?'正在共享，点击查看状态':'打开我的共享';
  }
 }
 ui.setup.hidden=!local||!!publishing;
 ui.join.hidden=!viewing;
 ui.session.hidden=!s;
 ui.art.hidden=!!s&&(viewing||s.ready);
 ui.hostPanel.hidden=!local||!s?.ready;ui.watchPanel.hidden=!viewing||!s?.ready;
 ui.ownBar.hidden=local||!publishing;
 ui.ownSound.disabled=!publishing?.stream;
 ui.ownStop.textContent=publishing?.ready?'结束共享':'取消开屏';
 ui.pause.hidden=!local||!s?.ready;
 ui.full.hidden=!viewing||![...watchers.values()].some(x=>x.ready);
 ui.stop.querySelector('span').textContent=local?(s?.ready?'结束共享':'取消开屏'):!s?.ready?'取消连接':'退出观看';
 ui.live.hidden=!s?.ready;
 ui.liveText.textContent=s?.lost?'正在重连':viewing?'正在观看':s?.paused?'已暂停':s?.idleSaving?'共享中 · 节能':s?.entire?'整屏共享中':'窗口共享中';
 ui.pause.textContent=s?.paused?'继续共享':'暂停共享';
 document.body.className=viewing&&s?'playing':local&&s?.ready?'live':'';

 document.title='同屏 · '+(publishing?(publishing.paused?'已暂停':publishing.ready?'共享中':'准备开屏')+(watchers.size?' · 观看 '+watchers.size+' 人':''):
   watchers.size?'观看 '+watchers.size+' 人':'游戏共享');
 preview.hidden=!local||!publishing?.ready;
 if(preview.hidden&&preview.srcObject)preview.srcObject=null;
 if(!preview.hidden&&preview.srcObject!==publishing.stream){
  preview.muted=true;preview.srcObject=publishing.stream;preview.play().catch(()=>{});
 }
 if(publishing?.ready)ui.tip.textContent=publishing.entire?
  (publishing.compatibility?(publishing.borderless?'整屏兼容模式':'整屏兼容模式，可能有黄框'):'正在共享整屏')+'，包含通知和其他窗口。点 × 仍会共享，右键托盘图标可停止。':
  publishing.borderless===false?'Windows 暂未授权无边框，窗口可能有黄线。点 × 仍会共享，右键托盘图标可停止。':'点 × 收到托盘，窗口共享继续。右键托盘中的同屏图标可停止。';
 if(local&&s&&!s.ready){
  const picked=s.confirmed||s.stream;
  cover(picked?'正在创建共享':'等待选择并确认画面',picked?(s.entire?'整屏共享会包含这块显示器上的所有窗口和通知。':'只共享你选中的窗口。'):'可以在选择器中切换窗口或整屏，确认后才会共享。');
 }
 else if(local&&s?.paused)cover('共享已暂停','已停止发送画面和声音',false);
 else cover();
 // Stats and roster redraws must not keep the playback overlays awake.
 const playback=viewing&&s?.ready?s.code:'';
 if(playback!==stageView){
  stageView=playback;
  if(playback)showControls();else hideControls();
 }
 ui.gallery.hidden=!viewing||!s;
 ui.gallery.dataset.count=watchers.size;
 for(const x of watchers.values()){
  x.tile.hidden=focused!==x;
  const t=x.paused?'已暂停':x.lost?'正在重连':!x.ready?'连接中…':'';
  x.state.textContent=t;x.state.hidden=!t;
  x.video.hidden=x.paused;
  x.canvas.hidden=true;
  x.tile.setAttribute('aria-pressed',focused===x);
  x.tile.setAttribute('aria-label',x.alias+' 的共享画面');
 }
 updateTime();updateStats();updateSound();netUI();team.display();reportTray();syncSignal();
 if(typeof renderAudience==='function')renderAudience(publishing);
}
function change(n){
 if(!['share','watch'].includes(n))return;
 if(n!=='watch'&&document.fullscreenElement)document.exitFullscreen().catch(()=>{});
 mode=n;status('');draw();
 window.scrollTo(0,0);
 if(n==='watch')team.net();
}
for(const n of ['share','watch'])$(n+'Tab').onclick=()=>change(n);
ui.help.onclick=()=>ui.guide.showModal();ui.closeHelp.onclick=()=>ui.guide.close();
ui.sound.onchange=()=>ui.audioHelp.textContent=ui.sound.checked?(pref('soundScope')==='system'?'电脑声含通知，排除 Oopz 和麦克风':'窗口只传应用声，整屏排除 Oopz'):'只传画面，语音继续用 Oopz';
if(native){
 native.addEventListener('message',e=>{
  const d=e.data;
  if(typeof d==='string'){if(d.startsWith('P'))pcm(d);return}
  if(typeof d.panelPinned==='boolean'){
   ui.pinPanel.setAttribute('aria-pressed',String(d.panelPinned));
   ui.pinPanel.title=d.panelPinned?'取消置顶':'窗口置顶';
  }
  if(d.choiceError)status('本次选择已生效，但未能保存到本机。');
  if(d.trayAction==='watch-stop'){if(focused)stopSession(focused);return}
  if(d.trayAction==='release-update'){updateReserved=false;document.body.inert=false;return}
  if(typeof d.minimized==='boolean'){panelAway=d.minimized;syncSignal()}
  const x=publishing;
  if(d.loadId&&x?.captureId===d.loadId&&Number.isInteger(d.loadSeq)&&x.loadPending===d.loadSeq&&
     typeof d.cpuHot==='boolean'&&x.gameGuard&&!x.paused&&performance.now()-x.loadAt<2800){
   x.loadPending=null;x.cpuSample={at:x.loadAt,hot:d.cpuHot};
  }
  if(d.capture==='started'&&x?.captureId&&x.captureId===d.id){
   x.confirmed=true;
   if(typeof d.entire==='boolean')x.entire=d.entire;
   x.borderless=d.borderless;
   x.compatibility=d.compatibility===true;
   x.appName=!x.entire&&typeof d.appName==='string'?d.appName.replace(/[\u0000-\u001f\u007f\u202a-\u202e\u2066-\u2069]/g,'').trim().slice(0,260):'';
   draw();
  }
  if(d.audio&&x&&x.sid&&d.sid===x.sid)audioState(x,d.audio,d.duplex===true);
 });
}
function stopStream(s){s?.getTracks().forEach(t=>t.stop())}
function releaseLink(x){
 clearInterval(x.timer);clearTimeout(x.deadline);
 if(x.role==='watch')team.detach(x);else stopStream(x.stream);
}
function stopSession(x,message='',ok=false,batch=false){
 if(!active(x))return;
 Diagnostics.remember(x);
 if(x.role==='share'){
  publishing=null;clearTimeout(x.idleTimer);x.idleTimer=null;Adaptive.stop(x);

  team.closeHost(x);
  stopSound(x);NativeVideo.stop(x);
  x.ac?.close().catch(()=>{});preview.srcObject=null;
  ui.sound.checked=true;ui.sound.onchange();
 }else if(x.role==='watch'){
  watchers.delete(x.code);
  x.video.onloadeddata=x.video.onplaying=x.video.onresize=null;
  x.video.muted=true;x.video.srcObject=null;x.tile.remove();
  if(focused===x)focused=watchers.values().next().value||null;
  if(!watchers.size){
   if(document.fullscreenElement)document.exitFullscreen().catch(()=>{});
  }
 }
 releaseLink(x);
 if(!batch){draw();status(message,ok)}
}
function endAll(message='',ok=false){
 for(const x of [publishing,...watchers.values()])stopSession(x,'',false,true);
 draw();status(message,ok);
}
function end(message='',ok=false){
 stopSession(current,message,ok);
}
function stopMine(){
 if(publishing)stopSession(publishing,publishing.ready?'共享已结束。':'已取消开屏。',true);
}
ui.stop.onclick=()=>mode==='share'?stopMine():end('',true);
ui.ownStop.onclick=stopMine;
window.addEventListener('pagehide',()=>{endAll();team.close()});

// Keep the same Opus track through a mute/unmute cycle. The silent track does
// not open a microphone or start Windows loopback. Every capture uses a fresh
// token so late packets from a previous sound or pause cycle are discarded.
function echoPossible(){
 const x=publishing;
 return !!(x?.audio&&!x.paused&&!x.duplex&&!x.appOnly);
}
function preferences(code){
 if(!playerLevels.has(code)){
  // Only remember settings in this running panel and for this stream ID.
  if(playerLevels.size>=64){
   for(const k of playerLevels.keys())if(!watchers.has(k)){playerLevels.delete(k);break}
  }
  playerLevels.set(code,{level:70,last:70,muted:false});
 }
 return playerLevels.get(code);
}
function hasSound(x){return !!x?.stream?.getAudioTracks().some(t=>t.readyState==='live')}
function playRemote(x){
 const v=x.video;
 v.play().catch(err=>{
  if(!active(x)||v.muted||err?.name!=='NotAllowedError')return;
  x.needClick=true;updateSound();v.play().catch(()=>{});
 });
}
function updateSound(){
 const p=publishing;
 const wants=!!p?.wantSound,app=!!p?.appOnly;
 ui.liveSound.checked=wants;ui.liveSound.disabled=!!p?.audioUnavailable;ui.ownSound.disabled=!!p?.audioUnavailable||!p?.stream;
 ui.liveSoundTitle.textContent=app?'只共享应用声音':'共享电脑声音';
 ui.liveSound.setAttribute('aria-label',ui.liveSoundTitle.textContent);
 ui.liveSoundText.textContent=p?.audioUnavailable?'声音通道未连接，本次仅共享画面':p?.audioFailed?(app?'无法隔离应用声音，仅共享画面':'无法隔离 Oopz，仅共享画面'):!wants?'只传画面，随时可以打开':app?(p.paused?'继续时仍只传 ':!p.audio?'正在切换到 ':'仅 ')+p.appName+' 及子进程':
  p?.paused?'继续共享时恢复声音':!p?.audio?'正在连接电脑声音…':
  p.duplex?'已排除 Oopz 和同屏，可同时收听':'已排除 Oopz，仍可能回传同屏声音';
 ui.liveSoundText.title=ui.liveSoundText.textContent;
 ui.ownSound.textContent=app?(!wants?'应用声 · 关':p.audio?'仅应用声':p.paused?'应用声 · 暂停':'切换中…'):'电脑声 · '+(wants?'开':'关');
 ui.ownSound.setAttribute('aria-pressed',wants);
 ui.ownSound.title=app&&!wants?'打开应用声音':app?'仅共享 '+p.appName+' 及子进程的声音，点击关闭':wants?'关闭我的电脑声音':'共享我的电脑声音';
 const f=focused,track=hasSound(f),has=track&&f.remoteAudio!==false,pref=f?.level;
 const value=pref?.level??70;
 // Mute the previous focus before opening the selected player. Publishing
 // audio is independent; warn about possible echo without changing volume.
 for(const x of watchers.values())if(x!==f)x.video.muted=true;
 for(const x of watchers.values()){
  const v=x.video,audible=x===f&&has&&!x.paused&&!x.level.muted&&!x.needClick&&value>0;
  const oldMuted=v.muted;
  v.volume=x.level.level/100;v.muted=!audible;
  x.badge.hidden=!audible;x.badge.textContent='收听中';
  if(audible&&oldMuted&&x.ready&&v.paused)playRemote(x);
 }
 const risk=echoPossible()&&has&&!f.paused;
 ui.listenApp.hidden=!risk||!p?.appName;
 ui.listenApp.title=ui.listenApp.hidden?'':'只分享 '+p.appName+' 及子进程的声音';
 ui.echoRow.hidden=!risk||(f.video.muted&&ui.listenApp.hidden);
 ui.echoNotice.textContent=f?.video.muted?'收听时可能回传声音':'可能回传队友声音';
 if(appConsent&&!validAppConsent())cancelAppConsent();
 ui.mute.disabled=ui.gain.disabled=!track;
 const silent=!track||pref.muted||f.needClick;
 const label=value+'%';
 const message=!track?'对方未开声音':f.needClick&&has?'点击开声':silent&&value?'静音 · '+label:
  f.paused?'已暂停 · '+label:!has?'对方无声 · '+label:label;
 ui.mute.querySelector('use').setAttribute('href',silent?'#quiet':'#speaker');
 ui.mute.title=(silent?'收听':'静音')+(f?.alias||'队友');
 ui.mute.setAttribute('aria-label',ui.mute.title);
 ui.mute.setAttribute('aria-pressed',String(silent));
 ui.gain.value=String(value);
 ui.gain.style.setProperty?.('--level',value+'%');
 ui.gain.setAttribute('aria-label',(f?.alias||'队友')+'的音量');
 ui.gain.setAttribute('aria-valuetext',message);
 ui.gain.title='音量 '+value+'%';
 ui.soundState.textContent=message;
 ui.soundState.classList.toggle('needsClick',!!f?.needClick&&has);
}
// The stop controls and normal volume row remain outside the video surface.
const stage=ui.stage;
let stageView='',hideTimer=0,hideAt=0;
function hideControls(){
 clearTimeout(hideTimer);hideTimer=0;
 stage.dataset.controls='false';
}
function expireControls(){
 const remaining=hideAt-performance.now();
 if(remaining>0)hideTimer=setTimeout(expireControls,remaining);
 else hideControls();
}
function showControls(){
 if(!stageView)return;
 if(stage.dataset.controls!=='true')stage.dataset.controls='true';
 hideAt=performance.now()+2000;
 if(!hideTimer)hideTimer=setTimeout(expireControls,2000);
}
for(const event of ['pointerenter','pointermove','pointerdown','keydown','focusin'])
 stage.addEventListener(event,showControls);
stage.addEventListener('pointerleave',hideControls);
window.addEventListener('blur',hideControls);
document.addEventListener('fullscreenchange',()=>{
 const on=document.fullscreenElement===stage;
 if(on)stage.append(ui.volumeBar);
 else ui.watchPanel.prepend(ui.volumeBar);
 ui.full.setAttribute('aria-label',on?'退出全屏':'全屏观看');
 ui.full.querySelector('use').setAttribute('href',on?'#collapse':'#expand');
 showControls();
});
function signal(x){if(active(x))team.syncAttributes()}
function stopSound(x){
 clearTimeout(x.audioTimer);
 const live=!!x.sid;
 x.sid='';x.audio=false;x.duplex=false;x.next=0;
 if(x.outTrack)x.outTrack.enabled=false;
 if(x.sources){for(const node of x.sources){try{node.stop();node.disconnect()}catch{}}x.sources.clear()}
 if(live)post('audio-off');
}
function audioState(x,state,duplex=false){
 if(!active(x))return;
 clearTimeout(x.audioTimer);
 const app=x.appOnly;
 if(state==='ok'&&x.wantSound&&!x.paused&&x.outTrack&&(!app||duplex)){
  x.audio=true;x.duplex=duplex;x.outTrack.enabled=true;
 }else{
  stopSound(x);x.wantSound=false;x.audioFailed=true;
  status(app?'无法单独采集应用声音，已停止传声。收听队友不受影响。':'电脑声已关闭。请确认 Oopz 正在运行，系统能够单独排除它的声音后再试。');
 }
 signal(x,'sound',!!x.audio);updateSound();
}
function setSound(x,on,appOnly=x?.appOnly){
 if(!x||!active(x)||x.role!=='share')return;
 stopSound(x);x.audioFailed=false;x.wantSound=on;x.appOnly=!!appOnly&&!x.entire;updateSound();
 if(!on||x.paused||!x.stream){signal(x,'sound',false);return}
 if(x.appOnly&&!x.appName)return audioState(x,'error');
 if(!native||!x.ac||!x.outTrack)return audioState(x,'error');
 const sid=x.sid=crypto.getRandomValues(new Uint32Array(1))[0].toString(16).padStart(8,'0');
 const live=()=>active(x)&&x.sid===sid;
 x.audioTimer=setTimeout(()=>{if(live())audioState(x,'error')},4500);
 x.ac.resume().then(()=>{
  if(live())post((x.appOnly?'app-sound:':'sound:')+sid);
 }).catch(()=>{if(live())audioState(x,'error')});
}
function pcm(str){
 const x=publishing;
 if(!x?.ac||!x.audio||x.paused||!str.startsWith('P'+x.sid+'|'))return;
 const a=x.ac,t=a.currentTime;
 if(x.next>t+.22)return;
 const b=atob(str.slice(x.sid.length+2));
 const bytes=Uint8Array.from(b,c=>c.charCodeAt(0)),src=new Int16Array(bytes.buffer);
 if(!src.length||src.length%2)return;
 const buf=a.createBuffer(2,src.length/2,48000);
 for(let c=0;c<2;c++){
  const data=buf.getChannelData(c);for(let i=0;i<data.length;i++)data[i]=src[2*i+c]/32768;
 }
 const node=a.createBufferSource();node.buffer=buf;node.connect(x.out);
 x.sources.add(node);node.onended=()=>{x.sources.delete(node);node.disconnect()};
 const start=x.next>t+.004?x.next:t+.065;node.start(start);x.next=start+buf.duration;
}
ui.liveSound.onchange=()=>setSound(publishing,ui.liveSound.checked);
ui.ownSound.onclick=()=>setSound(publishing,!publishing?.wantSound);
// The process name is descriptive only. The native host resolves the eligible
// process for the consented capture. Never pass an executable name or PID back.
function validAppConsent(){
 const c=appConsent;
 return !!(c&&mode==='watch'&&c.host===publishing&&c.viewer===focused&&
   c.sid===publishing?.sid&&c.name===publishing?.appName&&!ui.listenApp.hidden&&echoPossible());
}
function cancelAppConsent(){
 appConsent=null;
 if(ui.appSoundChoice.open)ui.appSoundChoice.close();
 ui.appSoundName.textContent='';
}
ui.listenApp.onclick=()=>{
 const x=publishing;
 if(!x?.appName||ui.listenApp.hidden||!echoPossible()||!focused||ui.appSoundChoice.open)return;
 appConsent={host:x,viewer:focused,sid:x.sid,name:x.appName};
 ui.appSoundName.textContent=x.appName;
 ui.appSoundChoice.showModal();
};
ui.appSoundChoice.oncancel=ui.appSoundCancel.onclick=cancelAppConsent;
ui.appSoundConfirm.onclick=()=>{
 const ok=ui.appSoundChoice.open&&validAppConsent();
 cancelAppConsent();
 if(ok)setSound(publishing,true,true);
};
ui.mute.onclick=()=>{
 const x=focused;if(!x||!hasSound(x))return;
 const p=x.level;
 p.muted=!(p.muted||x.needClick);
 if(!p.muted&&!p.level)p.level=p.last||70;
 x.needClick=false;updateSound();if(!p.muted)playRemote(x);
};
ui.soundState.onclick=()=>{if(focused?.needClick)ui.mute.click()};
ui.gain.oninput=()=>{
 const x=focused;if(!x||!hasSound(x))return;
 const p=x.level;p.level=+ui.gain.value;p.muted=!p.level;
 if(p.level)p.last=p.level;
 x.needClick=false;updateSound();
 if(p.level)playRemote(x);
};
function hasAudience(x){return team.audience(x).length>0}
function applyCadence(x){
 if(x!==publishing||!x.ready||x.paused||!x.captureId)return;
 const fps=x.idleSaving?2:(x.guardCap||x.profile.fps);
 if(fps===x.capFps)return;
 post('capfps|'+x.captureId+'|'+fps);x.capFps=fps;
}
function publicationActivity(x,wake=false){
 if(!x||x!==publishing||!x.ready)return;
 if(x.paused||wake||hasAudience(x)){
  clearTimeout(x.idleTimer);x.idleTimer=null;
  const changed=x.idleSaving;
  x.idleSaving=false;
  applyCadence(x);
  if(changed){
   
   Meter.reset(x);draw();
  }
  return;
 }
 applyCadence(x);
 if(x.idleTimer!=null||x.idleSaving)return;
 const capture=x.captureId,sdk=x.sdk;
 const timer=x.idleTimer=setTimeout(()=>{
  if(publishing!==x||x.idleTimer!==timer||capture!==x.captureId||x.sdk!==sdk)return;
  x.idleTimer=null;
  if(!x.ready||x.paused||hasAudience(x))return;
  x.idleSaving=true;x.cpuSample=null;x.loadPending=null;x.cpuHot=false;
  applyCadence(x);Meter.reset(x);draw();
 },10000);
}
function audienceRows(x){return team.audience(x)}
function refreshAudience(x){
 if(!x||x!==publishing)return;
 if(current===x)updateStats();
 if(typeof renderAudience==='function')renderAudience(publishing);
}
function problem(x,err){
 if(!active(x))return;
 if(!x.stream&&(err?.name==='NotAllowedError'||err?.name==='AbortError'))return stopSession(x,'已取消，未共享任何画面。',true);
 x.failureStage=x.role==='share'&&!x.stream?'capture':'connection';
 if(err?.name==='NotReadableError'){
  const hint={
   'buffer':'C1 画面缓冲区初始化失败。请重启同屏或改用共享窗口。',
   'frame':'C2 画面转换失败。请检查 WebView2 运行时，或改用共享窗口。',
   'display-ended':'C3 显示器或桌面状态有变化，请重新选择共享画面。',
   'display-unsupported':'C4 当前系统无法启用备用整屏采集，请改用「共享窗口」。',
   'display-failed':'C5 两种整屏采集都未能启动，请先使用「共享窗口」。',
   'size':'采集尺寸不受支持，请调整显示分辨率或选择较小的窗口。',
   'busy':'上一次共享还在结束，请稍后重新选择。',
   'timeout':'C6 等待首帧超时，请重新选择画面或改用「共享窗口」。'
  }[x.captureProblem];
  return stopSession(x,hint||(x.entire?'显示器画面读取失败，请重新选屏或改用「共享窗口」。':'无法读取所选画面，请将游戏切成无边框窗口后重试。'));
 }
 if(x.role==='share'&&!x.stream)return stopSession(x,'无法启动共享，请检查 Windows 屏幕录制权限和 Edge WebView2 运行时。');
 const reason=x.role==='share'?'未能发送画面。请在「自检」中检查 H.264 编码。':'未能接收画面。请重试，或切换到 CPU 软件解码。';
 stopSession(x,team.issue||(team.online?reason:'未能连上北京服务器。请打开「网络详情」，点「检测线路」。'));
}
async function share(entire=false){
 if(publishing||updateReserved)return;
 status('');
 const x=publishing=session('share'),p=x.profile;x.entire=entire===true;
 Object.assign(x,Meter.options(),{capFps:p.fps,guardCap:p.fps,cpuHot:false,idleSaving:false,idleTimer:null});
 x.wantSound=ui.sound.checked;x.sources=new Set();draw();
 try{
  try{
   x.ac=new AudioContext({sampleRate:48000});x.ac.resume().catch(()=>{});
   x.out=x.ac.createMediaStreamDestination();
   x.outTrack=x.out.stream.getAudioTracks()[0];x.outTrack.enabled=false;
  }catch{}
  const stream=await NativeVideo.pick(x,p,x.entire);
  if(!active(x)){stopStream(stream);return}
  x.stream=stream;const track=stream.getVideoTracks()[0];track.contentHint='motion';
  track.onended=()=>stopSession(x,x.stoppedByUser?'已从托盘停止共享。':x.entire?'显示器已切换或画面中断，整屏共享已停止。请重新选择显示器。':'窗口已关闭或画面中断，共享已停止。',true);
  // Start the deadline after the source is confirmed. A user's time in
  // the source picker must not be counted against connection retries.
  const budget=68000;
  x.openUntil=Date.now()+budget;
  x.deadline=setTimeout(()=>{
   if(!active(x)||x.ready)return;
   x.failureStage='connection';
   stopSession(x,'开屏超时，已停止采集。请点「自检」复制报告。');
  },budget);
  if(x.outTrack)x.stream.addTrack(x.outTrack);
  setSound(x,x.wantSound,!x.entire&&pref('soundScope')!=='system');draw();
  await team.publish(x);if(!active(x))return;
  clearTimeout(x.deadline);x.openUntil=0;x.ready=true;x.start=Date.now();
  rememberChoice(x.entire?'d':'w');
  team.syncAttributes();x.timer=setInterval(()=>metrics(x).catch(()=>{}),1250);

  publicationActivity(x);
  draw();metrics(x).catch(()=>{});
  team.net();
 }catch(e){problem(x,e)}
}
ui.start.onclick=()=>confirmNetwork(()=>share(false));
ui.startMonitor.onclick=()=>confirmNetwork(()=>share(true));
ui.pause.onclick=()=>{
 const x=publishing;if(!x?.ready)return;
 x.paused=!x.paused;
 x.cpuHot=false;x.cpuSample=null;x.loadPending=null;Meter.reset(x);
 for(const t of x.stream.getVideoTracks())t.enabled=!x.paused;
 NativeVideo.pause(x,x.paused);publicationActivity(x);setSound(x,x.wantSound,x.appOnly);

 signal(x,'pause',x.paused);draw();
};

function labelViewer(x,m,number){
 x.displayName=m?.alias||'';x.g=m?.g||'';
 x.alias=x.displayName||(x.g?'队友 ':'等待昵称 · ')+number;
 if(x.name){
  team.renderName(x.name,x.displayName,x.g,x.alias);
  x.tile.setAttribute('aria-label',x.alias+' 的共享画面');
 }
}
function makeTile(x){
 const tile=x.tile=document.createElement('button');
 tile.type='button';tile.className='tile';
 const add=(tag,cls)=>{const el=document.createElement(tag);el.className=cls;tile.append(el);return el};
 const v=x.video=add('video','tileVideo');
 v.autoplay=true;v.playsInline=true;v.disablePictureInPicture=true;v.muted=true;
 v.srcObject=x.stream;
 x.canvas=add('canvas','tileCanvas');x.canvas.hidden=true;
 x.name=add('span','tileName');team.renderName(x.name,x.displayName,x.g,x.alias);
 x.state=add('span','tileState');x.badge=add('span','tileAudio');
 bindTile(x);
 ui.gallery.append(tile);
}
function bindTile(x){
 x.tile.onclick=()=>{
  if(!active(x))return;
  focused=x;draw();playRemote(x);
 };
}
function full(){
 if(mode!=='watch'||!watchers.size)return;
 (document.fullscreenElement?document.exitFullscreen():ui.stage.requestFullscreen()).catch(()=>status('未能切换全屏，请重试。',true));
}
ui.full.onclick=full;
function rosterChanged(){
 for(const [i,m] of team.list().entries()){
  const x=watchers.get(m.k);
  if(x)labelViewer(x,m,i+1);
 }
 updateStats();
}
async function watch(code,alias=''){
 if(updateReserved||!code||code===publishing?.code)return;
 if(watchers.has(code)){playRemote(focused);return}
 if(!team.list().some(m=>m.k===code))return;
 // Release the previous subscription first. The publishing track stays live.
 if(focused)stopSession(focused,'',true,true);
 const x=session('watch');x.code=code;x.level=preferences(code);
 const roster=team.list(),idx=roster.findIndex(m=>m.k===code);
 labelViewer(x,roster[idx]||{alias},idx>=0?idx+1:watchers.size+1);
 x.stream=new MediaStream();
 watchers.set(code,x);makeTile(x);
 focused=x;
 status('');draw();
 return connectWatch(x);
}
async function connectWatch(x){
 const v=x.video;
 x.deadline=setTimeout(()=>{
  if(active(x)&&!x.ready)stopSession(x,'未收到 '+x.alias+' 的画面。请检查网络或重新选择队友。');
 },26000);
 v.onloadeddata=v.onplaying=v.onresize=()=>{
  if(!active(x)||x.ready||!v.videoWidth)return;
  clearTimeout(x.deadline);x.start=Date.now();x.ready=true;
  draw();metrics(x).catch(()=>{});
 };
 x.timer=setInterval(()=>metrics(x).catch(()=>{}),1250);
 try{await team.subscribe(x)}catch(e){problem(x,e)}
}
ui.join.onsubmit=e=>e.preventDefault();
async function metrics(x){
 if(!active(x)||!x.ready||x.busy)return;
 const host=x.role==='share';
 if(host){publicationActivity(x);refreshAudience(x)}
 if(x.lost)return;
 x.busy=true;
 try{
  if(host&&x.gameGuard&&!x.profile.locked&&x.captureId&&!x.paused&&!x.idleSaving){
   x.loadPending=x.loadSeq=(x.loadSeq||0)+1;x.loadAt=performance.now();
   post('load|'+x.captureId+'|'+x.loadSeq);
  }
  const track=x.sfuVideo?.track;
  if(!track)return;
  const stats=await track.getRTCStatsReport();
  if(!stats||!active(x)||x.sfuVideo?.track!==track)return;
  const all=Array.from(stats.values());
  const video=all.find(t=>t.type===(host?'outbound-rtp':'inbound-rtp')&&t.kind==='video'&&t.active!==false);
  const tr=all.find(t=>t.type==='transport'&&t.selectedCandidatePairId);
  const pair=all.find(t=>t.id===tr?.selectedCandidatePairId)||all.find(t=>t.type==='candidate-pair'&&t.state==='succeeded'&&t.nominated);
  x.ping=Number.isFinite(pair?.currentRoundTripTime)?Math.round(1000*pair.currentRoundTripTime):null;
  const peers=[{id:'beijing',stats:all}];
  let policy;
  if(host){
   x.cpuHot=!!(x.gameGuard&&!x.paused&&x.cpuSample?.hot&&performance.now()-x.cpuSample.at<2800);
   x.cpuSample=null;
   if(!x.idleSaving)try{policy=await Adaptive.tick(x,peers)}catch{policy={reason:'本次调整未生效'}}
   if(!active(x))return;
   if(!x.paused&&!x.idleSaving&&policy?.capFps>0)x.guardCap=policy.capFps;
   applyCadence(x);
   if(!x.paused)team.cadence(x,{fps:x.profile.fps,cap:x.guardCap,capture:x.captureFPS??null,sent:video?.framesPerSecond??null,
    reason:video?.qualityLimitationReason==='bandwidth'?1:video?.qualityLimitationReason==='cpu'?2:0});
  }else{
   const old=x.lastDecode,ms=video?.timestamp-old?.timestamp,frames=video?.framesDecoded-old?.framesDecoded;
   const fps=video&&old?.id===video.id&&ms>300&&ms<6000&&frames>=0?Math.round(1000*frames/ms):null;
   x.observedFPS=Number.isFinite(video?.framesPerSecond)?video.framesPerSecond:fps;x.lastDecode=video;
  }
  x.mediaPath='北京服务器';x.route=x.ping!==null?'服务器往返 '+x.ping+' ms':'服务器已连接';
  Meter.sample(x,peers,policy);
  const codec=video?.codecId?all.find(t=>t.id===video.codecId)?.mimeType?.split('/')[1]||'':'';
  if(host&&x.sfuVideo?.track===track&&!team.verifyCodec(x,codec,video?.framesSent))return;
  const info=x.stream.getVideoTracks()[0]?.getSettings()||{};
  const h=host?(video?.frameHeight||x.captureHeight||preview.videoHeight||info.height):x.video.videoHeight||info.height;
  const fps=host?Math.round(x.paused?0:video?.framesPerSecond??x.captureFPS??info.frameRate??0):Math.round(x.observedFPS||0);
  const impl=!host&&video?.powerEfficientDecoder?' 硬解':'';
  x.resolution=h?(host?'发送 ':'')+h+'p'+(fps||!host&&x.observedFPS===0?' · '+fps+' 帧':!host?' · 待统计':'')+(codec?' · '+codec.replace(/^H(264|265)$/i,'H.$1'):'')+impl:'';
  x.traffic=host?'单路上行':'';
  if(current===x)updateStats();
 }finally{x.busy=false}
}
Meter.init();pathing.init();team.init();ui.sound.onchange();draw();Diagnostics.init();
