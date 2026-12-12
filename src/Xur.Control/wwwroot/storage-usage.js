(()=>{
 const script=document.querySelector('script[src="/storage-usage.js"]');
 const overview=document.querySelector('.storage-overview');
 if(overview){
  const list=overview.querySelector('.drive-list'),strip=overview.querySelector('.capacity-strip');
  const rows=[...overview.querySelectorAll('.drive-rail')];
  const scale=overview.querySelector('.drive-scale');
  const shares=overview.querySelector('.overview-shares'),shareList=shares?.querySelector('.overview-share-list');
  const shareRows=[...overview.querySelectorAll('.overview-share')];
  const views=[...overview.querySelectorAll('[data-view]')];
  const sort=document.getElementById('drive-sort');
  const segments=new Map([...overview.querySelectorAll('.drive-segment')].map(link=>[link.dataset.color,link]));
  function view(mode){
   const folders=mode==='folders';
   for(const button of views)button.setAttribute('aria-pressed',String(button.dataset.view===mode));
   document.getElementById('drive-rows').hidden=folders;
   document.getElementById('drive-categories').hidden=!folders;
   sort.parentElement.hidden=folders;
   const entries=[...rows,...shareRows];
   for(const row of entries)row.hidden=mode==='low'&&!row.classList.contains('drive-low');
   if(scale)scale.hidden=!rows.some(r=>!r.hidden);
   if(shares)shares.hidden=!shareRows.some(r=>!r.hidden);
   document.getElementById('no-low-drives').hidden=mode!=='low'||entries.length===0||entries.some(r=>!r.hidden);
  }
  for(const button of views)button.addEventListener('click',()=>view(button.dataset.view));
  sort.addEventListener('change',()=>{
   const key=sort.value;
   const compare=(a,b)=>(key==='name'?0:parseFloat(b.dataset[key]??'-1')-parseFloat(a.dataset[key]??'-1'))||a.dataset.name.localeCompare(b.dataset.name);
   for(const row of shareRows.sort(compare))shareList.append(row);
   for(const row of rows.sort(compare)){
    list.append(row);
    const segment=segments.get(row.dataset.color);
    if(segment)strip.insertBefore(segment,strip.querySelector('.reserved-space'));
   }
  });
  for(const row of rows){
   const segment=segments.get(row.dataset.color);
   if(!segment)continue;
   function highlight(active){
    row.classList.toggle('linked',active);
    segment.classList.toggle('linked',active);
   }
   for(const element of [row,segment]){
    element.addEventListener('mouseenter',()=>highlight(true));
    element.addEventListener('mouseleave',()=>highlight(false));
    element.addEventListener('focusin',()=>highlight(true));
    element.addEventListener('focusout',()=>highlight(false));
   }
   segment.addEventListener('click',event=>{
    event.preventDefault();
    view('all');
    row.querySelector('.drive-title a').focus({preventScroll:true});
    row.scrollIntoView({block:'nearest'});
   });
  }
  function folderLink(){
   if(location.hash==='#folder-usage'||location.hash==='#persistent-volumes')view('folders');
  }
  window.addEventListener('hashchange',folderLink);
  folderLink();
 }

 const diskSearch=document.getElementById('disk-search');
 if(diskSearch){
  const filters=[...document.querySelectorAll('[data-mount-filter]')];
  const rows=[...document.querySelectorAll('#disk-rows tr')];
  const empty=document.getElementById('disk-empty');
  let scope='all';
  function filter(){
   const query=diskSearch.value.trim().toLowerCase();
   for(const control of filters)control.setAttribute('aria-pressed',String(control.dataset.mountFilter===scope));
   for(const row of rows){
    row.hidden=(scope!=='all'&&scope!==row.dataset.mount)||!row.textContent.toLowerCase().includes(query);
   }
   if(empty)empty.hidden=rows.some(row=>!row.hidden);
  }
  for(const control of filters)control.onclick=()=>{scope=control.dataset.mountFilter;filter();};
  diskSearch.oninput=filter;
  if(empty)empty.querySelector('button').onclick=()=>{diskSearch.value='';scope='all';filter();diskSearch.focus();};
 }
 const moving=()=>!!diskSearch?.value||document.querySelector('[data-mount-filter]:not([data-mount-filter="all"])[aria-pressed=true]')||!!document.querySelector('#data-storage[data-moving="true"],#data-storage[data-editing="true"],details[open]:not([hidden] *)');
 let previous,refreshPending=false;
 function receive(data){
  if(!data||refreshPending)return;
  const state=JSON.stringify(data);
  if((previous!==undefined&&previous!==state)||(script?.dataset.scanning==='true'&&!data.scanning)){
   refreshPending=true;
   if(window.xurLive)window.xurLive.reloadWhenIdle(moving);
   else if(!moving())location.reload();
  }
  previous=state;
 }
 if(window.xurLive)window.xurLive.watch('storage',receive);
 else (window.xurFetch??window.fetch)('/api/storage/usage').then(r=>r.ok?r.json():null).then(receive).catch(()=>{});
})();
