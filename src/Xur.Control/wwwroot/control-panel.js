(()=>{
 const dialog=document.querySelector('#home-reboot-dialog');if(!dialog)return;
 document.querySelector('#home-reboot').addEventListener('click',()=>dialog.showModal());
 document.querySelector('#home-reboot-cancel').addEventListener('click',()=>dialog.close());

 const launcher=document.querySelector('#home-unsloth');
 const state=document.querySelector('#home-unsloth-state');
 window.xurLive?.watch('unsloth',(studio,failed)=>{
  const running=!failed&&studio?.running;
  const url=running&&studio.ready&&studio.url;
  launcher.hidden=!running;
  launcher.href=url||'/unsloth';
  launcher.target=url?'_blank':'_self';
  state.textContent=url?'Running':studio?.needsPassword?'Setup required':'Not ready';
 });
})();
