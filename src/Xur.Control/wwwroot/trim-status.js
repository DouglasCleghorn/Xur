(()=>{
 const stop=window.xurLive?.watch('trim',state=>{
  if(!state||state.busy)return;
  stop();
  window.xurLive.reloadWhenIdle(()=>document.querySelector('#data-storage[data-moving="true"],#data-storage[data-editing="true"]'));
 });
})();
