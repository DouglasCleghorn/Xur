// Shared by Storage manager and the model download location dialog.
window.xurStorageInterruption=confirm=>{
 const find=id=>document.getElementById(id);
 const panel=find('move-interruption'),restart=find('move-restart');
 let plan=null;
 function update(){
  confirm.disabled=!plan||(!panel.hidden&&!restart.checked);
 }
 function show(next){
  plan=next;
  restart.checked=false;
  restart.disabled=false;
  const services=plan?.services??[];
  const active=services.filter(s=>!s.failed).map(s=>s.name);
  const failed=services.filter(s=>s.failed).map(s=>s.name);
  panel.hidden=!plan?.profile&&!services.length;
  const workloads=plan?.workloads?.length?' ('+plan.workloads.join(', ')+')':'';
  find('review-profile').textContent=plan?.profile?'Xur will unload and reload “'+plan.profile+'”'+workloads+'.':'';
  find('review-services').textContent=active.length?active.join(', ')+' will be offline.':'';
  find('review-failed').textContent=failed.length?'Xur will leave '+failed.join(', ')+' stopped after an earlier failure.':'';
  find('move-restart-label').textContent=plan?.profile||active.length?
   'Stop these workloads and restart them after the move':'Continue with failed services stopped';
  update();
 }
 function approval(){
  if(!plan||(!panel.hidden&&!restart.checked))return null;
  const value={request:plan.request,digest:plan.digest,stopAndRestart:!panel.hidden&&restart.checked};
  plan=null;
  restart.disabled=confirm.disabled=true;
  return value;
 }
 restart.addEventListener('change',update);
 return {show,approval};
};
