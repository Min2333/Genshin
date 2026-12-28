'use strict';
// The local WebRTC worker binds media to the selected physical adapter.
// Its loopback TURN allocation has one upstream destination, our Beijing SFU.
const pref=k=>localStorage.getItem('tp_'+k);
const pathing=(()=>{
 let latest={net:true,checking:true,risk:'正在检查物理网卡',epoch:-1},at=0,confirmed=-1;
 let route='nat';
 let seq=0,cache=null,preparing=null,testing=false,action=null;
 const tickets=new Map();
 let routeApproval=null,binding=null;
 const testingNow=()=>testing||!!binding;
 const strictUnavailable=()=>!!latest.strict&&(!latest.card||!latest.bound);
 const now=()=>Date.now(),stale=()=>!at||now()-at>5000;
 const reason=d=>d.risk||(d.missing?'指定网卡已断开':d.vpn?'检测到 VPN 路由':d.driver?'检测到加速器或 VPN 程序':!d.card&&!d.checking?'未找到可确认的物理网卡':'');
 const risk=()=>stale()?'网络检查暂不可用':reason(latest);
 const uncertain=()=>!!(latest.checking||latest.missing||strictUnavailable()||stale());
 const ok=()=>!uncertain()&&(!risk()||confirmed===latest.epoch);
 const card=()=>latest.card||'当前网络';
 const pin=()=>!!latest.bound;
 const canDiscover=()=>!!native&&!uncertain()&&((!!latest.card&&!latest.checkFailed&&(!risk()||pin()))||ok());
 function short(){
  if(latest.checking||stale())return '正在检查网络';
  if(latest.missing)return '指定网卡已离线，点此重选';
  if(strictUnavailable())return '严格检查 · 无可用物理网卡，连接暂停';
  if(!latest.card)return '未确认物理网卡 · 使用前请确认';
  return card()+' · 北京服务器'+(latest.strict?' · 严格路由':risk()?' · 注意线路':'');
 }
 function brief(){
  if(latest.checking||stale())return '正在检查网卡，请稍候。';
  if(latest.missing)return '指定网卡已离线，请重选网卡。';
  if(strictUnavailable())return '严格检查已开启。未能固定物理网卡，所有连接已暂停。';
  if(!pin())return '未能固定物理网卡。继续时可能会消耗 VPN 或加速器流量。';
  return '使用「'+card()+'」连接北京服务器。'+(latest.strict?'实际出口检查不通过时拒绝连接。':'网卡断开时停止本次连接。');
 }
 const edited=()=>ui.adapter.value!==(latest.adapter||'')||ui.strictRoute.checked!==!!latest.strict;
 const locked=()=>busy()||testingNow()||!!routeApproval||latest.checking||stale();
 const validChoice=()=>!!ui.adapter.selectedOptions.length&&!ui.adapter.selectedOptions[0].disabled;
 const total=v=>Number.isSafeInteger(v)&&v>=0?v:0;
 function showRoute(el,value,hasAddress){
  const text=latest.checking?'检查中':value||(!latest.card||hasAddress?'未确认':'无地址');
  el.textContent=text;
  el.dataset.state=text==='一致'?'ok':text==='无地址'||text==='检查中'?'idle':'warn';
 }
 function details(){
  const n=latest;
  const families=[n.v4&&'IPv4',n.v6&&'IPv6'].filter(Boolean).join(' / ');
  ui.cardNow.textContent=n.card?n.card+(families?' · '+families:''):n.missing?'已断开':n.checking?'检查中':'未确认';
  ui.proxyNow.textContent=n.checking?'检查中':n.systemProxy?'已开启 · 同屏不使用':n.envProxy?'检测到应用代理 · 同屏不使用':n.proxy?'已跳过 · 不影响其他应用':'未检测到代理设置';
  ui.mediaNow.textContent=n.checking?'检查中':n.missing||strictUnavailable()?'已暂停':n.bound?'固定物理网卡':'系统线路';
  ui.serviceNow.textContent=team.online?(n.mediaActive>0?'北京 · 加密 8443':n.tcpFlows>0?'北京 · TCP 备用':'北京 · 已连接'):'北京 · 未连接';
  showRoute(ui.route4,n.route4,n.v4);showRoute(ui.route6,n.route6,n.v6);
  ui.routeBlocks.textContent=n.checking?'—':total(n.routeBlocks)+' 次';
  ui.routeBlocks.dataset.state=total(n.routeBlocks)?'warn':'idle';
  ui.excluded.textContent=n.checking?'':'已排除 '+total(n.excluded)+' 张非物理网卡';
  ui.securityNow.textContent=brief();
  ui.helpNow.textContent=[team.issue,risk()?risk()+'。即使跳过代理，驱动仍可能接管流量。':''].filter(Boolean).join(' ');
  const disabled=locked(),dirty=edited();
  ui.adapter.disabled=ui.strictRoute.disabled=disabled;
  ui.pathApply.disabled=disabled||!validChoice()||(!n.cards?.length&&!n.adapter&&!dirty);
  ui.probe.disabled=disabled||uncertain()||dirty;
  ui.bindTest.disabled=ui.probe.disabled||!n.card||!pin()||!native;
  ui.adapterHint.textContent=n.settingsWarning|| (busy()?'请先停止共享和观看，再更改选项或测试。':
   !validChoice()?'指定网卡已离线。请选择其他网卡，或等待恢复。':
   dirty?'点「应用选择」保存更改后，再进行测试。':
   ui.adapter.value?'网卡断开时停止连接，不切换到其他网卡。':'自动选择有线网卡或 Wi-Fi。');
 }
 function paint(){
  ui.netLabel.textContent=short();ui.net.className=(stale()||latest.checking)?'waiting':latest.missing||!latest.card?'pause':risk()?'headsUp':'';
  if(ui.pathDialog.open)details();
  ui.prefs.disabled=busy()||testingNow();

 }
 function fillCards(){
  const a=ui.adapter;a.replaceChildren(new Option('自动选择物理网卡',''));
  for(const c of latest.cards||[])a.append(new Option(c.name+' · '+[c.v4&&'IPv4',c.v6&&'IPv6'].filter(Boolean).join(' / '),c.id));
  if(latest.adapter&&![...a.options].some(o=>o.value===latest.adapter)){
   const offline=new Option('上次选择的网卡已断开',latest.adapter);offline.disabled=true;a.append(offline);
  }
  a.value=latest.adapter||'';
  ui.strictRoute.checked=!!latest.strict;
 }
 function endBinding(text){
  if(!binding)return;
  clearTimeout(binding.timer);binding=null;
  ui.bindTest.textContent='测试绑定';ui.probeText.textContent=text;
 }
 function stopSessions(note){
  confirmed=-1;action=null;route='nat';cache=null;preparing=null;post('card-end');
  endBinding('网卡状态已变化，请重新测试。');
  if(routeApproval){clearTimeout(routeApproval.timer);routeApproval=null}
  if(ui.warn.open)ui.warn.close();
  if(busy())endAll(note);
  team.close(true);
  for(const fn of tickets.values())fn(0);tickets.clear();
 }
 function update(d){
  const old=latest,changed=d.epoch!==old.epoch||reason(d)!==reason(old)||d.bound!==old.bound||d.card!==old.card||!!old.checking!==!!d.checking||!!old.checkFailed!==!!d.checkFailed||!!d.strict!==!!old.strict;
  at=now();latest=d;
  if(changed&&!old.checking){
   stopSessions('线路发生变化，已停止本次连接。请检查网络后重新开始。');
   ui.probeText.textContent=ui.pathDialog.open?'线路已更新。':'';
  }
  if(ui.pathDialog.open&&!d.checking&&(changed||old.adapter!==d.adapter||JSON.stringify(d.cards)!==JSON.stringify(old.cards)))fillCards();
  if(d.settingsWarning&&old.settingsWarning!==d.settingsWarning)status(d.settingsWarning);
  team.net();
  paint();
 }
 function guard(fn){
  if(updateReserved||testingNow()||routeApproval||ui.warn.open)return;
  if(uncertain()){ui.net.click();return}
  if(ok())return fn();
  action=fn;
  ui.why.textContent=risk()+'。';
  ui.warnRoute.textContent=brief();ui.warnForward.textContent='驱动仍可能接管开屏和观看流量。';
  ui.warn.showModal();
 }
 function localPaths(epoch){
  return new Promise(resolve=>{
   const token=++seq;
   const alarm=setTimeout(()=>{tickets.delete(token);resolve([])},9000);
   tickets.set(token,value=>{
    clearTimeout(alarm);tickets.delete(token);
    let paths=Array.isArray(value)?value.filter(e=>Number.isInteger(e.Port)&&e.Port>1023&&e.Port<=65535&&(e.Kind==='localTLS'||e.Username&&e.Credential&&['nat','secure','secureTCP'].includes(e.Kind))):[];
    resolve(paths.map(e=>e.Kind==='localTLS'?{kind:e.Kind,port:e.Port}:({kind:e.Kind,server:{urls:'turn:127.0.0.1:'+e.Port+'?transport='+(e.Kind==='secureTCP'?'tcp':'udp'),username:e.Username,credential:e.Credential}})));
   });
   post('card-rtc|'+epoch+'|'+token);
  })
 }
 async function prepare(){
  if(!canDiscover())throw Error('Network not ready');
  if(!pin())return;
  const epoch=latest.epoch;
  if(cache?.epoch===epoch&&latest.directAvailable)return;
  if(!preparing){
   const pending=localPaths(epoch).then(servers=>{
    if(!servers.length||epoch!==latest.epoch||!pin())throw Error('Card unavailable');
    cache={epoch,servers};
   }).finally(()=>{if(preparing===pending)preparing=null});
   preparing=pending;
  }
  await preparing;
 }
 function nextRoute(){
  if(!pin()||cache?.epoch!==latest.epoch)return false;
  const modes=['nat','localTLS','secureTCP','secure'].filter(kind=>cache.servers.some(p=>p.kind===kind));
  if(modes.length<2)return false;
  route=modes[(modes.indexOf(route)+1)%modes.length];return true;
 }
 function config(opts){
  if(!canDiscover())throw Error('Route changed');
  if(pin()&&cache?.epoch!==latest.epoch)throw Error('No physical card');
  if(!pin())return {...opts,iceServers:[],iceTransportPolicy:'all'};
  const selected=cache.servers.find(p=>p.kind===route)||cache.servers[0];
  if(!selected)throw Error('No media transport');
  route=selected.kind;
  if(route==='localTLS')return {...opts,iceServers:[],iceTransportPolicy:'all',iceCandidatePoolSize:0};
  return {...opts,iceServers:[selected.server],iceTransportPolicy:'relay'};
 }
 async function test(){
  if(testing||busy())return;
  testing=true;paint();
  ui.probeText.textContent='正在检查北京服务器的房间连接…';
  try{
   await team.ready();
   ui.probeText.textContent='已连入北京服务器。实际带宽和画质请在共享中查看。';
  }catch{ui.probeText.textContent=team.issue||'未能连入北京服务器，请检查网卡和网络。'}
  finally{testing=false;post('net-refresh');paint();team.net()}
 }
 function init(){
  if(native)native.addEventListener('message',e=>{
   const d=e.data;if(!d||typeof d!=='object')return;
   if(d.net)update(d);
   if(typeof d.bindTest==='string'&&binding&&d.epoch===binding.epoch&&d.epoch===latest.epoch){
    endBinding(d.bindTest||'未收到测试结果，请重试。');paint();
   }
   if(typeof d.routeAccepted==='boolean'&&routeApproval&&d.epoch===routeApproval.epoch){
    const a=routeApproval;routeApproval=null;clearTimeout(a.timer);
    if(d.routeAccepted&&!latest.strict&&!uncertain()&&!testingNow()&&d.epoch===latest.epoch&&!latest.card){
     confirmed=d.epoch;team.net();a.use();
    }else status('网络已变化，请重新确认路线。');
   }
   if(d.directPorts!==undefined&&d.epoch===latest.epoch)tickets.get(d.token)?.(d.directPorts);

  });
  ui.net.onclick=()=>{
   if(!ui.pathDialog.open){fillCards();ui.pathDialog.showModal();ui.pathBody.scrollTop=0}
   post('net-refresh');details();
  };
  ui.adapter.onchange=()=>{ui.probeText.textContent='';details()};
  ui.strictRoute.onchange=ui.adapter.onchange;
  ui.pathClose.onclick=()=>ui.pathDialog.close();
  ui.pathApply.onclick=()=>{
   if(locked()||!validChoice()||ui.pathApply.disabled)return;
   if(edited()||latest.settingsWarning){
    const value=ui.adapter.value,strict=ui.strictRoute.checked;
    stopSessions('网卡选择或路由设置已更改。');
    // Never reuse the previous route while awaiting the native policy update.
    at=0;paint();
    post('adapter|'+value+'|4|'+Number(strict)+'|0');
   }
   ui.pathDialog.close();
  };
  ui.bindTest.onclick=()=>{
   if(locked()||uncertain()||edited()||!latest.card||!pin()||!native)return;
   const task=binding={epoch:latest.epoch};
   task.timer=setTimeout(()=>{
    if(binding===task){endBinding('本地绑定测试超时，请重新测试。');paint()}
   },8000);
   ui.bindTest.textContent='测试中…';ui.probeText.textContent='正在本机测试所选网卡的绑定…';
   paint();post('bind-test|'+task.epoch);
  };
  ui.probe.onclick=()=>guard(test);
  ui.acceptRisk.onclick=()=>{
   ui.warn.close();const use=action;action=null;
   if(!use||uncertain()||testingNow())return;
   if(!latest.strict&&!latest.card&&latest.currentRouteApproval){
    const pending=routeApproval={epoch:latest.epoch,use};
    pending.timer=setTimeout(()=>{
     if(routeApproval===pending){routeApproval=null;status('网络确认超时。请打开网络详情重新检查。')}
    },3000);
    post('current-route|'+latest.epoch);return;
   }
   confirmed=latest.epoch;team.net();use();
  };
  ui.cancelRisk.onclick=()=>{action=null;ui.warn.close()};
  ui.warn.oncancel=()=>action=null;
  setInterval(()=>{
   if(at&&stale()){
    at=0;stopSessions('网络检查中断，连接已停止。');paint();
   }
  },1000);
  post('ready');
 }
 return {init,paint,guard,prepare,config,nextRoute,get route(){return route},get routeCount(){return pin()?(cache?.servers.length||3):1},get localPort(){return route==='localTLS'&&pin()&&cache?.epoch===latest.epoch?cache.servers.find(e=>e.kind==='localTLS')?.port||0:0},risk,ok,pin,canDiscover,get state(){return latest},get testing(){return testingNow()}};
})();
