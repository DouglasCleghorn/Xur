// Files and Models can both open the same move review, even on a cold inventory scan.
window.xurStorageInventory=async function(receive){
 async function read(pending=false){
  let usage;
  try{
   const response=await (window.xurFetch??window.fetch)('/api/storage/usage');
   if(!response.ok)return;
   usage=await response.json();
  }catch{return;} // The browser and library still work without a snapshot.
  if(!usage||usage.ok===false)return;
  if(usage.scanning){
   setTimeout(()=>read(true),4000);
   if(pending)return;
  }
  const items=new Map();
  for(const item of usage.inventory?.items||[]){
   for(const path of item.paths)items.set(path,item);
  }
  receive(usage,items);
 }
 await read();
};
window.xurStorageMoveUrl=item=>item?'/storage?view=move#item-'+encodeURIComponent(item.id):null;
