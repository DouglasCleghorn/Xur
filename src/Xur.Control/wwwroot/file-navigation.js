(()=>{
 const plainClick=e=>!e.defaultPrevented&&e.button===0&&!e.ctrlKey&&!e.metaKey&&!e.shiftKey&&!e.altKey;
 window.xurFileLink=(text,href,action,cls='')=>{
  const a=document.createElement('a');
  a.textContent=text;a.href=href;a.className=cls;
  if(action)a.onclick=e=>{if(!plainClick(e))return;e.preventDefault();action(e);};
  return a;
 };
 const tabs=[...document.querySelectorAll('[data-file-tab]')];
 function select(){
  const url=new URL(location.href);
  const active=url.searchParams.get('tab')||(url.searchParams.has('user')?'workstation':'storage');
  for(const tab of tabs){
   url.searchParams.set('tab',tab.dataset.fileTab);
   tab.href=url.href;
   const on=tab.dataset.fileTab===(active==='workstation'?'workstation':'storage');
   tab.setAttribute('aria-selected',String(on));
   tab.tabIndex=on?0:-1;
   const panel=document.getElementById(tab.getAttribute('aria-controls'));
   panel.hidden=!on;
   document.getElementById(panel.id.replace('-explorer','-tools')).hidden=!on;
  }
 }
 for(const tab of tabs){
  tab.onclick=e=>{
   if(!plainClick(e))return;
   e.preventDefault();
   if(tab.href!==location.href)history.pushState(null,'',tab.href);
   select();
  };
  tab.onkeydown=e=>{
   if(e.key===' '){e.preventDefault();tab.click();return;}
   if(!['ArrowLeft','ArrowRight','Home','End'].includes(e.key))return;
   e.preventDefault();
   const index=e.key==='Home'?0:e.key==='End'?tabs.length-1:(tabs.indexOf(tab)+(e.key==='ArrowRight'?1:-1)+tabs.length)%tabs.length;
   tabs[index].click();
   tabs[index].focus();
  };
 }
 window.xurFileTabs=select;
 window.addEventListener('popstate',select);
 select();
 // An offline managed drive must never resolve to its empty parent on the
 // system disk. Nested mounts belong to their own Files location.
 window.xurFileLocation=(roots,path)=>{
  const managed=path.match(/^\/var\/mnt\/(?:xur|xur-smb)\/[^/]+/)?.[0];
  if(/^\/dev\/[^:]+:(?:\/|$)/.test(path))return null;
  return roots.filter(r=>(!managed||r.path===managed||r.path.startsWith(managed+'/'))&&
   (path===r.path||path.startsWith(r.path.replace(/\/$/,'')+'/'))).sort((a,b)=>b.path.length-a.path.length)[0];
 };
 window.xurFileNavigation=(nav,segments,up)=>{
  nav.replaceChildren();
  if(up){
   const link=window.xurFileLink('↑',up.href,up.open,'file-up');
   link.setAttribute('aria-label','↑ Up');
   link.title='Up one level';
   nav.append(link);
  }
  const path=document.createElement('div');
  path.className='file-crumbs';
  segments.forEach((segment,i)=>{
   const a=window.xurFileLink(segment.name,segment.href,segment.open);
   a.title=segment.name;
   if(i===segments.length-1)a.setAttribute('aria-current','location');
   path.append(a);
  });
  nav.append(path);
  requestAnimationFrame(()=>path.scrollLeft=path.scrollWidth);
 };
})();
