(()=>{
 const dialog=document.querySelector('#delete-model-dialog');
 const list=document.getElementById('model-list');
 const rows=[...list.querySelectorAll('[data-model]')];
 const search=document.getElementById('model-filter'),order=document.getElementById('model-order');
 const all=document.getElementById('model-all'),movable=document.getElementById('model-movable');
 const empty=document.getElementById('no-models');
 const importCount=list.querySelectorAll('.model-import').length;
 const canMove=row=>row.querySelector('.model-import')||!row.querySelector('.model-change').hidden;
 // Some publisher images have uneven margins. Measure a small sample once
 // per publisher and center the artwork only when it has a plain border.
 const layouts=new Map();
 function logoLayout(image){
  if(image.naturalWidth!==image.naturalHeight)return null;
  const canvas=document.createElement('canvas'),size=96;
  canvas.width=canvas.height=size;
  const ctx=canvas.getContext('2d');
  if(!ctx)return null;
  ctx.fillStyle='white';
  ctx.fillRect(0,0,size,size);
  ctx.drawImage(image,0,0,size,size);
  const pixels=ctx.getImageData(0,0,size,size).data;
  const [r,g,b]=pixels;
  let left=size,top=size,right=0,bottom=0;
  for(let y=0,i=0;y<size;y++)for(let x=0;x<size;x++,i+=4){
   // Allow for compression noise in a solid background.
   if(Math.max(Math.abs(pixels[i]-r),Math.abs(pixels[i+1]-g),Math.abs(pixels[i+2]-b))<32)continue;
   if(!x||!y||x===size-1||y===size-1)return null;
   left=Math.min(left,x);right=Math.max(right,x);
   top=Math.min(top,y);bottom=Math.max(bottom,y);
  }
  const span=Math.max(right-left,bottom-top)+1;
  if(span<size/3)return null;
  const scale=Math.min(1.5,size*.8/span);
  const dx=(size-1-left-right)*50/size,dy=(size-1-top-bottom)*50/size;
  return {background:'rgb('+r+' '+g+' '+b+')',transform:'scale('+scale+') translate('+dx+'%,'+dy+'%)'};
 }
 // Keep the built-in icon until the locally cached image has loaded.
 function showAvatar(tile,publisher){
  if(tile.dataset.requested===(publisher??''))return;
  tile.dataset.requested=publisher??'';
  tile.querySelector('img')?.remove();
  tile.style.backgroundColor='';
  if(!publisher)return;
  const image=new Image();
  image.alt=image.title='Hugging Face · '+publisher;
  image.onload=()=>{
   if(tile.dataset.requested!==publisher)return;
   if(!layouts.has(publisher)){
    try{layouts.set(publisher,logoLayout(image));}
    catch{layouts.set(publisher,null);} // Canvas reads can be disabled.
   }
   const layout=layouts.get(publisher);
   tile.style.backgroundColor=layout?.background??'white';
   image.style.transform=layout?.transform??'none';
   tile.prepend(image);
  };
  image.src='/api/models/avatars/'+encodeURIComponent(publisher);
 }
 for(const tile of list.querySelectorAll('[data-publisher]'))showAvatar(tile,tile.dataset.publisher);
 async function refreshAvatars(){
  try{
   const response=await (window.xurFetch??window.fetch)('/api/models');
   if(!response.ok)return;
   const status=await response.json();
   const publishers=new Map(status.models.map(model=>[model.path,model.avatarPublisher]));
   for(const row of rows)showAvatar(row.querySelector('.model-icon'),publishers.get(row.querySelector('[data-delete-model]').dataset.deleteModel));
   if(status.avatarsPending)setTimeout(refreshAvatars,2000);
  }catch{} // Offline and failed lookups leave the library usable.
 }
 if(list.dataset.avatarsPending)setTimeout(refreshAvatars,1000);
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
