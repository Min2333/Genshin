'use strict';
const $=id=>document.getElementById(id),bus=window.chrome.webview;
let last;
function entry(s){
 const known=!!s.root,header=known&&s.header===true,page=known&&!!s.page;
 $('entry').dataset.state=!known?'pending':header?'supported':'fallback';
 $('diagram').toggleAttribute('hidden',!header);
 $('header').textContent=!known?'请选择 Oopz 主程序':header?
  (s.same?'「同屏」位于 Oopz 顶部搜索框右侧':'在 Oopz 顶部搜索框右侧添加「同屏」'):'此版本的 Oopz 暂不支持顶栏入口';
 $('html').textContent=!known?'选中 oopz.exe 或 oopz-runner.exe 后检查可用入口。':page?
  '可从观看页、桌面「同屏面板」或托盘打开。':
  '保留原观看页。请从桌面「同屏面板」或托盘打开。';
}
function show(s){
 const changed=!last||last.root!==s.root||last.installed!==s.installed;
 last=s;
 $('path').title=$('path').textContent=s.root||'点击「选择位置」查找 Oopz';
 $('found').textContent=!s.root?'未找到 Oopz':s.installed?'已安装同屏':'已找到 Oopz';
 $('title').textContent=!s.installed?'一起看队友的屏幕':s.same||s.block?'管理同屏':'更新同屏';
 $('subtitle').textContent=s.block?'安装已暂停，请查看下方提示。':!s.installed?'北京服务器统一转发，可同时开屏和观看。请和队友一起更新。':s.same?'已安装当前版本。可调整启动方式、修复入口或卸载同屏。':s.running?'同屏空闲时自动重启。正在共享或观看时会先提醒。':'新版可自动切换至北京服 8443 加密线路。请和队友一起更新。';
 if(s.existing)$('found').textContent='已安装同屏 v'+s.existing;
 $('apply').disabled=!s.root||!!s.block;
 $('apply').textContent=!s.root?'请先选择 Oopz 位置':s.block?'暂时无法安装':!s.installed?'一键安装并打开':!s.same?'更新至 v'+TP_VERSION+' 并打开':'保存并修复入口';
 $('open').hidden=!s.installed||!s.same;
 $('remove').hidden=!s.installed&&!s.ready;
 if(changed){$('login').checked=!!s.login;$('direct').checked=!!s.direct}
 $('notice').hidden=!(s.note||s.block);
 $('notice').textContent=s.block||s.note||'';$('notice').className=s.ok&&!s.block?'good':'';
 $('remove').disabled=!!s.block;$('open').disabled=!!s.block;
 entry(s);
 $('privacy').textContent='只把安装包发给信任的队友。启动后自动进入房间，组内可见昵称。服务器转发音视频，持有者即使不在语音频道也能看。';
}
bus.addEventListener('message',e=>show(e.data));
$('browse').onclick=()=>bus.postMessage('browse');
$('apply').onclick=()=>{
 $('apply').disabled=true;$('apply').textContent=last.installed?(last.same?'正在修复入口…':'正在检查并更新…'):'正在安装…';
 bus.postMessage('install|'+(Number($('direct').checked))+'|'+(Number($('login').checked)));
};
$('open').onclick=()=>bus.postMessage('launch');
$('remove').onclick=()=>$('confirm').showModal();
$('yes').onclick=()=>{$('confirm').close();bus.postMessage('remove')};
$('cancel').onclick=()=>$('confirm').close();
bus.postMessage('inspect');

