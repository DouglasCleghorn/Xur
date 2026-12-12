(()=>{
 const panel=document.querySelector('#data-storage');if(!panel)return;
 const forms=[...panel.querySelectorAll('form')],status=panel.querySelector('#storage-move-status');
 const token=panel.querySelector('[name=__RequestVerificationToken]')?.value;
 const sleep=()=>new Promise(resolve=>setTimeout(resolve,2000));
 const profileSave=document.querySelector('#profile-form .action-bar button');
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
 async function follow(id){
  for(;;){
   const move=await api('storage/moves');
   if(!move||move.id!==id)throw Error('Storage status changed. Check Storage manager and Profiles.');
   status.textContent=move.message;
   if(!move.busy){
    if(move.stage!=='Complete')throw Error(move.message);
    finish(await api('storage/locations'),move.message);
    return;
   }
   await sleep();
  }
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
  status.textContent='Checking storage and profiles…';
  try{
   const request={group:form.dataset.group,destination:form.elements.destination.value};
   const plan=await api('storage/moves/preview',request);
   const move=await api('storage/moves',{request:plan.request,digest:plan.digest});
   await follow(move.id);
  }catch(error){await failed(error);}
 }));
 if(panel.dataset.operation){
  disable(true);
  follow(panel.dataset.operation).catch(failed);
 }else if(forms.some(form=>form.querySelector('button').disabled)){
  disable(true);
  // A move started by another client can outlive the control service.
  (async()=>{
   for(;;){
    const storage=await api('storage/locations');
    status.textContent=storage.job?.message||'Preparing storage…';
    if(!storage.busy){finish(storage);return;}
    await sleep();
   }
  })().catch(failed);
 }
})();
