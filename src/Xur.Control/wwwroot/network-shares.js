(()=>{
 const panel=document.querySelector('#network-shares');if(!panel)return;
 const message=panel.querySelector('#network-share-message'),token=panel.querySelector('[name=__RequestVerificationToken]').value;
 let busy=panel.dataset.busy==='true';
 const tabs=[...panel.querySelectorAll('[data-share-tab]')];
 function showTab(){
  const active=new URLSearchParams(location.search).get('view')==='hosted'?'hosted':'connections';
  for(const tab of tabs){
   if(active===tab.dataset.shareTab){
    tab.setAttribute('aria-current','page');
    document.getElementById('shares-refresh').href=tab.href;
   }else tab.removeAttribute('aria-current');
  }
  for(const section of panel.querySelectorAll('[data-share-panel]'))section.hidden=section.dataset.sharePanel!==active;
 }
 for(const tab of tabs)tab.onclick=event=>{
  if(event.button!==0||event.ctrlKey||event.metaKey||event.shiftKey||event.altKey)return;
  event.preventDefault();
  if(location.href!==tab.href)history.pushState(null,'',tab.href);
  showTab();
 };
 window.addEventListener('popstate',showTab);
 showTab();
 for(const button of panel.querySelectorAll('[data-compose]')){
  const form=document.getElementById(button.getAttribute('aria-controls'));
  button.onclick=()=>{
   form.hidden=!form.hidden;
   button.setAttribute('aria-expanded',String(!form.hidden));
   if(!form.hidden)form.elements.namedItem('name').focus();
   else form.elements.password.value='';
  };
 }
 for(const button of panel.querySelectorAll('.copy-share'))button.onclick=async()=>{
  const address=button.parentElement.querySelector('input');
  try{await navigator.clipboard.writeText(address.value);message.textContent='Connection address copied.';}
  catch{address.select();message.textContent='Copy the selected connection address.';}
 };
 function remove(button,path,body){
  const dialog=panel.querySelector('#share-removal');
  const name=button.closest('article').querySelector('h3').textContent;
  dialog.querySelector('h2').textContent='Remove '+name+'?';
  dialog.returnValue='';
  dialog.onclose=()=>{if(dialog.returnValue==='remove')act(path,body);};
  dialog.showModal();
 }
 async function api(path,body){
  const response=await (window.xurFetch??window.fetch)('/api/storage/network'+path,{method:'POST',headers:{'Content-Type':'application/json',RequestVerificationToken:token},body:JSON.stringify(body)});
  const result=await response.json().catch(()=>({}));if(!response.ok)throw Error(result.error||'The operation failed. Refresh to check its status.');return result;
 }
 async function act(path,body,reload=true){
  if(busy)return;busy=true;panel.setAttribute('aria-busy','true');message.textContent='Working…';
  try{await api(path,body);message.textContent=path==='/connections/action'&&body.action==='test'?'SMB login and filesystem access verified.':'Saved.';if(reload)location.reload();}
  catch(error){message.textContent=error.message;message.scrollIntoView({block:'nearest'});}
  finally{busy=false;panel.removeAttribute('aria-busy');}
 }
 function details(form){const value=Object.fromEntries(new FormData(form));for(const name of ['uid','gid'])if(name in value)value[name]=Number(value[name]);for(const name of ['readOnly','encrypt'])if(form.elements[name])value[name]=form.elements[name].checked;if(form.elements.allowedClients)value.allowedClients=form.elements.allowedClients.value.split(/[\s,]+/).filter(Boolean);return value;}
 for(const [id,path] of [['smb-connection-form','/connections'],['smb-host-form','/hosted']]){
  const form=panel.querySelector('#'+id);form.addEventListener('submit',event=>{event.preventDefault();const body=details(form);act(path,body).finally(()=>{form.elements.password.value='';});});
 }
 for(const form of panel.querySelectorAll('.smb-access-form'))form.addEventListener('submit',event=>{event.preventDefault();act('/hosted/access',{id:form.dataset.share,allowedClients:details(form).allowedClients});});
 const server=panel.querySelector('#smb-server-form');
 server.addEventListener('submit',event=>{event.preventDefault();act('/server',{address:server.elements.address.value,enabled:true});});
 panel.querySelector('#smb-stop').addEventListener('click',()=>act('/server',{address:server.elements.address.value,enabled:false}));
 panel.querySelector('#smb-runtime').addEventListener('click',()=>act('/runtime',{}));
 for(const button of panel.querySelectorAll('[data-connection]'))button.addEventListener('click',()=>{
  const body={id:button.dataset.connection,action:button.dataset.action};
  if(body.action==='remove')remove(button,'/connections/action',body);
  else act('/connections/action',body,body.action!=='test');
 });
 for(const button of panel.querySelectorAll('[data-remove-share]'))button.addEventListener('click',()=>remove(button,'/hosted/remove',{id:button.dataset.removeShare,action:'remove'}));
 if(panel.dataset.busy==='true')window.xurLive?.watch('shares',data=>{if(data&&!data.busy)location.reload();});
})();
