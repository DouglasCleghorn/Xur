(()=>{
 const panel=document.querySelector('#data-storage');if(!panel)return;
 const forms=[...panel.querySelectorAll('form')],status=panel.querySelector('#storage-move-status');
 const token=panel.querySelector('[name=__RequestVerificationToken]')?.value;
 const profileSave=document.querySelector('#profile-form .action-bar button');
 const dialog=panel.querySelector('#move-review'),confirm=panel.querySelector('#move-confirm');
 const interruption=window.xurStorageInterruption(confirm);
 panel.querySelector('#move-cancel').onclick=()=>dialog.close();
 confirm.onclick=()=>dialog.close('approve');
 const disable=value=>{panel.dataset.moving=String(value);forms.forEach(form=>form.querySelectorAll('select,button').forEach(input=>input.disabled=value));if(profileSave)profileSave.disabled=value;};
 function finish(storage,message){
  if(!profileSave){location.reload();return;}
  // Refresh only the library controls so a move preserves unsaved workload edits.
  const group=storage.groups?.find(g=>g.id==='models');
  if(group){
   forms[0].elements.destination.value=group.selection;
   panel.querySelectorAll('.model-storage-path').forEach((link,i)=>{
    const path=group.paths[i],url=new URL(link.href);url.searchParams.set('location',path);link.href=url;link.querySelector('code').textContent=path;
   });
  }
  status.textContent=group?.error||message||storage.job?.message||'Download location updated.';
  disable(false);
 }
 async function api(path,body){
  const response=await (window.xurFetch??window.fetch)('/api/'+path,body===undefined?{}:{method:'POST',headers:{'Content-Type':'application/json',RequestVerificationToken:token},body:JSON.stringify(body)});
  const value=await response.json().catch(()=>({}));if(!response.ok)throw Error(value.error||'Storage request failed. Refresh to check its status.');return value;
 }
 function follow(id){
  const topic=id?'moves':'locations';
  let unsubscribe;
  async function receive(data,unavailable){
   if(unavailable){status.textContent='Storage status unavailable. Reconnecting…';return;}
   try{
    if(!data||(id&&data.id!==id))throw Error('Storage status changed. Check Storage manager and Profiles.');
    status.textContent=(id?data:data.job)?.message||'Preparing storage…';
    if(data.busy)return;
    unsubscribe?.();
    if(id&&data.stage!=='Complete')throw Error(data.message);
    finish(id?await api('storage/locations'):data,data.message);
   }catch(error){unsubscribe?.();await failed(error);}
  }
  if(window.xurLive)unsubscribe=window.xurLive.watch(topic,receive);
  else api('storage/'+topic).then(receive).catch(failed);
 }
 async function failed(error){
  if(profileSave){
   const latest=await api('storage/locations').catch(()=>null);
   if(latest)finish(latest);
  }
  status.textContent=error.message+' Original files were retained. Check Storage manager and Profiles before retrying.';
  disable(false);
 }
 forms.forEach(form=>form.addEventListener('submit',async event=>{
  event.preventDefault();
  if(panel.dataset.moving==='true')return;
  disable(true);
  const previous=status.textContent;
  status.textContent='Checking storage, profiles and services…';
  try{
   const request={group:form.dataset.group,destination:form.elements.destination.value};
   const plan=await api('storage/moves/preview',request);
   panel.querySelector('#review-destination').textContent='Xur will copy the library to '+form.elements.destination.selectedOptions[0].textContent+' and keep the originals.';
   interruption.show(plan);
   dialog.returnValue='';
   const closed=new Promise(resolve=>dialog.addEventListener('close',resolve,{once:true}));
   dialog.showModal();
   await closed;
   const approval=dialog.returnValue==='approve'&&interruption.approval();
   interruption.show(null);
   if(!approval){status.textContent=previous;disable(false);return;}
   status.textContent='Starting move…';
   const move=await api('storage/moves',approval);
   follow(move.id);
  }catch(error){await failed(error);}
 }));
 if(panel.dataset.operation){
  disable(true);
  follow(panel.dataset.operation);
 }else if(forms.some(form=>form.querySelector('button').disabled)){
  disable(true);
  // A move started by another client can outlive the control service.
  follow();
 }
})();
