(()=>{
 const form=document.querySelector('#link-invite');
 if(!form)return;
 const box=document.querySelector('#link-code'),message=box.querySelector('p'),line=box.querySelector('.link-copy');
 const code=line.querySelector('input'),copy=line.querySelector('button'),create=form.querySelector('button');
 let expiry;
 function clear(){
  clearTimeout(expiry);code.value='';line.hidden=true;box.hidden=true;form.hidden=false;
 }
 window.addEventListener('pagehide',clear);
 form.addEventListener('submit',async event=>{
  event.preventDefault();clear();create.disabled=true;
  try{
   const response=await (window.xurFetch??window.fetch)(form.action,{method:'POST',body:new FormData(form)});
   const data=await response.json();
   if(!response.ok||!data.invitation)throw Error();
   code.value=data.invitation;line.hidden=false;form.hidden=true;
   message.textContent='On the other server, open Links and choose Use invitation. Paste this privately within 10 minutes. A new invitation replaces this one.';
   expiry=setTimeout(()=>{clear();message.textContent='Invitation expired. Create a new one to link a server.';box.hidden=false;},600000);
   box.hidden=false;code.focus();code.select();
  }catch{message.textContent='Could not create an invitation. Refresh Links and check the address.';box.hidden=false;}
  finally{create.disabled=false;}
 });
 copy.addEventListener('click',async()=>{
  try{await navigator.clipboard.writeText(code.value);message.textContent='Invitation copied. Paste it in Links on the other server within 10 minutes of creation.';}
  catch{code.focus();code.select();message.textContent='Copy the selected invitation and paste it in Links on the other server.';}
 });
})();

(()=>{
 const pager=document.querySelector('.link-pager');
 if(!pager)return;
 const pages=document.querySelectorAll('.link-diagram');
 const [previous,next]=pager.querySelectorAll('button');
 let index=0;
 function show(page){
  index=page;
  pages.forEach((group,i)=>group.hidden=i!==page);
  pager.querySelector('span').textContent=`Page ${page+1} of ${pages.length}`;
  previous.disabled=page===0;
  next.disabled=page===pages.length-1;
 }
 previous.addEventListener('click',()=>show(index-1));
 next.addEventListener('click',()=>show(index+1));
 show(0);
 pager.hidden=false;
})();
