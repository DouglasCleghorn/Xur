(()=>{
 const script=document.querySelector('script[src="/profile-progress.js"]');if(!script)return;
 window.xurLive?.watch('profile',(op,failed)=>{
  if(!failed&&(!op||op.id!==script.dataset.operation||op.stage!==script.dataset.stage||String(op.completed)!==script.dataset.completed))location.reload();
 });
})();
