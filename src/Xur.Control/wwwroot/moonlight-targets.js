(() => {
 const targets=document.querySelectorAll('[data-cluster-desktop]');
 if(!targets.length)return;
 (window.xurFetch??window.fetch)('/api/cluster').then(async response=>{
  if(!response.ok)return;
  const {servers}=await response.json();
  for(const target of targets){
   const [node,station]=target.dataset.clusterDesktop.split('/');
   const server=servers.find(s=>s.id===node);
   const desktop=server?.desktops.find(d=>d.id===station);
   if(server)target.textContent=server.name+' / '+(desktop?.name??'Desktop '+station);
  }
 }).catch(()=>{}); // Keep the saved target visible when discovery is offline.
})();
