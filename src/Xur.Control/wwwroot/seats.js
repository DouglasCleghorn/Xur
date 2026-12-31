(() => {
 const form=document.querySelector('.seat-form');
 if(!form)return;
 const conflicts=JSON.parse(form.dataset.conflicts),message=form.querySelector('.seat-error'),save=form.querySelector('button');
 const gpu=form.elements.gpu,detail=form.querySelector('.seat-display-detail');
 function describeDisplay(){
  detail.textContent=gpu.value?gpu.selectedOptions[0].textContent:'';
  detail.hidden=!detail.textContent;
 }
 describeDisplay();
 gpu.addEventListener('change',describeDisplay);
 function show(text){
  message.textContent=text;
  message.hidden=!text;
 }
 function check(){
  const fields=[gpu,...form.querySelectorAll('input[type=checkbox]:checked')];
  const conflict=fields.find(control=>Object.hasOwn(conflicts,control.value));
  const resource=conflict===gpu?'This GPU':conflict?.dataset.deviceName||'This device';
  show(conflict?resource+' is already assigned to '+conflicts[conflict.value]+'. Choose another '+(conflict===gpu?'GPU':'device')+'.':'');
  return conflict;
 }
 form.addEventListener('change',event=>{
  if(event.target.matches('select,input[type=checkbox]'))check();
 });
 form.addEventListener('submit',async event=>{
  event.preventDefault();
  const conflict=check();
  if(conflict){conflict.focus();return;}
  if(save.disabled)return;
  save.disabled=true;
  try{
   const response=await (window.xurFetch??window.fetch)(form.action,{method:'POST',body:new FormData(form),headers:{Accept:'application/json'}});
   const data=await response.json();
   if(!response.ok){show(data.error||'Could not save this seat. Check the selected devices.');message.focus();return;}
   location.assign('/seats?saved='+encodeURIComponent(data.id));
  }catch{show('Could not confirm the save. Check the connection and try again.');message.focus();}
  finally{save.disabled=false;}
 });
})();
