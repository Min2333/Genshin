'use strict';
// No names, window titles, network addresses, SDK payloads or raw errors enter a report.
const Diagnostics=(()=>{
 const stats=new WeakMap(),recent=new WeakMap(),results=[];
 let running=false,previous=null,clock;
 const notes={
  wait:['正在分析','需要几次连续采样，短暂波动不会触发判断。'],
  relay:['服务器往返偏高','当前显示本机到北京服务器的往返。高延迟本身不能证明丢帧原因。'],
  delay:['往返偏高','线路往返持续超过 180 毫秒，不能只凭延迟确定卡顿原因。'],
  low:['接收帧率低','可能是画面静止、采集或传输受限，参考下方开屏端与实收数据。'],
  source:['源画面更新少','开屏端采集帧率也偏低。确认被分享的窗口是否静止、遮挡或最小化。'],
  guard:['游戏优先生效','开屏端主动调整了采集上限。实际收到的帧数还取决于网络和编码。'],
  encode:['开屏端编码受限','开屏端报告了 CPU 限制，请检查开屏电脑负载。'],
  bandwidth:['发送带宽受限','开屏端编码器报告带宽受限。可能涉及上行、下行或服务器，不足以判定责任端。'],
  hold:['共享已暂停','继续共享后重新分析。'],
  recover:['正在重连','恢复收发后重新采样。'],
  empty:['等待画面','当前没有活跃的视频传输。'],
  hidden:['后台播放','窗口回到前台后重新判断，避免把后台节能误判为卡顿。'],
  upload:['上传受限','编码器持续报告可用带宽不足。检查其他上传任务，或减低共享画质。'],
  cpu:['编码负载高','编码器多次报告处理能力受限。可启用游戏优先或改用 30 帧。'],
  loss:['线路丢包','近期多次出现视频丢包。先检查同一网络的下载和上传，单端无法判定是哪一方的问题。'],
  decoder:['解码压力高','单帧解码时间接近帧间隔。关闭占用显卡的应用，检查解码方式。'],
  freeze:['画面解码停滞','仍在接收视频数据，但连续没有解码出新画面。可退出观看再重试。'],
  drop:['持续丢帧','近期多次丢弃视频帧。检查游戏负载和网络波动，暂时无法确定单一原因。'],
  normal:['近期平稳','最近的有效采样没有持续丢包、编码受限或解码积压迹象。'],
  idle:['尚未开屏或观看','可以先测试这台电脑。开屏或观看后，展开「性能」即可查看卡顿分析。']
 };
 function inactive(x){
  if(x.paused)return 'hold';
  if(x.lost)return 'recover';
  if(x.queued||x.idleSaving||!x.ready||!x.peers?.size)return 'empty';
  if(x.role==='watch'&&(panelAway||document.hidden))return 'hidden';
  return '';
 }
 function sample(x,m){
  const time=performance.now(),before=stats.get(x),stop=inactive(x);
  const key=[!!x.forwarded,x.peers?.size].join('/');
  const history=(!stop&&before?.sdk===x.sdk&&before.key===key&&time-before.time<8000)?before.rows.slice(-4):[];
  const watch=x.role==='watch',fps=watch?x.observedFPS:x.captureFPS;
  const tx=watch&&x.fromHost&&time-x.fromHost.time<4200?x.fromHost:null;
  const route=['北京服务器'].includes(x.mediaPath)?x.mediaPath:'未确认';
  Object.assign(m,{time,route,ping:x.ping,fps,tx});
  if(!stop&&Number.isFinite(fps)){
   const log=(recent.get(x)||[]).filter(v=>time-v.time<60000).slice(-59);
   log.push(m);recent.set(x,log);
  }
  if(stop||!Number.isFinite(m.rate))history.length=0;
  else history.push(m);
  let code=stop||'wait';
  if(history.length>=4){
   const trends=check=>history.filter(check).length>=3&&check(m);
   code=trends(s=>s.loss>=3)?'loss':trends(s=>s.hot)?'cpu':trends(s=>s.limited)?'upload':
     trends(s=>s.stalled)?'freeze':trends(s=>s.slow)?'decoder':trends(s=>s.late)?'drop':
     trends(s=>s.tx?.reason===2)?'encode':trends(s=>s.tx?.reason===1)?'bandwidth':
     trends(s=>s.tx?.cap>0&&s.tx.cap<s.tx.fps)?'guard':
     watch&&trends(s=>Number.isFinite(s.fps)&&s.fps<12)?(trends(s=>Number.isFinite(s.tx?.capture)&&s.tx.capture<12)?'source':'low'):
     trends(s=>s.ping>180)?(route==='北京服务器'?'relay':'delay'):
     history.some(s=>s.rate>0)&&history.some(s=>Number.isFinite(s.loss))?'normal':'wait';
  }
  stats.set(x,{time,key,sdk:x.sdk,rows:history,code});
 }
 function code(x){
  const s=stats.get(x);
  return inactive(x)||(s?.sdk===x.sdk&&s&&performance.now()-s.time<8000?s.code:'wait');
 }
 function syncLabel(x){
  if(x.role!=='watch'||!hasSound(x)||x.remoteAudio===false||x.paused||x.lost)return '';
  try{return AVSync.status(x).label||'等待音画采样'}catch{return '等待音画采样'}
 }
 const n=v=>Number.isFinite(v)?String(Math.round(v)):'—';
 function snapshot(x){
  const host=x.role==='share',c=code(x),[title,note]=notes[c],sync=syncLabel(x);
  const metrics=stats.get(x)?.rows.at(-1),text=[];
  if(host){
   text.push('开屏目标 '+n(x.profile?.h)+'p / '+n(x.profile?.fps)+' 帧 · 每路 '+n(x.profile?.rate/1000)+' kbps');
   text.push('声源 '+(x.audioFailed?'采集失败':!x.wantSound?'关闭':x.appOnly?'应用':x.duplex?'电脑声（排除 Oopz 和同屏）':'电脑声（仅排除 Oopz）'));
  }else text.push('观看'+' · '+n(x.video?.videoHeight)+'p / '+n(x.observedFPS)+' 帧');
  if(metrics&&!inactive(x))text.push((host?'上传 ':'接收 ')+n(metrics.rate*1000)+' kbps · 丢包 '+(Number.isFinite(metrics.loss)?metrics.loss.toFixed(1)+'%':'未报告'));
  const log=(recent.get(x)||[]).filter(v=>performance.now()-v.time<60000);
  const last=log.at(-1);
  if(last){
   const low=log.reduce((a,b)=>b.fps<=a.fps?b:a);
   const pair=s=>s.tx?' · 同期采集 '+n(s.tx.capture)+' / 发送 '+n(s.tx.sent)+' / 上限 '+n(s.tx.cap)+' 帧':'';
   text.push(last.route+' · '+(x.forwarded?'原线路':'')+'往返 '+n(last.ping)+' ms'+pair(last));
   text.push('最近 60 秒最低采样 '+n(low.fps)+' 帧 · '+low.route+' · 往返 '+n(low.ping)+' ms · 丢包 '+(Number.isFinite(low.loss)?low.loss.toFixed(1)+'%':'—')+pair(low));
   if(!host&&!last.tx)text.push('暂无开屏端统计，双方升级后可对照帧率。');
  }
  if(host)text.push(x.profile?.locked?'1080p60 优先保帧 · 当前目标 '+n(x.outputHeight||1080)+'p':'当前采集上限 '+n(x.guardCap)+' 帧');
  if(sync)text.push(sync);
  return {title,note,text};
 }
 const faults=new Map([
  ['buffer','C1 画面缓冲区初始化失败。'],
  ['frame','C2 画面转换失败。'],
  ['display-ended','C3 显示器配置或桌面状态发生变化，请重新选屏。'],
  ['display-unsupported','C4 备用整屏采集不可用，请试试共享窗口。'],
  ['display-failed','C5 两种整屏采集均未成功，请试试共享窗口。'],
  ['size','不支持当前画面尺寸，请尝试较小的窗口。'],
  ['busy','上次采集尚未释放，请稍后重试。'],
  ['timeout','C6 等待首帧超时，请重新选择共享源。'],
  ['unsupported','本机不支持当前采集方式。']
 ]);
 function remember(x){
  if(x.failureStage||x.captureProblem){
   const setup=x.captureProblem||x.failureStage==='capture';
   previous={title:setup?'画面采集失败':'连接未能建立',
    note:setup?(faults.get(x.captureProblem)||'请检查屏幕录制权限，或切换到其他窗口重试。'):'可在网络详情中测试网卡绑定和连接线路。',
    text:[x.role==='watch'?'观看端':x.entire?'整屏共享':'窗口共享']};
  }else if(x.ready&&stats.has(x))previous=snapshot(x);
 }
 function live(){
  const x=current||publishing||focused;
  if(x)return snapshot(x);
  if(previous)return {...previous,title:'上次 · '+previous.title};
  return {title:notes.idle[0],note:notes.idle[1],text:[]};
 }
 function report(s){
  const net=pathing.state;
  const count=k=>Number.isSafeInteger(net[k])&&net[k]>=0?String(net[k]):'—';
  const lines=['同屏 v'+TP_VERSION+' · 本机诊断',s.title,s.note,...s.text,
   '网络 '+(net.checking?'检查中':net.bound?'已绑定':'未确认绑定')+' · '+(net.strict?'严格路由':'常规路由')+' · '+'北京服务器',
   'WebView2 内核 '+(globalThis.navigator?.userAgent?.match(/(?:Edg|Chrome)\/(\d{1,4})\./)?.[1]||'未知'),
   '连接 '+(team.online?(net.mediaActive>0?'已连入 · 加密 8443':net.tcpFlows>0?'已连入 · TCP 备用':'已连入'):team.progress),
   ...(!team.online&&team.issue?['上次提示 '+team.issue]:[]),
   '登录成功 '+count('config')+' · 信令请求 '+count('signal')+' · 媒体分配 '+count('directFlows')+' · 路由拦截 '+count('routeBlocks'),
   '8443 请求 '+count('mediaAttempts')+' · 通道打开 '+count('mediaAccepted')+' · 打开失败 '+count('mediaFailed')+' · 使用中 '+count('mediaActive'),
   '8443 累计字节 发 '+count('mediaTx')+' / 收 '+count('mediaRx'),
   'ICE 累计 发 '+count('iceSent')+' / 收 '+count('iceReceived')+' · 超时 '+count('iceTimeouts')+' · 重试 '+count('iceRetried'),
   'DTLS 累计 发 '+count('dtlsSent')+' / 收 '+count('dtlsReceived')+' · RTC 丢弃 '+count('rtcDropped'),
   'DTLS 最大包 发/收 '+count('dtlsMaxSent')+'/'+count('dtlsMaxReceived')+' B · 明文头告警 '+count('dtlsAlertSent')+'/'+count('dtlsAlertReceived'),
   ...team.attempts(),
   '视频上限 '+(Adaptive.limit()||'自动')+(Adaptive.limit()?' kbps':''),
   running?'自检进行中':results.length?'上次本机自检':'尚未自检'];
  for(const r of results)lines.push(r.name+' · '+({ok:'通过',warn:'注意',skip:'未测'}[r.state]||'未测')+' · '+r.detail);
  return lines.join('\n');
 }
 function paint(){
  const s=live();
  ui.pulseTitle.textContent=s.title;ui.pulseNote.textContent=s.note;ui.pulseSync.textContent=s.text.join(' · ');
  if(document.activeElement!==ui.reportText)ui.reportText.value=report(s);
  ui.testStart.disabled=running||busy()||pathing.testing;
  ui.testStart.textContent=running?'检测中…':busy()?'空闲时可自检':results.length?'重新自检':'一键自检';
  ui.copyReport.disabled=running;
 }
 function add(item){
  results.push(item);
  const el=document.createElement('div'),a=document.createElement('b'),b=document.createElement('small'),flag=document.createElement('span');
  el.dataset.state=item.state;
  a.textContent=item.name;b.textContent=item.detail;
  flag.textContent={ok:'通过',warn:'注意',skip:'未测'}[item.state];
  el.append(a,flag,b);ui.testRows.append(el);
  ui.testState.textContent='已检查 '+results.length+' 项';paint();
 }
 function request(message,read){
  if(!native)return Promise.resolve(null);
  return new Promise(resolve=>{
   function finish(d){clearTimeout(timer);native.removeEventListener('message',event);resolve(d)}
   function event(e){if(e.data&&typeof e.data==='object'&&read(e.data))finish(e.data)}
   const timer=setTimeout(()=>finish(null),4700);
   native.addEventListener('message',event);post(message);
  });
 }
 async function run(){
  if(running||busy()||pathing.testing)return;
  running=true;results.length=0;ui.testRows.replaceChildren();ui.testState.textContent='开始检测…';
  ui.copyState.textContent='使用本机测试数据，不会发送报告。';paint();
  try{
   const net=pathing.state,epoch=net.epoch;
   const [binding,voice]=await Promise.all([
    net.bound&&!net.checking?request('bind-test|'+epoch,d=>typeof d.bindTest==='string'&&d.epoch===epoch):null,
    request('health-voice',d=>typeof d.audioProbe==='boolean')]);
   const text=pathing.state.epoch===epoch?binding?.bindTest||'':'';
   const rows=['IPv4','IPv6'].filter(f=>text.includes(f+' 绑定成功'));
   const pass=rows.length&&!text.includes('失败');
   add({name:'网卡绑定',state:pass?'ok':'warn',detail:rows.length?rows.join(' / ')+' 可用'+(pass?'':'，另一协议未通过'):'未确认绑定，请在网络详情中复查'});
   add({name:'应用采音',state:voice?.audioProbe?'ok':voice?'warn':'skip',detail:voice?.audioProbe?'Windows 进程采音接口初始化成功':'未确认可用，开屏时请核对声音状态'});
   await TpHealth.run(add);
  }catch{add({name:'检测中断',state:'warn',detail:'保留已完成项目，请稍后重试'})}
  finally{
   running=false;
   const count=results.filter(r=>r.state==='ok').length;
   ui.testState.textContent=count+' / '+results.length+' 通过';
   paint();
  }
 }
 async function copy(){
  const data=report(live());ui.reportText.value=data;
  let success=false;
  try{await navigator.clipboard.writeText(data);success=true}catch{
   const was=ui.reportView.open;
   ui.reportView.open=true;ui.reportText.focus();ui.reportText.select();
   try{success=document.execCommand('copy')}catch{}
   if(success){ui.copyReport.focus();ui.reportView.open=was}
  }
  ui.copyState.textContent=success?'已复制脱敏报告，可以粘贴给队友。':'已选中报告，请按 Ctrl+C 复制。';
 }
 function open(){
  if(ui.healthPanel.open)return;
  ui.copyState.textContent='不含昵称、IP、设备名和窗口标题。';
  ui.healthPanel.showModal();paint();clock=setInterval(paint,1400);
 }
 function init(){
  ui.healthLive.onclick=ui.healthOpen.onclick=open;
  ui.healthClose.onclick=()=>ui.healthPanel.close();
  ui.healthPanel.onclose=()=>clearInterval(clock);
  ui.testStart.onclick=run;ui.copyReport.onclick=copy;
 }
 return {init,sample,remember,short:x=>notes[code(x)][0]+' · 诊断',reset:x=>stats.delete(x),get running(){return running}};
})();
