(()=>{
 const bar=document.querySelector('.storage-tabs');
 const links=[...bar.querySelectorAll('[data-storage-tab]')];
 // The tabs include server-rendered tools. Keep native links and activate with Enter or Space.
 bar.addEventListener('keydown',event=>{
  const index=links.indexOf(event.target);
  if(index<0||event.ctrlKey||event.altKey||event.metaKey||event.shiftKey)return;
  if(event.key===' '){event.preventDefault();event.target.click();return;}
  const next={ArrowRight:index+1,ArrowLeft:index-1,Home:0,End:links.length-1}[event.key];
  if(next===undefined)return;
  event.preventDefault();
  links[(next+links.length)%links.length].focus();
 });

 // These views share one snapshot and one move form. Swapping them keeps drafts and filters intact.
 const panels=[...document.querySelectorAll('[data-storage-panel]')];
 if(!panels.length)return;
 const tabs=links.filter(link=>link.pathname==='/storage');
 const refresh=document.querySelector('.storage-heading form');
 const legacy=new Map([['#data-storage','move'],['#storage-defaults','defaults'],['#storage-devices','disks'],['#trim-heading','trim']]);
 function display(){
  const query=new URLSearchParams(location.search);
  const view=legacy.get(location.hash)??(query.get('trimStarted')==='true'||query.get('trimError')==='true'?'trim':query.get('view'));
  const current=tabs.find(link=>link.dataset.storageTab===view)??tabs[0];
  const active=current.dataset.storageTab;
  for(const link of tabs){
   if(link===current)link.setAttribute('aria-current','page');
   else link.removeAttribute('aria-current');
  }
  for(const panel of panels)panel.hidden=!panel.dataset.storagePanel.split(' ').includes(active);
  refresh.action='/storage/refresh'+current.search;
  document.title=(active==='overview'?'':current.textContent.trim()+' · ')+'Storage manager · Xur';
 }
 for(const link of [...tabs,...document.querySelectorAll('[data-drive-filter]')]){
  link.addEventListener('click',event=>{
   if(event.defaultPrevented||event.button!==0||event.ctrlKey||event.metaKey||event.shiftKey||event.altKey)return;
   event.preventDefault();
   if(location.href!==link.href)history.pushState(null,'',link.href);
   display();
   if(link.hasAttribute('data-drive-filter')){
    const filter=document.getElementById('move-filter');
    document.querySelector('[data-move-scope="all"]').click();
    document.getElementById('move-search').value='';
    filter.value=link.dataset.driveFilter;
    filter.dispatchEvent(new Event('change'));
    filter.focus();
   }
  });
 }
 window.addEventListener('popstate',display);
 window.addEventListener('hashchange',display);
 display();
})();
