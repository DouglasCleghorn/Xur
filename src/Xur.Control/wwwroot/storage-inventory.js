// Files and Models can both open the same move review, even on a cold inventory scan.
window.xurStorageInventory=async function(receive){
 let stop;
 async function read(usage,pending=false){
  if(!pending)try{
   const response=await (window.xurFetch??window.fetch)('/api/storage/usage');
   if(!response.ok)return;
   usage=await response.json();
  }catch{return;} // The browser and library still work without a snapshot.
  if(!usage||usage.ok===false)return;
  if(usage.scanning){
   stop??=window.xurLive?.watch('storage',data=>read(data,true));
   if(pending)return;
  }
  if(!usage.scanning)stop?.();
  const items=new Map();
  for(const item of usage.inventory?.items||[]){
   for(const path of item.paths)items.set(path,item);
  }
  receive(usage,items);
 }
 await read();
};
window.xurStorageMoveUrl=item=>item?'/storage?view=move#item-'+encodeURIComponent(item.id):null;
