(() => {
 const targets=document.querySelectorAll('[data-linked-desktop]');
 if(!targets.length)return;
 (window.xurFetch??window.fetch)('/api/links').then(async response=>{
  if(!response.ok)return;
  const {servers}=await response.json();
  for(const target of targets){
   const [node,station]=target.dataset.linkedDesktop.split('/');
   const server=servers.find(s=>s.id===node);
   const desktop=server?.desktops.find(d=>d.id===station);
   if(server)target.textContent=server.name+' / '+(desktop?.name??'Desktop '+station);
  }
 }).catch(()=>{}); // Keep the saved target visible when discovery is offline.
})();
