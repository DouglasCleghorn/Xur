(()=>{
 const join=(parent,name)=>parent?parent+'/'+name:name;
 const parent=path=>path.split('/').slice(0,-1).join('/');
 const validName=name=>name&&!['.','..'].includes(name)&&!/[\/\0\r\n]/.test(name);
 const base=root=>(root.path||root.home||'/home/'+root.username).replace(/\/$/,'');
 const absolute=(root,path)=>base(root)+(path?'/'+path:'')||'/';
 const find=id=>document.getElementById('file-move-'+id);

 window.xurFileMove=async({storage,source,folder,row,managed,moveUrl,icon,size,get,url,postUrl,done})=>{
  const dialog=document.getElementById('file-move'),form=dialog.querySelector('form'),fields=form.querySelector('fieldset');
  const drive=find('drive'),address=find('path'),up=find('up'),go=find('go'),search=find('search');
  const crumbs=find('crumbs'),edit=find('edit');
  const list=find('folders'),status=find('status'),name=find('name'),warning=find('warning'),error=find('error');
  const verification=find('verification'),verify=find('verify');
  const cancel=find('cancel'),submit=find('submit');
  let roots=[],root=source,current=folder,ready=false,saving=false,request,timer;
  const original=join(folder,row.name);
  const cross=()=>storage&&source.id!==root.id;
  const canVerify=()=>cross()&&['file','folder'].includes(row.kind);
  const inside=(location,path)=>row.kind==='folder'&&location.id===source.id&&(path===original||path.startsWith(original+'/'));
  const allowed=location=>!location.readOnly&&(location.id===source.id||
   (['file','folder','link'].includes(row.kind)&&![location.type,source.type].some(t=>t==='nfs'||t==='nfs4')));
  function editing(on){
   crumbs.hidden=edit.hidden=on;
   address.hidden=go.hidden=!on;
   if(on){address.focus();address.select();}
  }
  function trail(){
   editing(false);
   crumbs.replaceChildren();
   const label=!storage?'Home':root.type==='cifs'?root.source.split('/').at(-1):
    root.path.startsWith('/var/mnt/xur/')?root.source:root.path;
   const parts=current?current.split('/'):[];
   for(const [index,part] of [label,...parts].entries()){
    const crumb=document.createElement('button');
    const path=parts.slice(0,index).join('/');
    crumb.type='button';crumb.className='quiet';crumb.textContent=part;crumb.title=absolute(root,path);
    if(index===parts.length)crumb.setAttribute('aria-current','location');
    crumb.onclick=e=>browse(root,path,e.detail===0);
    crumbs.append(crumb);
   }
   crumbs.scrollLeft=crumbs.scrollWidth;
  }
  function update(){
   const same=!cross()&&current===folder;
   const dirty=address.value!==absolute(root,current);
   up.disabled=!current&&!dirty;
   list.inert=search.disabled=dirty;
   if(!dirty)address.removeAttribute('aria-invalid');
   name.setCustomValidity(validName(name.value)?'':'Enter a single name without slashes. The names . and .. are reserved.');
   submit.textContent=saving?'Starting…':same&&name.value!==row.name?'Rename':'Move here';
   submit.disabled=saving||!ready||dirty||!validName(name.value)||same&&name.value===row.name;
   verification.hidden=!canVerify();
   warning.replaceChildren();
   if(managed){
    warning.append('Changing this path can break saved profiles.');
    if(moveUrl)warning.append(' To change drives, use ',window.xurFileLink('Move files',moveUrl),'.');
   }
   if(cross()&&(row.kind==='link'||row.kind==='folder')){
    if(managed)warning.append(' ');
    if(row.kind==='link')warning.append('Only the link moves. Its target must stay accessible at its original path on Xur.');
    else warning.append('Links to items outside this folder still need their original paths on Xur.');
   }
   warning.hidden=!warning.textContent;
  }
  function showError(message){
   error.textContent=message;
   editing(true);
   address.setAttribute('aria-invalid','true');
   submit.disabled=true;
  }
  async function browse(location,path,focus=false,filter=''){
   if(saving)return;
   if(!location||!allowed(location))return showError('Choose a writable local drive or SMB share.');
   if(inside(location,path))return showError('Choose a folder outside the one you are moving.');
   clearTimeout(timer);
   request?.abort();
   const task=request=new AbortController();
   ready=false;
   root=location;current=path;
   if(storage){
    drive.value=root.id;
    find('free').textContent=root.usageAvailable===false?'':size(root.available)+' free';
   }
   address.value=absolute(root,current);
   trail();
   search.value=filter;
   error.textContent='';
   status.textContent='Reading folders…';
   list.replaceChildren();
   update();
   try{
    const data=await get(url('list',current,filter?{q:filter}:{},root),{signal:task.signal});
    if(request!==task||!dialog.open)return;
    const folders=data.entries.filter(entry=>entry.kind==='folder');
    search.hidden=!filter&&!data.truncated&&folders.length<=8;
    for(const entry of folders){
     const child=join(current,entry.name);
     const button=document.createElement('button'),label=document.createElement('span');
     button.type='button';button.className='quiet';button.title=label.textContent=entry.name;
     button.disabled=inside(root,child)||!validName(entry.name);
     if(button.disabled)button.title='Choose a different folder';
     button.tabIndex=-1;
     button.append(icon('folder'),label);
     button.onclick=e=>browse(location,child,e.detail===0);
     list.append(button);
    }
    list.scrollTop=0;
    const first=list.querySelector('button:enabled');
    if(first)first.tabIndex=0;
    status.textContent=data.truncated?'Showing the first matches. Search to narrow the list.':
     folders.length?'':filter?'No matching folders.':'No subfolders here.';
    ready=true;
    update();
    if(focus)(first||name).focus();
   }catch(e){
    if(request!==task||task.signal.aborted)return;
    status.textContent='';
    showError(e.message);
   }
  }
  function visitAddress(){
   let path=address.value.replace(/\/+$/,'');
   if(!address.value)return showError('Enter a folder path.');
   if(address.value.startsWith('/')&&!path)path='/';
   const location=storage&&path.startsWith('/')?window.xurFileLocation(roots,path):root;
   if(!location)return showError('This location is not mounted. Connect it and reopen the picker.');
   if(path.startsWith('/')){
    const prefix=base(location);
    if(path!==prefix&&!path.startsWith(prefix+'/'))return showError('Choose a folder inside '+absolute(location,'')+'.');
    path=path.slice(prefix.length+1);
   }
   if(path&&!path.split('/').every(validName))return showError('Enter a folder path without . or .. segments.');
   browse(location,path,true);
  }
  list.onkeydown=e=>{
   if(e.key==='ArrowLeft'&&current){e.preventDefault();browse(root,parent(current),true);return;}
   if(!['ArrowDown','ArrowUp','Home','End','ArrowRight'].includes(e.key))return;
   e.preventDefault();
   if(e.key==='ArrowRight'){e.target.click();return;}
   const choices=[...list.querySelectorAll('button:enabled')],index=choices.indexOf(e.target);
   const next=e.key==='Home'?0:e.key==='End'?choices.length-1:index+(e.key==='ArrowDown'?1:-1);
   if(choices[next]){e.target.tabIndex=-1;choices[next].tabIndex=0;choices[next].focus();}
  };
  drive.onchange=()=>browse(roots.find(r=>r.id===drive.value),'');
  up.onclick=e=>browse(root,address.value===absolute(root,current)?parent(current):current,e.detail===0);
  edit.onclick=()=>editing(true);
  find('label').onclick=e=>{e.preventDefault();editing(true);};
  go.onclick=visitAddress;
  address.onfocus=()=>address.select();
  address.oninput=()=>{error.textContent='';address.removeAttribute('aria-invalid');update();};
  name.oninput=()=>{update();error.textContent=name.validationMessage;};
  address.onkeydown=e=>{
   if(e.key==='Enter'){e.preventDefault();visitAddress();}
   if(e.key==='Escape'&&ready){
    e.preventDefault();address.value=absolute(root,current);error.textContent='';editing(false);update();edit.focus();
   }
  };
  search.oninput=()=>{
   clearTimeout(timer);request?.abort();ready=false;list.inert=submit.disabled=true;
   timer=setTimeout(()=>browse(root,current,false,search.value),180);
  };
  search.onkeydown=e=>{if(e.key==='Enter'){e.preventDefault();list.querySelector('button:enabled')?.focus();}};
  cancel.onclick=()=>dialog.close();
  dialog.oncancel=e=>{if(saving)e.preventDefault();};
  dialog.onclose=()=>{request?.abort();clearTimeout(timer);};
  form.onsubmit=async e=>{
   e.preventDefault();
   if(submit.disabled||saving)return;
   const destination=absolute(root,join(current,name.value));
   if(destination.length>4096){error.textContent='Choose a shorter path or name.';return;}
   saving=fields.disabled=cancel.disabled=true;error.textContent='';update();
   try{
    const data=await get(postUrl,{method:'POST',headers:{'Content-Type':'application/json'},
     body:JSON.stringify({destination,destinationId:storage?root.id:undefined,verify:canVerify()?verify.checked:undefined})});
    dialog.close();
    done(data.transfer);
   }catch(e){
    error.textContent=e.message;
    saving=fields.disabled=cancel.disabled=false;update();
   }
  };
  find('icon').replaceChildren(icon(row.kind));
  find('item').textContent=row.name;find('from').textContent=absolute(source,folder);
  find('location').hidden=!storage;
  drive.replaceChildren();find('free').textContent='';
  name.value=row.name;address.value=absolute(source,folder);verify.checked=false;
  list.replaceChildren();crumbs.replaceChildren();editing(false);search.hidden=true;search.value='';
  cancel.disabled=false;fields.disabled=true;
  error.textContent='';status.textContent='Reading folders…';update();
  dialog.showModal();
  const task=request=new AbortController();
  try{
   if(storage){
    roots=await get('/api/storage/mounts',{signal:task.signal});
    if(!dialog.open||task.signal.aborted)return;
    for(const mount of roots){
     const title=mount.type==='cifs'?mount.source:mount.path.startsWith('/var/mnt/xur/')?mount.source+' · '+mount.path:mount.path;
     const detail=mount.readOnly?'Read only':!allowed(mount)?'Unavailable':'';
     const option=new Option(title+(detail?' · '+detail:''),mount.id);
     option.disabled=!allowed(mount);
     drive.add(option);
    }
    root=roots.find(r=>r.id===source.id);
    if(!root||root.readOnly)throw Error('The source is unavailable or read only. Refresh Files.');
   }
   fields.disabled=false;
   name.focus();name.select();
   await browse(root,folder);
  }catch(e){if(!task.signal.aborted){status.textContent='';error.textContent=e.message;}}
 };

 // The shared Blazor feed resumes with the current job. Only the picker starts a move.
 window.xurFileTransfers=reload=>{
  const panel=find('progress'),info=panel.querySelector('span'),link=panel.querySelector('a'),dismiss=panel.querySelector('button');
  const detail=panel.querySelector('small'),bar=panel.querySelector('progress');
  let active,latest,finished;
  dismiss.onclick=()=>{active=null;panel.hidden=true;};
  function show(job){
   active=job.busy?job.id:null;
   panel.hidden=false;
   const reconnect=job.error&&job.reconnectId;
   link.hidden=job.busy||!!job.error&&!reconnect;
   dismiss.hidden=job.busy;
   const moving=job.busy&&job.stage==='Moving'&&Number.isFinite(job.progress);
   detail.hidden=bar.hidden=!moving;
   if(moving){
    const verified=job.verify!==false;
    bar.value=job.progress;
    bar.setAttribute('aria-label',verified?'Copy and verification progress':'Copy progress');
    detail.textContent=Math.min(99,Math.floor(job.progress*100))+'%'+
     (job.total>1?' · '+job.completed.toLocaleString()+' of '+job.total.toLocaleString()+(verified?' files verified':' files copied'):'');
   }
   const message=job.error?'Could not move '+job.name+'. '+job.error:
    job.busy?job.stage+' '+job.name+'…':'Moved to '+job.destination;
   if(info.textContent!==message)info.textContent=message;
   if(!job.busy){
    finished=job.id;
    const folder=job.destination.slice(0,job.destination.lastIndexOf('/'))||'/';
    link.textContent=reconnect?'Open network shares':'Open destination';
    link.href=reconnect?'/storage/network#'+encodeURIComponent(reconnect):'/files?tab=storage&location='+encodeURIComponent(folder);
    reload();
   }
  }
  function receive(job,failed){
   if(!failed)latest=job;
   if(failed||active&&job?.id!==active){
    if(active){
     detail.hidden=bar.hidden=true;
     info.textContent=failed?'Move status unavailable. Reconnecting…':'Move status unavailable. Check both locations before retrying.';
     dismiss.hidden=!!failed;
    }
    return;
   }
   if(job?.busy||active)show(job);
  }
  window.xurLive?.watch('file-moves',receive);
  return {watch(job){
   // A small move may finish over SignalR before the HTTP acceptance arrives.
   if(finished===job.id)return;
   show(latest?.id===job.id?latest:job);
   if(!window.xurLive)receive(null,false);
  }};
 };
})();
