(()=>{
 const dialog=document.querySelector('#delete-model-dialog');
 const list=document.getElementById('model-list');
 const rows=[...list.querySelectorAll('[data-model]')];
 const search=document.getElementById('model-filter'),order=document.getElementById('model-order');
 const all=document.getElementById('model-all'),movable=document.getElementById('model-movable');
 const empty=document.getElementById('no-models');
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
   row.hidden=(onlyMovable&&row.querySelector('.model-change').hidden)||!info.join(' ').toLowerCase().includes(query);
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
 // Only link a model that belongs to an item in the current transfer inventory.
 window.xurStorageInventory((usage,items)=>{
  if(usage.inventory?.canMove===false)items=new Map();
  let count=0;
  for(const row of rows){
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
 document.addEventListener('click',event=>{
  const button=event.target.closest('[data-delete-model]');if(!button||button.disabled||!dialog)return;
  dialog.querySelector('[name=path]').value=button.dataset.deleteModel;
  dialog.querySelector('[name=deletePath]').value=button.dataset.deletePath;
  dialog.querySelector('h2').textContent='Delete '+button.dataset.deleteName+'?';
  dialog.querySelector('#delete-model-path').textContent=button.dataset.deletePath;
  dialog.querySelector('#delete-model-repository').hidden=button.dataset.deletePath===button.dataset.deleteModel;
  dialog.showModal();
 });
 document.querySelector('#cancel-model-delete')?.addEventListener('click',()=>dialog.close());
 dialog?.querySelector('form').addEventListener('submit',()=>{
  for(const button of dialog.querySelectorAll('button'))button.disabled=true;
  dialog.querySelector('button.danger').textContent='Deleting…';
  dialog.addEventListener('cancel',event=>event.preventDefault(),{once:true});
 });
})();
