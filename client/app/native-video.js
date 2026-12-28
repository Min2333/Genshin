'use strict';
// Local Windows capture with an explicit choice. No browser screen capture.
// Each selection has a fresh ID. Frames arrive in a read-only pair of buffers;
// the producer can reuse a slot only after this side has copied the frame.
const NativeVideo=(()=>{
 const bridge=window.chrome?.webview;
 let job=null;
 const send=msg=>bridge?.postMessage(msg);
 const release=b=>{if(b)try{bridge.releaseBuffer(b)}catch{}};
 function finish(j,reason,notify=false){
  if(!j||job!==j)return;
  job=null;
  clearInterval(j.idle);clearTimeout(j.timeout);
  send('release|'+j.id);
  release(j.buf);j.buf=null;
  j.last?.close();j.last=null;
  j.writer?.close().catch(()=>{});
  j.track?.stop();
  j.canvas=null;j.ctx=null;
  const event=()=>j.track?.dispatchEvent(new Event('ended'));
  if(!j.sent)j.reject(reason||new DOMException('选择已取消','AbortError'));
  else if(notify)queueMicrotask(event);
 }
 const fault=(j,name='NotReadableError')=>finish(j,new DOMException('无法采集所选窗口',name),true);
 const stamp=()=>Math.round(performance.now()*1000);
 function paint(j,f){
  const c=j.ctx;
  c.save();
  if(j.angle){
   c.translate(j.tw/2,j.th/2);c.rotate(j.angle*Math.PI/180);
   const sideways=j.angle%180!==0,w=sideways?j.th:j.tw,h=sideways?j.tw:j.th;
   c.drawImage(f,-w/2,-h/2,w,h);
  }else c.drawImage(f,0,0,j.tw,j.th);
  c.restore();
 }
 function write(j,f){
  if(j.writer){
   j.writing=true;
   j.writer.write(f).then(()=>{j.writing=false},()=>fault(j));
  }else{
   paint(j,f);j.track.requestFrame?.();
  }
  f.close();
 }
 function input(j,d){
  if(!j.buf||j.paused||j.writing)return;
  const bytes=j.w*j.h*4;
  const frame=new VideoFrame(new Uint8Array(j.buf,d.index*bytes,bytes),{
    format:'BGRA',codedWidth:j.w,codedHeight:j.h,timestamp:stamp(),alpha:'discard'
  });
  let out;
  try{
   if(j.writer&&(j.angle||j.tw!==j.w||j.th!==j.h)){
    paint(j,frame);
    out=new VideoFrame(j.canvas,{timestamp:frame.timestamp,alpha:'discard'});
   }else out=frame.clone();
  }finally{frame.close()}
  j.last?.close();j.last=out.clone();
  write(j,out);
  const now=performance.now();
  j.updated=now;
  if(!j.sent){
   clearTimeout(j.timeout);j.sent=true;j.start=now;
   j.resolve(new MediaStream([j.track]));
  }
  ++j.frames;
  if(now-j.start>=1000){
   j.x.captureFPS=Math.round(j.frames*1000/(now-j.start));j.frames=0;j.start=now;
  }
 }
 function buffer(e){
  const d=e.additionalData||{},b=e.getBuffer(),j=job;
  if(!j||j.id!==d.id){release(b);return}
  try{
   release(j.buf);j.buf=b;
   j.w=d.w;j.h=d.h;
   if(!(d.w>1&&d.h>1&&b.byteLength===8*d.w*d.h))throw Error('buffer');
   j.angle=[90,180,270].includes(d.angle)?d.angle:0;
   const sideways=j.angle%180!==0,dw=sideways?j.h:j.w,dh=sideways?j.w:j.h;
   let scale=Math.min(1,j.p.w/dw,j.p.h/dh);
   if(dh>=720)scale=Math.max(scale,720/dh);
   const even=z=>Math.max(2,Math.floor(z*scale/2)*2);
   j.x.captureWidth=j.tw=even(dw);j.x.captureHeight=j.th=even(dh);
   if(!j.track&&typeof MediaStreamTrackGenerator==='function'){
    try{
     j.track=new MediaStreamTrackGenerator({kind:'video'});
     j.writer=j.track.writable.getWriter();
    }catch{j.track=null;j.writer=null}
   }
   j.last?.close();j.last=null;
   if(!j.writer||j.angle||j.tw!==j.w||j.th!==j.h){
    j.canvas=j.canvas||document.createElement('canvas');
    j.canvas.width=j.tw;j.canvas.height=j.th;
    j.ctx=j.canvas.getContext('2d',{alpha:false,desynchronized:true});
    j.ctx.imageSmoothingEnabled=true;j.ctx.imageSmoothingQuality='low';
    if(!j.track)j.track=j.canvas.captureStream(0).getVideoTracks()[0];
   }
  }catch{j.x.captureProblem='buffer';fault(j)}
 }
 if(bridge){
  bridge.addEventListener('sharedbufferreceived',buffer);
  bridge.addEventListener('message',e=>{
   const d=e.data||{},j=job;
   if(!j||!d.capture||d.id!==j.id)return;
   if(d.capture==='frame'){
    try{input(j,d)}catch{j.x.captureProblem='frame';fault(j)}
    finally{send('seen|'+j.id+'|'+d.n)}
   }else if(d.capture==='started'){
    clearTimeout(j.timeout);
    if(!j.sent)j.timeout=setTimeout(()=>{j.x.captureProblem='timeout';fault(j)},10000);
   }else if(d.capture==='cancel')finish(j);
   else if(d.capture==='stopped'){j.x.stoppedByUser=true;finish(j,null,true)}
   else {j.x.captureProblem=d.capture;fault(j,d.capture==='unsupported'?'NotSupportedError':'NotReadableError')}
  });
 }
 function pick(x,p,entire=false){
  return new Promise((resolve,reject)=>{
   if(job||!bridge||typeof VideoFrame!=='function'){reject(new DOMException('需要 Windows 屏幕采集支持','NotSupportedError'));return}
   const id=x.captureId=crypto.getRandomValues(new Uint32Array(1))[0].toString(16).padStart(8,'0');
   const j=job={x,p,id,resolve,reject,start:performance.now(),frames:0};
   // A static window may produce no new frames. Refresh late viewers without
   // recapturing, restarting the picker, or sending stale frames after a stop.
   j.idle=setInterval(()=>{
    if(j===job&&j.last&&!j.paused&&!j.writing&&performance.now()-j.updated>550){
     try{write(j,new VideoFrame(j.last,{timestamp:stamp()}));j.x.captureFPS=1}catch{fault(j)}
    }
   },500);
   send('capture|'+id+'|'+(p.fps===60?60:30)+(entire?'|display':''));
  });
 }
 function stop(x){if(job?.x===x)finish(job)}
 function pause(x,flag){
  if(!job||job.x!==x)return;
  job.paused=!!flag;
  send((flag?'pause|':'resume|')+job.id);
 }
 window.addEventListener('pagehide',()=>finish(job));
 return {pick,stop,pause};
})();

