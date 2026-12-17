(()=>{
 const panel=document.querySelector('#data-storage'), find=id=>document.getElementById(id);
 const dialog=find('move-review'),picker=find('move-destination'),confirm=find('move-confirm');
 const reviewStatus=find('review-status'),notice=panel.querySelector('.transfer-notice');
 const rows=[...panel.querySelectorAll('.move-item')],forms=[...panel.querySelectorAll('.storage-default')];
 const selected=()=>rows.filter(row=>row.querySelector('input').checked);
 const tools=find('move-open'),search=find('move-search'),filter=find('move-filter');
 const scopes=[...panel.querySelectorAll('[data-move-scope]')];
 const visible=find('move-visible'),clear=find('move-clear'),reveal=find('move-reveal');
 let scope='all';
 const options=[...picker.options].sort((a,b)=>Number(b.dataset.free)-Number(a.dataset.free));
 const size=bytes=>{
  let unit=0;
  while(bytes>=1024&&unit<6){bytes/=1024;unit++;}
  return Number(bytes.toFixed(1))+' '+['B','KiB','MiB','GiB','TiB','PiB','EiB'][unit];
 };
 const sum=items=>items.reduce((total,row)=>total+Number(row.dataset.bytes),0);
 const moving=()=>panel.dataset.moving==='true';
 let request,review,revision=0;
 async function api(path,body){
  const response=await (window.xurFetch??window.fetch)('/api/storage/'+path,body===undefined?{}:{
   method:'POST',headers:{'Content-Type':'application/json',RequestVerificationToken:panel.querySelector('[name=__RequestVerificationToken]')?.value??''},
   body:JSON.stringify(body)
  });
  const value=await response.json().catch(()=>null);
  if(!response.ok||(!value&&body!==undefined))throw Error(value?.error||'Storage is unavailable. Refresh to check the move.');
  return value;
 }
 function update(){
  if(tools){
   const term=search.value.trim().toLowerCase();
   for(const button of scopes)button.setAttribute('aria-pressed',String(button.dataset.moveScope===scope));
   for(const row of rows){
    row.hidden=(scope!=='all'&&row.dataset.scope!==scope)||(filter.value!==''&&row.dataset.drive!==filter.value)||
     (term!==''&&!row.textContent.toLowerCase().includes(term));
   }
   const chosen=selected(),shown=rows.filter(row=>!row.hidden);
   const hidden=chosen.filter(row=>row.hidden).length;
   const visibleCount=chosen.length-hidden;
   visible.checked=shown.length>0&&visibleCount===shown.length;
   visible.indeterminate=visibleCount>0&&!visible.checked;
   const overLimit=shown.length+hidden>128&&!visible.checked;
   visible.disabled=moving()||options.length<2||!shown.length||overLimit;
   visible.parentElement.title=overLimit?'Filter to select at most 128 items at once':'';
   clear.hidden=!chosen.length;
   clear.disabled=moving();
   reveal.hidden=!hidden;
   reveal.textContent=hidden+' hidden · Show all';
   tools.disabled=moving()||!chosen.length||chosen.length>128;
   find('move-summary').textContent=chosen.length>128?'Select at most 128 items':
    chosen.length?chosen.length+' selected · '+size(sum(chosen)):
    shown.length+(shown.length===1?' item':' items')+' · '+size(sum(shown));
   find('no-items').hidden=!!shown.length;
  }
  for(const form of forms){
   const field=form.elements.destination;
   const unchanged=field.selectedOptions[0]?.defaultSelected;
   form.classList.toggle('changed',!unchanged);
   form.querySelector('button').disabled=moving()||field.disabled||unchanged;
  }
  panel.dataset.editing=String(dialog.open||scope!=='all'||selected().length>0||!!search?.value||!!filter?.value||
    forms.some(form=>!form.elements.destination.selectedOptions[0]?.defaultSelected));
 }
 function status(stage,message,busy){
  notice.hidden=false;
  notice.dataset.stage=stage;
  notice.querySelector('progress').hidden=!busy;
  notice.querySelector('[data-check-profile]').hidden=stage!=='Failed';
  find('storage-move-status').textContent=message;
  panel.dataset.moving=String(busy);
  panel.querySelectorAll('.move-item input,.move-item button').forEach(el=>el.disabled=busy||options.length<2);
  panel.querySelectorAll('.storage-default select').forEach(el=>el.disabled=busy);
  update();
 }
 function error(message){
  reviewStatus.textContent=message;
  reviewStatus.classList.add('error');
  confirm.disabled=true;
 }
 async function preview(){
  const current=++revision;
  review=null;
  confirm.disabled=true;
  find('move-capacity').hidden=true;
  find('review-profile').textContent='';
  reviewStatus.classList.remove('error');
  reviewStatus.textContent='Checking storage and profiles…';
  if(!picker.value){error('No other drive is available. Select items from one drive or connect another data drive.');return;}
  request.destination=picker.value;
  try{
   const plan=await api('moves/preview',request);
   if(current!==revision||!dialog.open)return;
   if(plan.estimate){
    const {bytes,available,required}=plan.estimate;
    find('move-free').textContent=size(available);
    find('move-after').textContent=size(available-bytes);
    const space=find('move-use');
    space.style.width=(available?Math.min(100,100*bytes/available):0)+'%';
    space.style.backgroundColor=picker.selectedOptions[0].style.getPropertyValue('--drive');
    space.parentElement.title=size(bytes)+' of '+size(available)+' available space needed for this move';
    find('move-capacity').hidden=false;
    reviewStatus.textContent=size(required-bytes)+' reserved for working space.';
    if(request.group==='containers')confirm.textContent='Move '+size(bytes);
   }else reviewStatus.textContent='';
   find('review-profile').textContent=plan.profile?
    'Xur will unload “'+plan.profile+'” and reload it after the move. You can close this tab.':'No active profile needs to be unloaded.';
   review=plan;
   confirm.disabled=false;
  }catch(e){if(current===revision)error(e.message);}
 }
 function open(items,form){
  if(moving())return;
  const group=form?.dataset.group??'items';
  const containers=group==='containers';
  request=containers?{group,removeSource:true}:form?{group}:{group,items:items.map(row=>row.querySelector('input').value),removeSource:true};
  const title=containers?'Move container storage':form?'Change storage location':items.length===1?'Move 1 item':'Move '+items.length+' items';
  find('review-heading').textContent=title;
  const list=find('review-items');
  list.replaceChildren();
  if(form){
   const current=document.createElement('div'),name=document.createElement('span'),source=document.createElement('small');
   name.textContent=form.querySelector('label').textContent;
   source.textContent='From '+form.dataset.current;
   name.append(source);
   current.append(name);
   list.append(current);
   if(group==='default'){
    const inherited=forms.filter(f=>f.elements.destination.querySelector('option[value="inherit"]')?.defaultSelected);
    const affected=document.createElement('small');
    affected.textContent=inherited.length?'Also changes '+inherited.map(f=>f.querySelector('label').textContent).join(' and ')+'.':'The library and workspace use separate destinations.';
    list.append(affected);
   }
   picker.replaceChildren(form.elements.destination.selectedOptions[0].cloneNode(true));
  }else{
   for(const item of items){
    const line=document.createElement('div'),name=document.createElement('span'),amount=document.createElement('strong'),source=document.createElement('small');
    name.textContent=item.dataset.name;
    const drive=item.querySelector('.item-source');
    source.textContent='From '+drive.textContent;
    source.style.setProperty('--drive',drive.style.getPropertyValue('--drive'));
    name.append(source);
    amount.textContent=size(Number(item.dataset.bytes));
    line.append(name,amount);
    list.append(line);
   }
   const sources=new Set(items.map(item=>item.dataset.drive));
   picker.replaceChildren(...options.filter(o=>!sources.has(o.value)).map(o=>o.cloneNode(true)));
   if(picker.options.length)picker.selectedIndex=0;
  }
  picker.disabled=!!form||!picker.options.length;
  find('review-removal').textContent=containers?
   'All containers will be offline while Xur copies images, layers and volumes, including T3 Code’s home. Xur verifies the copy and opens it with Podman before removing the original. Keep the destination drive connected for containers to start.':form?
   'Xur verifies the copy and keeps the originals. Individually moved items stay on their current drives.' :
   'Xur verifies every file before switching locations. It then removes the originals from the source drive.';
  confirm.textContent=containers?'Move container storage':form?'Change location':'Move '+size(sum(items));
  dialog.showModal();
  update();
  preview();
 }
 picker.addEventListener('change',preview);
 dialog.addEventListener('close',()=>{revision++;update();});
 find('move-cancel').addEventListener('click',()=>dialog.close());
 dialog.addEventListener('cancel',event=>{if(moving())event.preventDefault();});
 confirm.addEventListener('click',async()=>{
  if(!review||moving())return;
  panel.dataset.moving='true';
  confirm.disabled=picker.disabled=find('move-cancel').disabled=true;
  reviewStatus.textContent='Starting move…';
  try{
   const result=await api('moves',{request:review.request,digest:review.digest});
   dialog.close();
   notice.querySelector('details')?.remove();
   notice.querySelector('[data-copy-path]')?.remove();
   status(result.stage,result.message,true);
   notice.scrollIntoView({block:'nearest'});
   follow(result.id);
  }catch(e){
   panel.dataset.moving='false';
   error(e.message);
   picker.disabled=request.group!=='items';
  }finally{find('move-cancel').disabled=false;}
 });
 function follow(id){
  const topic=id?'moves':'locations';
  function receive(data,failed){
   if(failed){status('Unknown','Storage status unavailable. Reconnecting…',true);return;}
   if(!data||!data.busy||(id&&data.id!==id)){location.reload();return;}
   const job=id?data:data.job;
   status(job?.stage,job?.message||'Preparing storage…',true);
  }
  if(window.xurLive)window.xurLive.watch(topic,receive);
  else api(topic).then(receive).catch(()=>receive(null,true));
 }
 if(tools){
  // Carry only opaque IDs across full-page tool tabs. Never restore a destination or approval.
  const key='xur.storage.selection';
  const tabs=[...document.querySelectorAll('.storage-tabs a')].filter(link=>link.pathname!=='/storage');
  try{
   const saved=sessionStorage.getItem(key);
   sessionStorage.removeItem(key);
   if(saved&&!moving()&&document.referrer&&tabs.some(link=>link.pathname===new URL(document.referrer).pathname)){
    const ids=new Set(JSON.parse(saved));
    const matches=rows.map(row=>row.querySelector('input')).filter(input=>!input.disabled&&ids.has(input.value));
    if(matches.length===ids.size)for(const input of matches)input.checked=true;
   }
  }catch{}
  for(const link of tabs)link.addEventListener('click',event=>{
   if(moving()||event.button!==0||event.ctrlKey||event.metaKey||event.shiftKey||event.altKey)return;
   const ids=selected().map(row=>row.querySelector('input').value);
   try{if(ids.length)sessionStorage.setItem(key,JSON.stringify(ids));}catch{}
  });
  function resetFilters(){
   filter.value='';
   search.value='';
   scope='all';
   update();
  }
  for(const button of scopes)button.onclick=()=>{scope=button.dataset.moveScope;update();};
  visible.onchange=()=>{
   for(const row of rows)if(!row.hidden)row.querySelector('input').checked=visible.checked;
   update();
  };
  clear.onclick=()=>{
   for(const row of selected())row.querySelector('input').checked=false;
   update();
   visible.focus();
  };
  reveal.onclick=find('move-reset').onclick=()=>{resetFilters();search.focus();};
  search.addEventListener('input',update);
  filter.addEventListener('change',update);
  tools.addEventListener('click',()=>open(selected()));
  for(const row of rows){
   row.querySelector('input').addEventListener('change',update);
   row.querySelector('button').addEventListener('click',()=>open([row]));
  }
 }
 for(const form of forms){
  form.addEventListener('change',update);
  form.addEventListener('submit',event=>{event.preventDefault();open([],form);});
 }
 update();
 if(moving())follow(panel.dataset.operation);
})();
