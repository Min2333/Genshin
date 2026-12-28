'use strict';
// Only the displayed labels are retained between renders. A name is neither
// a connection identifier nor a unique key: two viewers may share a name.
let audienceLabels='';
function renderAudience(x){
 const heading=document.getElementById('audience');
 const count=document.getElementById('audienceCount');
 const list=document.getElementById('audienceList');
 if(!heading||!count||!list)return;
 const show=x?.ready&&x.role==='share'&&!document.getElementById('hostPanel').hidden;
 const rows=show&&typeof audienceRows==='function'?audienceRows(x):[];
 if(!rows.length){
  if(audienceLabels){
   heading.hidden=list.hidden=true;
   count.textContent='';list.replaceChildren();
   list.removeAttribute('data-count');
   audienceLabels='';
  }
  return;
 }
 const labels=rows.map(({alias,g})=>[typeof alias==='string'?alias.trim():'',typeof g==='string'?g:'']);
 const key=JSON.stringify(labels);
 if(key===audienceLabels)return;
 const names=document.createDocumentFragment();
 for(const [name,mask] of labels){
  const item=document.createElement('li'),text=document.createElement('bdi');
  team.renderName(text,name,mask,'未提供昵称');
  item.title=text.title=name||text.textContent||'队友昵称';
  if(!name&&!text.querySelector('canvas'))item.className='unnamed';
  item.append(text);names.append(item);
 }
 const label=labels.length+' 人在看';
 if(count.textContent!==label)count.textContent=label;
 list.dataset.count=String(labels.length);
 list.replaceChildren(names);
 heading.hidden=list.hidden=false;
 audienceLabels=key;
}
