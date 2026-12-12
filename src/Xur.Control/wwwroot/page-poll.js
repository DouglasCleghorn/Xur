(()=>{
 for(const script of document.querySelectorAll('script[src="/page-poll.js"]')){
  window.xurLive?.watch(script.dataset.path.split('/').pop(),state=>{
   if(state&&state.version!==script.dataset.version)window.xurLive.reloadWhenIdle();
  });
 }
})();
