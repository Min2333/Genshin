'use strict';
// Isolated codec checks. No capture devices, playback, SDP, sockets or storage.
// A one-frame fallback lets receive-only devices prove decoding independently.
// The Annex B sample is a locally generated 320x180 two-tone pattern.
// The audio sample is one 20 ms stereo Opus silence packet.
window.TpHealth=(()=>{
 const tests=[
  {name:'H.264',mime:'video/h264',codecs:['avc1.42E01F','avc1.4D401F','avc1.64001F'],
   fallback:'avc1.42C01F',sample:'AAAAAWdCwB/ZAUGfnwEQAAADABAAAAMDwPGDJIAAAAABaMuDyyAAAAFliIQJ8mKAAKFsnJycnJycnJycmKAAMJUnJycnJycnJyddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddeA'},
  {name:'Opus',mime:'audio/opus',audio:true,codecs:['opus'],fallback:'opus',sample:'/P/+'}
 ];
 const width=1280,height=720,rate=48000,channels=2;
 const missing=Symbol('no interface'),unsupported=Symbol('unsupported'),timeout=Symbol('timeout'),stopped=Symbol('cancelled');
 let current=null;
 function rtc(t){
  const supports=type=>{
   try{
    const rows=type?.getCapabilities?.(t.audio?'audio':'video')?.codecs;
    if(!Array.isArray(rows)||!rows.length)return null;
    return rows.some(c=>c.mimeType?.toLowerCase()===t.mime);
   }catch{return null}
  };
  const tx=supports(window.RTCRtpSender),rx=supports(window.RTCRtpReceiver);
  return tx===null||rx===null?'WebRTC 能力未知':tx&&rx?'WebRTC 可收发':
   tx?'WebRTC 仅列出发送':rx?'WebRTC 仅列出接收':'WebRTC 未列出此格式';
 }
 // Bound configure, asynchronous codec errors, output and flush together.
 // A late support check cannot open a codec after cancellation or timeout.
 async function stage(signal,work){
  if(signal.aborted)throw stopped;
  let handle,fail,timer,alive=true;
  const errors=new Promise((_,reject)=>{fail=reject});
  const cancel=()=>fail(stopped);
  signal.addEventListener('abort',cancel,{once:true});
  timer=setTimeout(()=>fail(timeout),2200);
  function open(Type,output){
   if(!alive||signal.aborted)throw stopped;
   handle=new Type({
    error:e=>{if(alive)fail(e)},
    output:(value,meta)=>{
     try{if(alive)output(value,meta)}
     catch(e){fail(e)}
     finally{value.close?.()}
    }
   });
   return handle;
  }
  try{return await Promise.race([errors,Promise.resolve().then(()=>work(open))])}
  finally{
   alive=false;clearTimeout(timer);signal.removeEventListener('abort',cancel);
   try{if(handle&&handle.state!=='closed')handle.close()}catch{}
  }
 }
 async function choose(Type,configs){
  if(!Type)throw missing;
  if(!Type.isConfigSupported)return configs[0];
  for(const cfg of configs){
   try{if((await Type.isConfigSupported(cfg)).supported)return cfg}catch{}
  }
  throw unsupported;
 }
 const audioConfig={codec:'opus',numberOfChannels:channels,sampleRate:rate};
 function input(t){
  if(t.audio)return new Float32Array(channels*960);
  const pixels=new Uint8Array(width*height*3/2);
  pixels.fill(16,0,width*height);pixels.fill(128,width*height);
  for(let y=0;y<height;y++)pixels.fill(235,y*width+width/2,(y+1)*width);
  return pixels;
 }
 async function encode(t,open){
  const E=t.audio?window.AudioEncoder:window.VideoEncoder;
  if(!(t.audio?window.AudioData:window.VideoFrame))throw missing;
  const config=await choose(E,t.audio?[{...audioConfig,bitrate:96000}]:t.codecs.map(codec=>({
   codec,width,height,framerate:30,bitrate:1800000,latencyMode:'realtime',
   avc:{format:'annexb'}
  })));
  const chunks=[];
  let decoderConfig;
  const encoder=open(E,(packet,meta)=>{
   if(!packet.byteLength)return;
   if(!chunks.length)decoderConfig=meta?.decoderConfig;
   chunks.push(packet);
  });
  encoder.configure(config);
  const data=input(t);
  for(let i=0;i<(t.audio?3:2);i++){
   const frame=t.audio?new AudioData({format:'f32-planar',sampleRate:rate,numberOfChannels:channels,
    numberOfFrames:960,timestamp:i*20000,data}):new VideoFrame(data,{format:'I420',codedWidth:width,
    codedHeight:height,timestamp:i*33333,duration:33333});
   try{if(t.audio)encoder.encode(frame);else encoder.encode(frame,{keyFrame:i===0})}
   finally{frame.close()}
  }
  await encoder.flush();
  if(!chunks.length||(!t.audio&&chunks[0].type!=='key'))throw Error('no key sample');
  return {chunks,config:decoderConfig||(t.audio?audioConfig:{codec:config.codec,codedWidth:width,codedHeight:height}),width,height};
 }
 function fallback(t){
  const Packet=t.audio?window.EncodedAudioChunk:window.EncodedVideoChunk;
  if(!Packet)throw missing;
  const data=Uint8Array.from(atob(t.sample),s=>s.charCodeAt(0));
  const packet=new Packet({type:'key',timestamp:0,duration:t.audio?20000:33333,data});
  return {chunks:[packet],config:t.audio?audioConfig:{codec:t.fallback,codedWidth:320,codedHeight:180},width:320,height:180};
 }
 function verifyAudio(frame){
  if(!frame.numberOfFrames||frame.sampleRate!==rate||frame.numberOfChannels!==channels)return false;
  const samples=new Float32Array(frame.numberOfFrames);
  for(let i=0;i<channels;i++){
   frame.copyTo(samples,{planeIndex:i,format:'f32-planar'});
   if(samples.some(v=>!Number.isFinite(v)||Math.abs(v)>.01))return false;
  }
  return true;
 }
 function verifyVideo(frame,source){
  if(frame.displayWidth!==source.width||frame.displayHeight!==source.height)return false;
  // Only eight pixels of the synthetic output are read back.
  const canvas=typeof OffscreenCanvas==='function'?new OffscreenCanvas(8,1):document.createElement('canvas');
  canvas.width=8;canvas.height=1;
  const ctx=canvas.getContext('2d',{willReadFrequently:true});
  ctx.drawImage(frame,0,0,8,1);
  const pixels=ctx.getImageData(0,0,8,1).data;
  return pixels[4]<65&&pixels[24]>190&&pixels[7]===255&&pixels[27]===255;
 }
 async function decode(t,open,encoded){
  const D=t.audio?window.AudioDecoder:window.VideoDecoder;
  const source=encoded||fallback(t);
  const config=await choose(D,[source.config]);
  let count=0,invalid=false;
  const decoder=open(D,frame=>{
   if(!(t.audio?verifyAudio(frame):verifyVideo(frame,source)))invalid=true;
   count++;
  });
  decoder.configure(config);
  for(const packet of source.chunks)decoder.decode(packet);
  await decoder.flush();
  if(!count||invalid)throw Error('sample verification');
 }
 const note=e=>e===missing?'无接口':e===unsupported?'不支持':e===timeout?'超时':e?'未通过':'通过';
 async function check(t,signal){
  const capability=rtc(t);
  let encoded,encError,decError;
  try{encoded=await stage(signal,open=>encode(t,open))}catch(e){encError=e||true}
  try{await stage(signal,open=>decode(t,open,encoded))}catch(e){decError=e||true}
  if(signal.aborted)return {name:t.name,state:'skip',detail:'已取消'};
  const both=!encError&&!decError;
  const state=both&&capability==='WebRTC 可收发'?'ok':encError===missing&&decError===missing?'skip':'warn';
  const detail=both?(t.audio?'48 kHz 双声道静音编解码通过':'720p 合成画面编解码通过'):
   '编码'+note(encError)+' · '+(encError?'样本':'')+'解码'+note(decError);
  return {name:t.name,state,detail:detail+' · '+capability};
 }
 function notify(fn,item){try{fn({...item})}catch{}}
 async function run(progress){
  if(!current){
   const batch=current={controller:new AbortController(),rows:[],listeners:new Set()};
   batch.done=(async()=>{
    for(const t of tests){
     const item=await check(t,batch.controller.signal);
     batch.rows.push(item);
     for(const listener of batch.listeners)notify(listener,item);
    }
   })().finally(()=>{if(current===batch)current=null});
  }
  const batch=current;
  if(typeof progress==='function'){
   for(const item of batch.rows)notify(progress,item);
   batch.listeners.add(progress);
  }
  await batch.done;
  return batch.rows.map(item=>({...item}));
 }
 function cancel(){current?.controller.abort()}
 window.addEventListener('pagehide',cancel);
 return Object.freeze({run,cancel});
})();
