(()=>{
 const icons={folder:'M3 19V5a1 1 0 0 1 1-1h6l2 3h8a1 1 0 0 1 1 1v11a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1ZM3 10h18',file:'M6 3h8l4 4v14H6z M14 3v5h4',zip:'M6 3h12v18H6z M11 3v3h2v3h-2v3h2v4h-2v3',link:'M9 15l6-6 M8 12l-2 2a4 4 0 005 5l3-3 M16 12l2-2a4 4 0 00-5-5l-3 3',mount:'M2 14 5 4h14l3 10M2 14h20v6H2z M6 17h1m3 0h1',lock:'M5 10h14v11H5zM8 10V7a4 4 0 0 1 8 0v3',info:'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0M12 11v6m0-10v.5',download:'M12 3v12 M7 10l5 5 5-5 M4 16v5h16v-5',copy:'M9 8h11v13H9z M15 8V3H4v13h5',transfer:'M3 7h17l-4-4m4 4-4 4 M21 17H4l4 4m-4-4 4-4',move:'M4 17v3h3L20 7l-3-3z M14 7l3 3',delete:'M3 6h18 M9 6V3h6v3 M6 6l1 15h10l1-15 M10 10v7 M14 10v7',refresh:'M20 7v5h-5 M4 17v-5h5 M5 8a7 7 0 0112-3l3 7 M4 12l3 7a7 7 0 0012-3',more:'M4 12h1 M11 12h1 M18 12h1'};
 function icon(name){const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');svg.setAttribute('viewBox','0 0 24 24');svg.setAttribute('fill','none');svg.setAttribute('stroke','currentColor');svg.setAttribute('stroke-width','1.7');svg.setAttribute('stroke-linecap','round');svg.setAttribute('stroke-linejoin','round');svg.setAttribute('aria-hidden','true');svg.classList.add('file-icon');if(name==='folder')svg.classList.add('folder-icon');const p=document.createElementNS(svg.namespaceURI,'path');p.setAttribute('d',icons[name==='root'?'mount':name]||icons.file);svg.append(p);return svg;}
 function element(tag,text,cls){const e=document.createElement(tag);if(text)e.textContent=text;if(cls)e.className=cls;return e;}
 function button(text,action,cls='quiet'){const b=element('button',text,cls);b.type='button';b.onclick=action;return b;}
 const size=n=>n==null?'Not measured':n<1024?n+' B':n<1048576?(n/1024).toFixed(1)+' KiB':n<1073741824?(n/1048576).toFixed(1)+' MiB':n<2**40?Number((n/2**30).toFixed(2))+' GiB':Number((n/2**40).toFixed(2))+' TiB';
 async function get(url,options={}){const r=await (window.xurFetch??fetch)(url,options);const data=await r.json();if(!r.ok||data.ok===false)throw Error(data.error||'Request failed.');return data;}
 async function copy(value){if(navigator.clipboard?.writeText)return navigator.clipboard.writeText(value);const input=element('textarea');input.value=value;input.style.position='fixed';input.style.opacity='0';document.body.append(input);input.select();const ok=document.execCommand('copy');input.remove();if(!ok)throw Error('Clipboard unavailable in this browser.');}
 window.xurFilesGrid=async function(storage){
  const prefix=storage?'usage':'file',root=document.querySelector(storage?'#usage-explorer':'#file-explorer');if(!root)return;
  const host=root.querySelector('#'+prefix+'-list'),status=root.querySelector('#'+prefix+'-status'),search=document.getElementById(prefix+'-filter'),nav=root.querySelector(storage?'#usage-path':'#file-breadcrumbs'),user=root.querySelector('#file-user');
  const total=root.querySelector('#usage-total');
  let find;let roots=[],selected=null,path='',version=0,rows=[],request,sizeTimer,sizeBusy=false,menu=null,truncated=false,folderSize=null,refreshSizes=false;
  const endpoint=storage?'/api/storage/files':'/api/files';
  const url=(action,target=path,extra={},location=selected)=>endpoint+'/'+action+'?'+new URLSearchParams({[storage?'id':'user']:location?.[storage?'id':'username']||'',path:target,...extra});
  function folderUrl(location,folder){const u=new URL(window.location.href);u.searchParams.set('tab',storage?'storage':'workstation');for(const key of storage?['mount','folder','location']:['user','path'])u.searchParams.delete(key);if(location){u.searchParams.set(storage?'mount':'user',location[storage?'id':'username']);u.searchParams.set(storage?'folder':'path',folder);}return u.href;}
  const folderLink=(name,location,folder,cls)=>window.xurFileLink(name,folderUrl(location,folder),e=>open(location,folder,true,false,e.detail===0),cls);
  const target=row=>path?path+'/'+row.name:row.name;
  const absolute=relative=>(selected?.[storage?'path':'home']||'/home/'+selected?.username).replace(/\/$/,'')+(relative?'/'+relative:'')||'/';
  const atMounts=()=>storage&&!selected;
  const controls=document.getElementById(prefix+'-tools');
  const clear=controls.querySelector('#'+prefix+'-clear');
  const colors=new Map();
  let managed=new Map(),canMove=false;
  const source=m=>m.source.split('[')[0];
  // Managed CIFS mount paths end in the saved share ID. Match StorageDrive.ShareColorStyle.
  const shareSuffix=m=>m?.type==='cifs'&&m.path.match(/^\/var\/mnt\/xur-smb\/smb-[a-f0-9]{24}([a-f0-9]{8})$/)?.[1];
  function driveColor(m){
   const share=shareSuffix(m);
   if(share)return 'var(--drive-'+(parseInt(share,16)%12)+')';
   return m&&colors.has(source(m))?'var(--drive-'+(colors.get(source(m))%12)+')':'var(--accent)';
  }
  const freeSpace=mount=>mount?.usageAvailable===false?null:mount?.available;
  const freeLabel=mount=>freeSpace(mount)==null?'Free space unavailable':size(mount.available)+' free';
  const lowSpace=mount=>freeSpace(mount)!=null&&mount.available<mount.bytes/10;
  const kind=d=>({root:'Mount point',folder:'Folder',file:/\.zip$/i.test(d.name)?'ZIP archive':'File',link:'Link',mount:'Nested mount',special:'Special file'})[d.kind]||d.kind;
  const fullPath=row=>row.mount?.path??absolute(target(row));
  const moveUrl=row=>storage&&canMove&&window.xurStorageMoveUrl(managed.get(fullPath(row)));
  const measured=d=>d.error?'Unavailable':d.bytes==null?(d.scanning?'Scanning…':'Not measured'):(d.partial?'≥ ':'')+size(d.bytes)+(d.scanning?' …':'');
  const annotation=d=>d.error||(d.partial?'Incomplete allocated size. ':'')+(d.capturedAt?'Measured '+new Date(d.capturedAt).toLocaleString():storage||d.kind==='folder'?'Allocated disk space':'File length');
  const compact=()=>host.clientWidth<610;
  const rowHeight=()=>atMounts()?64:compact()?56:48;
  let largest=0,layout;
  function fitHeight(){
   const count=grid.getDisplayedRowCount();
   host.style.setProperty('--list-height',Math.max(156,42+rowHeight()*count)+'px');
  }
  function report(){
   if(find)find.hidden=!truncated;
   clear.hidden=!search.value&&!grid.isColumnFilterPresent();
   if(request)return;
   const count=grid.getDisplayedRowCount();
   status.textContent=(count===rows.length?count:count+' of '+rows.length)+(rows.length===1?' item':' items')+
    (truncated?' · Showing the first 500 entries. Larger items may be missing.':'');
   fitHeight();
  }
  function reportTotal(){
   if(!total)return;
   total.textContent=selected?'Allocated in this folder: '+(folderSize?measured(folderSize):'Scanning…')+
    (folderSize?.partial?' · Incomplete scan':'')+(folderSize?.error?' · '+folderSize.error:''):'';
  }
  function updateSizes(){
   largest=Math.max(0,...rows.map(d=>d.bytes??0));
   grid.refreshClientSideRowModel('sort');
   grid.refreshCells({columns:['bytes','usage'],force:true});
   reportTotal();
  }
  const up=(focus=false)=>{if(selected&&(path||storage))open(path?selected:null,path.split('/').slice(0,-1).join('/'),true,false,focus);};
  function nameCell({data:d}){
   const mount=d.kind==='root',folder=d.kind==='folder';
   const wrap=element('div',null,'file-cell'),text=element('div',null,'file-entry');
   const glyph=icon(d.kind==='file'&&/\.zip$/i.test(d.name)?'zip':d.kind);
   if(mount)glyph.style.color=driveColor(d.mount);
   const entry=mount||folder?folderLink(d.name,mount?d.mount:selected,mount?'':target(d),'file-label file-open'):button(d.name,()=>details(d),'file-label file-info');
   entry.title=mount?d.details:d.name;
   if(!folder&&!mount)entry.setAttribute('aria-haspopup','dialog');
   text.append(entry);
   if(mount){
    const sub=element('span',null,'file-subtitle');
    if(d.mount.readOnly){const lock=icon('lock');lock.setAttribute('aria-label','Read only');lock.removeAttribute('aria-hidden');sub.append(lock);}
    sub.append(element('span',source(d.mount)+(d.shared.length?' · Shared':'')));
    sub.title=d.details;
    text.append(sub);
   }else if(compact()&&!storage){
    text.append(element('span',kind(d)+(d.modified?' · '+new Date(d.modified*1000).toLocaleDateString():''),'file-subtitle'));
   }
   const href=moveUrl(d);
   if(href){
    const link=window.xurFileLink('Change drive',href,null,'file-transfer');
    link.prepend(icon('transfer'));
    link.setAttribute('aria-label','Change drive for '+d.name);
    link.title='Show in Move files to review drives and saved profiles';
    text.classList.add('file-managed');
    text.append(link);
   }
   wrap.append(glyph,text);
   return wrap;
  }
  function usageBar(d){
   const bar=element('div',null,'file-usage-bar');
   if(d.bytes!=null&&!d.error){
    const fill=element('span');
    fill.style.width=(largest>0?100*d.bytes/largest:0)+'%';
    fill.style.backgroundColor=driveColor(d.mount||selected);
    bar.append(fill);
    bar.title=measured(d)+' · relative to the largest listed item';
   }else bar.title=measured(d);
   bar.setAttribute('aria-label',bar.title);
   return bar;
  }
  function sizeCell({data:d}){
   const wrap=element('div',null,'file-measure');
   const label=d.bytes==null&&['link','special','mount'].includes(d.kind)?'—':measured(d);
   wrap.append(element('span',label,d.bytes==null?'file-unknown':''));
   wrap.title=annotation(d);
   if(storage&&compact()&&d.bytes!=null)wrap.append(usageBar(d));
   if(d.mount&&host.clientWidth<740){
    const free=element('span',freeLabel(d.mount),'file-subtitle');
    free.classList.toggle('file-low',lowSpace(d.mount));
    wrap.append(free);
   }
   return wrap;
  }
  const compareSize=(a,b,nodeA,nodeB,descending)=>a==null&&b==null?0:a==null?(descending?-1:1):b==null?(descending?1:-1):a-b;
  const number={filter:'agNumberColumnFilter',comparator:compareSize,cellClass:'file-number',headerClass:'file-number-heading',valueFormatter:p=>size(p.value)};
  const grid=agGrid.createGrid(host,{
   theme:agGrid.themeQuartz.withParams({backgroundColor:'#15181d',foregroundColor:'#edf1f7',headerBackgroundColor:'#15181d',headerTextColor:'#b0bac8',borderColor:'#373f4b',accentColor:'#99c5ff',rowHoverColor:'#20252d',fontFamily:'IBM Plex Sans, sans-serif',fontSize:14,colorScheme:'dark',spacing:6}),
   rowData:[],getRowId:p=>p.data.name,defaultColDef:{sortable:true,filter:true,resizable:true,suppressMovable:true},
   getRowHeight:rowHeight,headerHeight:40,animateRows:false,includeHiddenColumnsInQuickFilter:true,
   overlayNoRowsTemplate:'<span>No items in this location</span>',overlayNoMatchingRowsTemplate:'<span>No matching items</span>',
   columnDefs:[
    {field:'name',headerName:'Name',flex:1.35,minWidth:110,sort:storage?null:'asc',
     suppressKeyboardEvent:p=>p.event.key==='Enter'&&!!p.event.target.closest('a'),
     getQuickFilterText:p=>p.data.name+' '+(p.data.details||''),cellRenderer:nameCell},
    {field:'kind',headerName:'Type',width:138,hide:storage,valueFormatter:p=>kind(p.data),getQuickFilterText:p=>kind(p.data)},
    {colId:'usage',headerName:'Relative usage',flex:1.65,minWidth:134,hide:!storage,sortable:false,filter:false,cellRenderer:p=>usageBar(p.data)},
    {...number,field:'bytes',headerName:storage?'Disk usage':'Size',width:148,sort:storage?'desc':null,cellRenderer:sizeCell,
     getQuickFilterText:p=>String(p.value??'')+' '+size(p.value),tooltipValueGetter:p=>annotation(p.data)},
    {...number,colId:'capacity',headerName:'Capacity',width:132,hide:!storage,valueGetter:p=>p.data.mount?.bytes},
    {...number,colId:'free',headerName:'Free',width:116,hide:!storage,valueGetter:p=>freeSpace(p.data.mount),
     cellClassRules:{'file-low':p=>p.data.mount&&lowSpace(p.data.mount)}},
    {field:'modified',headerName:'Modified',filter:'agDateColumnFilter',width:208,hide:storage,
     valueGetter:p=>p.data.modified?new Date(p.data.modified*1000):null,valueFormatter:p=>p.value?.toLocaleString()||''},
    {colId:'actions',headerName:'',width:46,minWidth:46,maxWidth:46,pinned:'right',lockPinned:true,sortable:false,filter:false,resizable:false,
     cellRenderer:p=>{
      const b=button('',()=>showMenu(b,p.data),'quiet file-more');
      b.append(icon('more'));
      b.setAttribute('aria-label','Actions for '+p.data.name);
      b.setAttribute('aria-haspopup','menu');
      return b;
     }}
   ],
   onFilterChanged:()=>{report();scheduleSizes();},onBodyScrollEnd:scheduleSizes,onFirstDataRendered:scheduleSizes,onSortChanged:scheduleSizes,
   onCellKeyDown:p=>{
    const e=p.event;
    if(e.target.closest('input,textarea,select')||e.altKey||e.ctrlKey||e.metaKey||e.shiftKey)return;
    if(e.key==='ArrowLeft'){e.preventDefault();up(true);}
    else if((e.key==='ArrowRight'||e.key==='Enter')&&p.column.getColId()==='name'&&['root','folder'].includes(p.data.kind)&&(e.key!=='Enter'||!e.target.closest('button,a'))){
     e.preventDefault();
     open(p.data.kind==='root'?p.data.mount:selected,p.data.kind==='root'?'':target(p.data),true,false,true);
    }
   }
  });
  function arrange(){
   const width=host.clientWidth;
   if(!width)return;
   const mounts=atMounts(),narrow=compact();
   const key=[mounts,narrow,width<740,width<880].join();
   if(layout===key)return;
   layout=key;
   grid.setColumnsVisible(['usage'],storage&&!narrow);
   grid.setColumnsVisible(['capacity'],mounts&&width>=880);
   grid.setColumnsVisible(['free'],mounts&&width>=740);
   grid.setColumnsVisible(['kind'],!storage&&!narrow);
   grid.setColumnsVisible(['modified'],!storage&&width>=740);
   grid.setColumnWidths([{key:'bytes',newWidth:narrow?121:148}]);
   grid.resetRowHeights();
   grid.refreshCells({force:true});
   fitHeight();
  }
  new ResizeObserver(arrange).observe(host);
  function details(row){
   const dialog=element('dialog',null,'file-dialog file-details');
   const heading=element('h2',row.name),list=element('dl');
   heading.id='file-detail-heading';
   dialog.setAttribute('aria-labelledby',heading.id);
   const add=(name,value)=>list.append(element('dt',name),element('dd',value));
   const path=fullPath(row),mount=row.mount||selected;
   add('Path',path);
   add('Type',kind(row));
   if(row.modified)add('Modified',new Date(row.modified*1000).toLocaleString());
   if(row.kind==='file'&&!storage)add('Size',measured(row));
   else if(['root','file','folder'].includes(row.kind))add('Disk usage',measured(row));
   if(row.partial)add('Scan','Incomplete measurement');
   if(row.error)add('Scan error',row.error);
   if(row.capturedAt)add('Measured',new Date(row.capturedAt).toLocaleString());
   if(storage){
    add('Filesystem',mount.source+(mount.type?' · '+mount.type:''));
    add('Capacity',size(mount.bytes));
    add('Free',size(freeSpace(mount)));
   }
   if(row.shared?.length)add('Shared with',row.shared.join(', '));
   if(mount.readOnly)add('Access','Read only');
   const actions=element('div',null,'actions'),close=button('Close',()=>dialog.close(),'secondary');
   const copyPath=button('Copy path',async()=>{
    try{await copy(path);copyPath.textContent='Copied';}
    catch(e){copyPath.textContent=e.message;}
   });
   const href=moveUrl(row);
   if(href)actions.append(window.xurFileLink('Show in Move files',href));
   actions.append(copyPath,close);
   dialog.append(heading,list,actions);
   document.body.append(dialog);
   dialog.onclose=()=>dialog.remove();
   close.autofocus=true;
   dialog.showModal();
  }
  function closeMenu(){if(menu){menu.remove();menu=null;}}
  document.addEventListener('click',e=>{if(menu&&!menu.contains(e.target)&&!e.target.closest('[aria-haspopup=menu]'))closeMenu();});
  function showMenu(anchor,row){
   closeMenu();menu=element('div',null,'file-menu');menu.setAttribute('role','menu');menu.setAttribute('aria-label','Actions for '+row.name);menu.setAttribute('popover','manual');
   const add=(label,glyph,action,href)=>{const item=href?window.xurFileLink(label,href,action?()=>{closeMenu();action();}:null,''):button(label,action);if(href){if(!action)item.onclick=e=>{if(e.button===0&&!e.ctrlKey&&!e.metaKey&&!e.shiftKey&&!e.altKey)closeMenu();};}else item.onclick=()=>{closeMenu();anchor.focus({preventScroll:true});action();};item.setAttribute('role','menuitem');item.prepend(icon(glyph));menu.append(item);return item;};
   const relative=target(row);
   if(row.kind==='folder'||row.kind==='root')add('Open folder','folder',()=>row.kind==='root'?open(row.mount,''):open(selected,relative),folderUrl(row.kind==='root'?row.mount:selected,row.kind==='root'?'':relative));
   add('Details','info',()=>details(row));
   const href=moveUrl(row);
   if(href)add('Show in Move files','transfer',null,href);
   add('Copy path','copy',()=>copy(fullPath(row)).then(()=>status.textContent='Path copied.').catch(e=>status.textContent=e.message));
   if(['folder','file'].includes(row.kind)){
    add(row.kind==='folder'?'Download ZIP':/\.zip$/i.test(row.name)?'Download original ZIP':'Download','download',null,url('download',relative));
    if(row.kind==='file'&&/\.zip$/i.test(row.name))add('Download ZIP (compressed)','zip',null,url('download',relative,{format:'compressed'}));
    if(row.kind==='folder'||/\.zip$/i.test(row.name))add('Download ZIP (uncompressed)','zip',null,url('download',relative,{format:'stored'})).title='Preserves all files in a ZIP with no compression; file contents stream directly to your download.';
   }
   if(row.kind==='folder'||row.kind==='root')add('Refresh folder size','refresh',()=>refreshSize(row));
   if(!selected?.readOnly&&['file','folder','link','special'].includes(row.kind)){
    add('Rename / move…','move',()=>change(row,'move'));
    add('Delete…','delete',()=>change(row,'delete')).classList.add('destructive');
   }
   document.body.append(menu);menu.showPopover?.();const rect=anchor.getBoundingClientRect();menu.style.left=Math.max(12,Math.min(rect.right-280,innerWidth-292))+'px';menu.style.top=Math.max(12,Math.min(rect.bottom+4,innerHeight-menu.offsetHeight-12))+'px';
   const items=[...menu.querySelectorAll('[role=menuitem]')];items[0].focus();menu.onkeydown=e=>{if(e.key==='Escape'){closeMenu();anchor.focus();}else if(e.key==='Tab'){closeMenu();anchor.focus();}else if(['ArrowDown','ArrowUp','Home','End'].includes(e.key)){e.preventDefault();const i=items.indexOf(document.activeElement);items[e.key==='Home'?0:e.key==='End'?items.length-1:(i+(e.key==='ArrowDown'?1:-1)+items.length)%items.length].focus();}};
  }
  function change(row,action){
   const relative=target(row),destinationUrl=url(action,relative),generation=version,dialog=element('dialog',null,'file-dialog'),title=element('h2',action==='delete'?'Delete '+row.name+'?':'Rename / move '+row.name);title.id='file-operation-title';dialog.setAttribute('aria-labelledby',title.id);dialog.append(title);
   const form=element('form'),error=element('p');error.setAttribute('role','alert');let input;
   if(action==='delete')form.append(element('p','Permanently delete '+absolute(relative)+(row.kind==='folder'?' and all its contents':'')+'? This cannot be undone.'));
   else{const label=element('label','Destination path');input=element('input');input.value=relative;input.required=true;input.maxLength=4096;label.append(input);form.append(label,element('p','Relative to '+absolute('')+'. Use a new name or an existing destination folder plus the name. Existing items are never overwritten.','secondary-text'));}
   if(action==='move'&&managed.has(fullPath(row))){
    const warning=element('p','Changing this path can break saved profiles.','warning');
    if(moveUrl(row))warning.append(' To change drives, use ',window.xurFileLink('Move files',moveUrl(row)),'.');
    form.append(warning);
   }
   const actions=element('div',null,'actions'),cancel=button('Cancel',()=>dialog.close(),'secondary'),submit=element('button',action==='delete'?'Delete':'Move');submit.type='submit';submit.prepend(icon(action==='delete'?'delete':'move'));actions.append(cancel,submit);form.append(error,actions);dialog.append(form);document.body.append(dialog);dialog.onclose=()=>dialog.remove();dialog.showModal();if(input){input.focus();input.select();}else cancel.focus();
   form.onsubmit=async e=>{e.preventDefault();submit.disabled=true;cancel.disabled=true;error.textContent='';try{await get(destinationUrl,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({confirm:action==='delete',destination:input?.value})});dialog.close();if(generation===version)await open(selected,path,false);}catch(e){error.textContent=e.message;submit.disabled=false;cancel.disabled=false;}};
  }
  function breadcrumb(){
   const segments=[];
   if(storage)segments.push({name:selected?'Mounts':'All mount points',href:folderUrl(null,''),open:()=>open(null,'')});
   if(selected){segments.push({name:selected[storage?'path':'name'],href:folderUrl(selected,''),open:()=>open(selected,'')});let p='';for(const bit of path.split('/').filter(Boolean)){p=p?p+'/'+bit:bit;const dest=p;segments.push({name:bit,href:folderUrl(selected,dest),open:()=>open(selected,dest)});}}
   window.xurFileNavigation(nav,segments,selected&&(path||storage)?{href:folderUrl(path?selected:null,path.split('/').slice(0,-1).join('/')),open:()=>up()}:null);
   if(selected){const b=button('',()=>copy(absolute(path)).then(()=>status.textContent='Directory path copied.').catch(e=>status.textContent=e.message),'quiet copy-path');b.prepend(icon('copy'));b.title='Copy '+absolute(path);b.setAttribute('aria-label','Copy directory path');nav.append(b);}
  }
  function mountRow(m){
   if(!shareSuffix(m)&&!colors.has(source(m)))colors.set(source(m),colors.size);
   const shared=roots.filter(r=>r.id!==m.id&&(m.uuid?r.uuid===m.uuid:source(r)===source(m))).map(r=>r.path);
   const details=m.source+' · '+size(m.bytes)+' capacity · '+freeLabel(m)+
    (shared.length?' · Shares filesystem with '+shared.join(', '):'')+(m.readOnly?' · Read only':'');
   return {name:m.path,kind:'root',bytes:null,scanning:true,shared,details,mount:m};
  }
  async function open(location,folder,push=true,refresh=false,focus=false){
   request?.abort();
   clearTimeout(sizeTimer);
   closeMenu();
   const current=new AbortController(),gen=++version;
   request=current;
   selected=location;
   path=folder;
   rows=[];
   folderSize=null;
   refreshSizes=refresh;
   grid.setGridOption('rowData',rows);
   grid.setGridOption('loading',true);
   reportTotal();
   arrange();
   search.placeholder=atMounts()?'Search mount points':'Search this folder';
   search.setAttribute('aria-label',search.placeholder);
   breadcrumb();
   status.textContent='Loading files…';
   if(push){clear.hidden=true;search.value='';grid.setFilterModel(null);grid.setGridOption('quickFilterText','');history.pushState(null,'',folderUrl(selected,path));window.xurFileTabs();}
   try{
    if(atMounts()){
     // The initial restore has just read the mounts to resolve deep links.
     const mounts=gen===1?roots:await get('/api/storage/mounts',{signal:current.signal});
     if(gen!==version)return;
     roots=mounts;
     rows=roots.map(mountRow);
     truncated=false;
    }
    else if(selected){const data=await get(url('list'),{signal:current.signal});if(gen!==version)return;rows=data.entries.map(r=>storage&&r.kind==='file'?{...r,bytes:r.allocated??null}:r);truncated=data.truncated;}
    if(gen!==version)return;
    request=null;
    largest=Math.max(0,...rows.map(row=>row.bytes??0));
    grid.setGridOption('rowData',rows);report();scheduleSizes();if(focus)requestAnimationFrame(()=>{if(gen===version&&rows.length){grid.ensureIndexVisible(0);grid.setFocusedCell(0,'name');}});
   }catch(e){if(gen===version&&e.name!=='AbortError'){request=null;status.textContent=e.message;}}finally{if(gen===version)grid.setGridOption('loading',false);}
  }
  let stopSizes,changedDuringScan=false;
  function scheduleSizes(){clearTimeout(sizeTimer);sizeTimer=setTimeout(loadSizes,200);}
  async function loadSizes(){
   if(sizeBusy||root.hidden||request)return;
   const gen=version,location=selected,folder=path,refresh=refreshSizes;refreshSizes=false;sizeBusy=true;let scanning=false;
   const measure=async(row,targetPath,mount,force=false,children=false)=>{try{const d=await get(url('size',targetPath,{...(force?{refresh:'true'}:{}),...(children?{children:'true'}:{})},mount));if(gen===version){Object.assign(row,{error:null,scanning:false},d);scanning||=d.scanning;}}catch(e){if(gen===version){Object.assign(row,{bytes:null,error:e.message,scanning:false,children:{}});}}};
   try{
    // One scan of the current folder primes sibling sizes and supplies its total.
    if(storage&&location){
     folderSize??={bytes:null,scanning:true};await measure(folderSize,folder,location,refresh,true);if(gen!==version)return;reportTotal();
     if(folderSize.scanning){scanning=true;return;}
     // Fetch sibling scalars together, rather than spawning a scan/request per row.
     const folders=rows.filter(r=>r.kind==='folder');
     for(const row of folders){Object.assign(row,{bytes:null,partial:true,scanning:false,error:folderSize.error||null},folderSize.children?.[row.name]);scanning||=row.scanning;}
     grid.applyTransaction({update:folders});updateSizes();return;
    }
    const candidates=rows.filter(r=>['folder','root'].includes(r.kind));
    // Storage measures every listed sibling, so sorting is not limited to the viewport.
    const visible=storage?candidates:grid.getRenderedNodes().map(n=>n.data).filter(r=>r?.kind==='folder');
    for(let i=0;i<visible.length;i+=4){await Promise.all(visible.slice(i,i+4).map(row=>measure(row,row.kind==='root'?'':folder?folder+'/'+row.name:row.name,row.mount||location,refresh&&row.kind==='root')));if(gen!==version)break;}
    if(gen===version){grid.applyTransaction({update:visible});updateSizes();}
   }
   finally{
    sizeBusy=false;
    if(!scanning){stopSizes?.();stopSizes=null;}
    if(gen!==version||changedDuringScan){changedDuringScan=false;scheduleSizes();}
    else if(scanning)stopSizes??=window.xurLive?.watch('sizes',(_,failed)=>{
     if(!failed){if(sizeBusy)changedDuringScan=true;else scheduleSizes();}
    });
   }
  }
  async function refreshSize(row){const gen=version;try{const data=await get(url('size',row.kind==='root'?'':target(row),{refresh:'true'},row.mount||selected));if(gen!==version)return;Object.assign(row,data);grid.applyTransaction({update:[row]});updateSizes();scheduleSizes();}catch(e){status.textContent=e.message;}}
  search.oninput=()=>{grid.setGridOption('quickFilterText',search.value);};
  clear.onclick=()=>{search.value='';grid.setFilterModel(null);grid.setGridOption('quickFilterText','');};
  controls.querySelector('#'+prefix+'-refresh').onclick=()=>open(selected,path,false,storage);
  find=button('Find name on server',async()=>{if(!selected)return;const gen=version;try{const d=await get(url('list',path,{q:search.value}));if(gen!==version)return;rows=d.entries.map(r=>storage&&r.kind==='file'?{...r,bytes:r.allocated??null}:r);truncated=d.truncated;grid.setGridOption('rowData',rows);report();scheduleSizes();}catch(e){status.textContent=e.message;}},'quiet');find.hidden=true;find.title='Search file names beyond the first 500 entries';root.querySelector('.file-summary').append(find);
  new MutationObserver(()=>{if(!root.hidden){arrange();grid.refreshHeader();scheduleSizes();}}).observe(root,{attributes:true,attributeFilter:['hidden']});
  async function restore(){
   const q=new URLSearchParams(location.search),requested=storage?q.get('location'):null;
   let folder=q.get(storage?'folder':'path')||'';
   if(requested){
    const managed=requested.match(/^\/var\/mnt\/(?:xur|xur-smb)\/[^/]+/)?.[0];
    const devicePath=/^\/dev\/[^:]+:(?:\/|$)/.test(requested);
    selected=devicePath?null:roots.filter(r=>(!managed||r.path===managed||r.path.startsWith(managed+'/'))&&
     (requested===r.path||requested.startsWith(r.path.replace(/\/$/,'')+'/'))).sort((a,b)=>b.path.length-a.path.length)[0];
    if(!selected){rows=[];grid.setGridOption('rowData',[]);nav.replaceChildren();folderSize=null;reportTotal();status.textContent='This storage location is not mounted. Connect its drive or network share, then refresh.';return;}
    folder=requested.slice(selected.path.replace(/\/$/,'').length).replace(/^\//,'');
   }else selected=roots.find(r=>r[storage?'id':'username']===q.get(storage?'mount':'user'))||(storage?null:roots[0]);
   if(user)user.value=selected?.username||'';await open(selected,folder,false);
  }
  window.addEventListener('popstate',restore);
  if(storage)window.xurStorageInventory((usage,items)=>{
   (usage.filesystems||[]).filter(fs=>fs.bytes>0).forEach((fs,i)=>colors.set(source(fs),i));
   managed=items;
   canMove=usage.inventory?.canMove!==false;
   grid.refreshCells({force:true});
  });
  try{roots=await get(storage?'/api/storage/mounts':'/api/files/roots');if(user){user.replaceChildren(...roots.map(u=>new Option(u.name+' · '+u.username,u.username)));user.onchange=()=>open(roots.find(r=>r.username===user.value),'');if(!roots.length){status.textContent='No workstation users yet. Add one in Profiles.';return;}}await restore();}catch(e){status.textContent=e.message;}
 };
})();
