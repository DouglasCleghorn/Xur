// Shared by Storage manager and the model download location dialog.
window.xurStorageInterruption=confirm=>{
 const find=id=>document.getElementById(id);
 const panel=find('move-interruption'),restart=find('move-restart');
 const protection=find('move-protection'),protect=find('move-protect');
 let plan=null;
 function approved(){
  return plan&&(panel.hidden||restart.checked)&&(!plan.estimate?.protection||protect?.checked);
 }
 function update(){
  confirm.disabled=!approved();
 }
 function show(next){
  plan=next;
  restart.checked=false;
  restart.disabled=false;
  if(protection){
   const change=plan?.estimate?.protection;
   protection.hidden=!change;
   protect.checked=false;
   protect.disabled=!change;
   find('protection-path').textContent=change?.path??'';
   find('protection-mode').textContent=change?'Drive root permissions '+change.currentMode+' → '+change.protectedMode+' (sticky bit)':'';
  }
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
  if(!approved())return null;
  const value={request:plan.request,digest:plan.digest,stopAndRestart:!panel.hidden&&restart.checked};
  if(plan.estimate?.protection)value.protectDrive=true;
  plan=null;
  if(protect)protect.disabled=true;
  restart.disabled=confirm.disabled=true;
  return value;
 }
 restart.addEventListener('change',update);
 protect?.addEventListener('change',update);
 return {show,approval};
};
