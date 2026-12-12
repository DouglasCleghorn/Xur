window.xurLive?.watch('trim',state=>{
 if(state&&!state.busy&&!document.querySelector('#data-storage[data-moving="true"],#data-storage[data-editing="true"]'))
  location.reload();
});
