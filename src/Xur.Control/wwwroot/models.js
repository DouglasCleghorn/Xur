(()=>{
 const dialog=document.querySelector('#delete-model-dialog');
 const list=document.getElementById('model-list');
 const rows=[...list.querySelectorAll('[data-model]')];
 const search=document.getElementById('model-filter'),order=document.getElementById('model-order');
 const all=document.getElementById('model-all'),movable=document.getElementById('model-movable');
 const empty=document.getElementById('no-models');
 const importCount=list.querySelectorAll('.model-import').length;
 const canMove=row=>row.querySelector('.model-import')||!row.querySelector('.model-change').hidden;
 let onlyMovable=false;
 function filter(){
  const query=search.value.trim().toLowerCase();
  let count=0;
  for(const row of rows){
   const info=[row.dataset.model,row.dataset.format,row.querySelector('.model-source').textContent,row.querySelector('.model-path').textContent];
   row.hidden=(onlyMovable&&!canMove(row))||!info.join(' ').toLowerCase().includes(query);
   if(!row.hidden)count++;
  }
  all.setAttribute('aria-pressed',String(!onlyMovable));
  movable.setAttribute('aria-pressed',String(onlyMovable));
  document.getElementById('model-count').textContent=count===rows.length?'':count+' of '+rows.length;
  if(empty)empty.hidden=count!==0;
 }
 search.addEventListener('input',filter);
 all.onclick=()=>{onlyMovable=false;filter();};
 movable.onclick=()=>{onlyMovable=true;filter();};
 document.getElementById('model-reset')?.addEventListener('click',()=>{
  search.value='';onlyMovable=false;filter();search.focus();
 });
 order.onchange=()=>{
  rows.sort((a,b)=>{
   const byName=a.dataset.model.localeCompare(b.dataset.model,undefined,{numeric:true});
   if(order.value==='size')return b.dataset.bytes-a.dataset.bytes||byName;
   if(order.value==='format')return a.dataset.format.localeCompare(b.dataset.format)||byName;
   return byName;
  });
  list.replaceChildren(...rows);
 };
 // An external model can enter the library even without a second managed drive.
 movable.querySelector('span').textContent=importCount;
 movable.hidden=!importCount;
 window.xurStorageInventory((usage,items)=>{
  if(usage.inventory?.canMove===false)items=new Map();
  let count=importCount;
  for(const row of rows){
   if(row.querySelector('.model-import'))continue;
   const path=row.querySelector('[data-delete-model]').dataset.deleteModel;
   let item=items.get(path);
   for(let dir=path;!item&&dir.lastIndexOf('/')>0;){
    dir=dir.slice(0,dir.lastIndexOf('/'));
    const parent=items.get(dir);
    if(parent?.folders?.includes(dir))item=parent;
   }
   const link=row.querySelector('.model-change');
   link.hidden=!item;
   if(item){
    link.href=window.xurStorageMoveUrl(item);
    link.title='Review the entire item in Move files · '+item.name;
    link.setAttribute('aria-label','Change drive for '+row.dataset.model);
    count++;
   }
  }
  movable.querySelector('span').textContent=count;
  movable.hidden=count===0;
  if(!count)onlyMovable=false;
  filter();
 });
 if(!dialog)return;
 const form=dialog.querySelector('form'),confirm=dialog.querySelector('button.danger');
 const description=dialog.querySelector('#delete-model-description'),managedDescription=description.textContent;
 const path=dialog.querySelector('#delete-model-path'),review=dialog.querySelector('#delete-model-review');
 const status=dialog.querySelector('#delete-model-status'),entries=dialog.querySelector('#delete-model-entries');
 const cacheWarning=dialog.querySelector('#delete-model-repository'),deleteWarning=cacheWarning.textContent;
 let pending;
 dialog.addEventListener('close',()=>{if(!dialog.open)pending?.abort();});
 document.addEventListener('click',async event=>{
  const action=event.target.closest('[data-delete-model],.model-import');if(!action||action.disabled)return;
  const moving=action.matches('.model-import');
  const button=action.closest('.model-actions').querySelector('[data-delete-model]');
  const {deleteModel,deletePath,deleteName,external}=button.dataset;
  const needsReview=moving||external==='true',repository=deleteModel!==deletePath;
  pending?.abort();
  const request=pending=new AbortController();
  form.action=moving?'/models/import':'/models/delete';
  form.elements.path.value=deleteModel;
  form.elements.deletePath.value=deletePath;
  form.elements.deletePath.disabled=moving;
  form.elements.destination.value='';
  form.elements.destination.disabled=!moving;
  form.elements.reviewDigest.value='';
  dialog.querySelector('h2').textContent=moving?'Move '+deleteName+' to Xur?':'Delete '+deleteName+'?';
  description.textContent=moving?'Xur will copy these items into the selected model library, verify each file, then remove the originals. Other apps using the old paths will lose access.':
   needsReview?'Only the listed items will be permanently deleted from external storage. Xur cannot restore them.':managedDescription;
  path.textContent=deletePath;
  path.parentElement.hidden=needsReview&&!repository;
  cacheWarning.hidden=!repository;
  cacheWarning.textContent=moving?'This moves the entire cached Hugging Face repository, including every revision, blob and extra file.':deleteWarning;
  dialog.querySelector('#delete-model-managed').hidden=needsReview;
  review.hidden=!needsReview;
  entries.hidden=true;
  entries.replaceChildren();
  entries.setAttribute('aria-label',moving?'Source and destination paths':'Items to delete permanently');
  status.classList.remove('danger-text');
  status.textContent=moving?'Checking files and storage. Large GGUF files can take several minutes to hash.':'Checking files…';
  confirm.disabled=needsReview;
  confirm.classList.toggle('danger',!moving);
  confirm.textContent=moving?'Move to Xur':'Delete model';
  dialog.showModal();
  if(!needsReview)return;
  try{
   const response=await (window.xurFetch??window.fetch)(form.action+'/preview',{
    method:'POST',headers:{RequestVerificationToken:form.elements.__RequestVerificationToken.value},
    body:new URLSearchParams(moving?{path:deleteModel}:{path:deleteModel,deletePath}),signal:request.signal
   });
   const plan=await response.json().catch(()=>null);
   if(!dialog.open||request.signal.aborted)return;
   if(!response.ok||plan?.path!==deleteModel||(moving?plan.source:plan.deletePath)!==deletePath||!plan.digest||!plan.entries?.length||
      (moving&&(!plan.destination||plan.entries.some(e=>!e.destination)))){
    throw Error(plan?.error||'Could not verify the file list. Scan storage again.');
   }
   const rows=document.createDocumentFragment();
   for(const entry of plan.entries){
    const row=document.createElement('li'),name=document.createElement('code'),detail=document.createElement('small');
    name.textContent=entry.path;
    detail.textContent=entry.kind==='file'?entry.bytes.toLocaleString()+' bytes':entry.kind==='link'?'Symbolic link':'Folder';
    row.append(name,detail);
    if(moving){
     const destination=document.createElement('code');
     destination.className='model-destination';
     destination.textContent='To '+entry.destination;
     row.append(destination);
    }
    rows.append(row);
   }
   entries.append(rows);
   entries.hidden=false;
   status.textContent=plan.entries.length+(plan.entries.length===1?' item':' items')+(moving?' to move':' to delete');
   if(moving)form.elements.destination.value=plan.destination;
   form.elements.reviewDigest.value=plan.digest;
   confirm.disabled=false;
  }catch(error){
   if(!dialog.open||request.signal.aborted)return;
   status.classList.add('danger-text');
   status.textContent=error.message||'Could not review this model. Scan storage again.';
  }
 });
 dialog.querySelector('#cancel-model-delete').addEventListener('click',()=>dialog.close());
 form.addEventListener('submit',event=>{
  if(confirm.disabled||(!review.hidden&&!form.elements.reviewDigest.value)){event.preventDefault();return;}
  for(const button of dialog.querySelectorAll('button'))button.disabled=true;
  confirm.textContent=form.elements.destination.disabled?'Deleting…':'Starting move…';
  dialog.addEventListener('cancel',event=>event.preventDefault(),{once:true});
 });
})();
