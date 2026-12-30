(()=>{
 const form=document.querySelector('#cluster-invite');
 if(!form)return;
 const box=document.querySelector('.cluster-code'),message=box.querySelector('p'),line=box.querySelector('.cluster-line');
 const code=line.querySelector('input'),copy=line.querySelector('button'),create=form.querySelector('button');
 let expiry;
 function clear(){clearTimeout(expiry);code.value='';line.hidden=true;box.hidden=true;}
 window.addEventListener('pagehide',clear);
 form.addEventListener('submit',async event=>{
  event.preventDefault();clear();create.disabled=true;
  try{
   const response=await (window.xurFetch??window.fetch)(form.action,{method:'POST',body:new FormData(form)});
   const data=await response.json();
   if(!response.ok||!data.invitation)throw Error();
   code.value=data.invitation;line.hidden=false;
   message.textContent='Paste this on a server you own within 10 minutes. Creating another invitation replaces this one.';
   expiry=setTimeout(()=>{clear();message.textContent='Invitation expired. Create another to add a server.';box.hidden=false;},600000);
   box.hidden=false;code.focus();code.select();
  }catch{message.textContent='Could not create an invitation. Refresh Cluster and try again.';box.hidden=false;}
  finally{create.disabled=false;}
 });
 copy.addEventListener('click',async()=>{
  try{await navigator.clipboard.writeText(code.value);message.textContent='Invitation copied. Paste it on the other server within 10 minutes of creation.';}
  catch{code.focus();code.select();message.textContent='Copy the selected invitation and paste it on the other server.';}
 });
})();
