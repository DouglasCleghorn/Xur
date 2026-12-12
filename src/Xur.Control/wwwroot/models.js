(()=>{
 const dialog=document.querySelector('#delete-model-dialog');
 const list=document.getElementById('model-list');
 const rows=[...list.querySelectorAll('[data-model]')];
 const search=document.getElementById('model-filter'),order=document.getElementById('model-order');
 const all=document.getElementById('model-all'),movable=document.getElementById('model-movable');
 const empty=document.getElementById('no-models');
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
