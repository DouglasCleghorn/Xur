(() => {
 const form=document.querySelector('#profile-form'),rows=document.querySelector('#workload-rows');
 if(!form||!rows)return;
 const titleDisplay=document.querySelector('#profile-title-display'),nameEditor=document.querySelector('#profile-name-editor'),rename=document.querySelector('#rename-profile'),nameInput=document.querySelector('#profile-name-input');
 function finishRename(apply){
  if(!nameEditor||nameEditor.hidden)return true;
  if(apply){
   nameInput.value=nameInput.value.trim();nameInput.setCustomValidity(nameInput.value?'':'Enter a profile name.');
   if(!nameInput.reportValidity())return false;
   form.elements.name.value=nameInput.value;document.querySelector('#profile-title').textContent=nameInput.value;
  }
  nameInput.value=form.elements.name.value;nameInput.setCustomValidity('');nameEditor.hidden=true;titleDisplay.hidden=false;rename.focus();return true;
 }
 if(rename){
  rename.hidden=false;
  rename.addEventListener('click',()=>{nameInput.value=form.elements.name.value;titleDisplay.hidden=true;nameEditor.hidden=false;nameInput.focus();nameInput.select();});
  nameInput.addEventListener('input',()=>nameInput.setCustomValidity(''));
  nameInput.addEventListener('keydown',event=>{if(event.key==='Enter'||event.key==='Escape'){event.preventDefault();finishRename(event.key==='Enter');}});
  document.querySelector('#apply-profile-name').addEventListener('click',()=>finishRename(true));
  document.querySelector('#cancel-profile-name').addEventListener('click',()=>finishRename(false));
 }
 const template=rows.firstElementChild.cloneNode(true);
 let topology=null;
 (window.xurFetch ?? window.fetch)('/api/gpus').then(r=>r.ok?r.json():null).then(data=>{topology=data?.topology;for(const row of rows.children)hint(row);}).catch(()=>{});
 function hint(row){
  let p=row.querySelector('.nvlink-hint');if(!p){p=document.createElement('p');p.className='nvlink-hint';row.querySelector('.gpu-empty').after(p);}
  const selected=[...row.querySelectorAll('.gpu-choices select')].map(s=>s.value).filter(Boolean);
  const pairs=(topology?.links??[]).filter(l=>l.connection==='NVLink');
  const pair=pairs.find(l=>selected.includes(l.from)&&selected.includes(l.to));
  p.textContent=selected.length!==2?'':pair?'NVLink pair · '+pair.state:topology?.error?'NVLink topology could not be fully read. See GPU Diagnostics.':topology?.state==='Observed'?'The driver did not report NVLink between these GPUs.':'';
  p.hidden=!p.textContent;
  for(const select of row.querySelectorAll('.gpu-choices select'))for(const option of select.options){if(!option.dataset.baseLabel)option.dataset.baseLabel=option.textContent;const link=pairs.find(l=>l.from===option.value||l.to===option.value);option.textContent=option.dataset.baseLabel+(link?' · NVLink ↔ '+(link.from===option.value?link.to:link.from)+(link.state==='Active'?'':' · '+link.state):'');}
 }
 rows.addEventListener('change',event=>{if(event.target.closest('.gpu-choices'))hint(event.target.closest('.workload-editor'));});
 let counter=0;
 const csrf=form.querySelector('[name=__RequestVerificationToken]').value;
 async function api(path,body){
  const response=await (window.xurFetch ?? window.fetch)('/api/catalog/'+path,body?{method:'POST',headers:{'Content-Type':'application/json','RequestVerificationToken':csrf},body:JSON.stringify(body)}:{});
  const data=await response.json();if(!response.ok)throw Error(data.error||'The catalog is unavailable');return data;
 }
 const error=(row,message)=>{const p=row.querySelector('.catalog-error');p.textContent=message;p.hidden=!message;};
 function enhance(select){
  if(select.dataset.enhanced)return;
  select.dataset.enhanced='true';select.hidden=true;
  const box=document.createElement('div');box.className='search-select';
  const input=document.createElement('input');input.type='search';input.autocomplete='off';
  input.placeholder=select.dataset.placeholder;input.setAttribute('role','combobox');
  input.setAttribute('aria-autocomplete','list');input.setAttribute('aria-expanded','false');
  input.setAttribute('aria-label',select.parentElement.firstChild.textContent.trim());
  const list=document.createElement('div');list.className='search-options';list.id='choices-'+(++counter);
  input.id=list.id+'-input';select.closest('label').htmlFor=input.id;
  list.setAttribute('role','listbox');list.hidden=true;input.setAttribute('aria-controls',list.id);
  box.append(input,list);select.after(box);
  let choices=[],active=-1,request=0,timer;
  const restore=()=>{input.value=select.value||select.name==='stationId' ? select.selectedOptions[0]?.textContent??'' : '';};
  const close=()=>{++request;clearTimeout(timer);list.hidden=true;input.setAttribute('aria-expanded','false');input.removeAttribute('aria-activedescendant');restore();};
  const choose=option=>{select.value=option.value;close();select.dispatchEvent(new Event('change',{bubbles:true}));};
  function highlight(index){
   active=index;[...list.children].forEach((item,i)=>item.setAttribute('aria-selected',String(i===index)));
   if(index>=0){input.setAttribute('aria-activedescendant',list.children[index].id);list.children[index].scrollIntoView({block:'nearest'});}
   else input.removeAttribute('aria-activedescendant');
  }
  function render(filter='',matches){
   if(filter.startsWith('https://huggingface.co/'))filter=filter.slice('https://huggingface.co/'.length).split('/').slice(0,2).join('/');
   // The catalog can match an alias that isn't part of the repository ID.
   list.replaceChildren();choices=[...select.options].filter(o=>!o.disabled&&!o.hidden&&(matches?.has(o.value)||o.textContent.toLowerCase().includes(filter.toLowerCase())));
   choices.forEach((option,i)=>{
    // A native button prevents Safari forwarding the label's click back to the
    // search input (whose focus handler selects its text) instead of choosing.
    const item=document.createElement('button');item.type='button';item.tabIndex=-1;item.id=list.id+'-'+i;item.setAttribute('role','option');item.textContent=option.textContent;
    item.addEventListener('pointerdown',event=>event.preventDefault());
    item.addEventListener('mousedown',event=>event.preventDefault());
    item.addEventListener('click',event=>{event.preventDefault();choose(option);});list.append(item);
   });
   if(!choices.length){const empty=document.createElement('p');empty.textContent='No matches';list.append(empty);}
   list.hidden=false;input.setAttribute('aria-expanded','true');highlight(-1);
  }
  function open(filter=''){
   const version=++request;clearTimeout(timer);render(filter);if(select.name!=='recipe')return;
   const row=select.closest('.workload-editor'),engine=row.querySelector('.catalog-engine').value;
   if(usesSeat(engine)||engine==='audio.cpp'||engine==='Podman'||engine==='Unsloth'||engine==='XLeRobot')return;
   timer=setTimeout(async()=>{
    try{
     const models=await api('search?engine='+encodeURIComponent(engine)+'&q='+encodeURIComponent(filter));
     if(version!==request||document.activeElement!==input||row.querySelector('.catalog-engine').value!==engine)return;
     select.querySelectorAll('[data-remote]').forEach(o=>{if(!o.selected)o.remove();});
     const known=new Set([...select.options].map(o=>o.value));
     for(const model of models){const value='hub:'+model.id;if(known.has(value))continue;known.add(value);const o=new Option(model.name,value);o.dataset.remote='true';o.dataset.engine=engine;select.add(o);}
     render(filter,engine==='vLLM-Omni'?new Set(models.map(model=>'hub:'+model.id)):undefined);error(row,'');
    }catch(e){if(version===request)error(row,e.message);}
   },200);
  }
  input.addEventListener('focus',()=>{open();input.select();});
  input.addEventListener('click',()=>{if(list.hidden)open();});
  input.addEventListener('input',()=>open(input.value));
  input.addEventListener('keydown',event=>{
   if(event.key==='Escape'){event.preventDefault();close();}
   if(event.key==='ArrowDown'||event.key==='ArrowUp'){
    event.preventDefault();if(list.hidden)open();if(choices.length)highlight(active<0?(event.key==='ArrowDown'?0:choices.length-1):(active+(event.key==='ArrowDown'?1:-1)+choices.length)%choices.length);
   }
   if(event.key==='Enter'&&!list.hidden){event.preventDefault();if(active>=0)choose(choices[active]);else if(choices.length===1)choose(choices[0]);}
  });
  input.addEventListener('blur',close);
  select.addEventListener('choices-changed',()=>{close();input.placeholder=select.dataset.placeholder;input.setAttribute('aria-label',select.closest('label').querySelector('.recipe-label')?.textContent??input.getAttribute('aria-label'));});
  select.addEventListener('change',restore);select.addEventListener('catalog-resolved',restore);restore();
 }
 const userDialog=document.querySelector('#add-station-user');let userRow=null;
 userDialog.addEventListener('close',()=>{
  // Keep any open user picker closed when focus returns from the dialog.
  userRow?.querySelector('.station-user-choice [role=combobox]')?.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}));
 });
 form.addEventListener('click',event=>{
  const button=event.target.closest('.add-profile-user');if(!button)return;
  userRow=button.closest('.workload-editor');
  userDialog.querySelector('[name=name]').value='';userDialog.querySelector('[role=alert]').hidden=true;
  userDialog.showModal();userDialog.querySelector('[name=name]').focus();
 });
 document.querySelector('#cancel-station-user').addEventListener('click',()=>userDialog.close());
 document.querySelector('#add-station-user-form').addEventListener('submit',async event=>{
  event.preventDefault();const submit=event.target.querySelector('button:not([type=button])'),message=userDialog.querySelector('[role=alert]');submit.disabled=true;message.hidden=true;
  try{
   const response=await (window.xurFetch ?? window.fetch)('/api/station-users',{method:'POST',headers:{'Content-Type':'application/json','RequestVerificationToken':csrf},body:JSON.stringify({name:event.target.elements.name.value})});
   const account=await response.json();if(!response.ok)throw Error(account.error||'Could not add the user.');
   for(const select of [...rows.querySelectorAll('[name=stationUser]'),template.querySelector('[name=stationUser]')])select.add(new Option(account.name,account.username));
   if(userRow?.isConnected){const select=userRow.querySelector('[name=stationUser]');select.value=account.username;select.dispatchEvent(new CustomEvent('choices-changed'));}userDialog.close();
  }catch(e){message.textContent=e.message;message.hidden=false;}finally{submit.disabled=false;}
 });
 const renumber=()=>[...rows.children].forEach((row,i)=>{
  row.querySelector('.seat-picker').name='seat-'+i;
  row.querySelector('.seat-revision').name='seat-revision-'+i;
  row.querySelector('.steam-link-settings input').name='steam-link-auto-'+i;
  row.querySelectorAll('[data-moonlight]').forEach(s=>s.name='moonlight-'+s.dataset.moonlight+'-'+i);
  row.querySelectorAll('.gpu-choices select').forEach(s=>s.name='gpus-'+i);
  row.querySelectorAll('.station-usb,.station-usb-settings input').forEach(s=>s.name='usb-'+i);
  row.querySelectorAll('.station-controller').forEach(s=>s.name='controller-'+i);
  row.querySelector('.station-primary').name='primary-'+i;
  row.querySelectorAll('.network-folder').forEach(s=>s.name='network-'+i);
  row.querySelectorAll('.network-folder-write').forEach(s=>s.name='network-write-'+i);
 });
 function selectedSeat(row){
  const select=row.querySelector('.seat-picker');
  return !select.disabled&&select.value?select.selectedOptions[0]:null;
 }
 const seatDialog=document.querySelector('#save-seat-dialog'),seatForm=seatDialog.querySelector('form');
 let seatRow;
 const pickedDevices=row=>[...row.querySelectorAll('.station-controller:checked,.station-usb:checked')];
 const deviceNames=row=>pickedDevices(row).map(input=>input.dataset.deviceName||'Disconnected device').join(', ');
 form.addEventListener('click',event=>{
  if(!event.target.matches('.save-seat'))return;
  seatRow=event.target.closest('.workload-editor');
  const gpu=seatRow.querySelector('.gpu-choices select');
  if(!gpu?.value||gpu.selectedOptions[0].disabled){
   error(seatRow,'Select an available display GPU before creating a seat.');
   seatRow.querySelector('.gpu-choices [role=combobox]')?.focus();return;
  }
  error(seatRow,'');seatForm.reset();seatForm.querySelector('[role=alert]').hidden=true;
  seatForm.querySelector('.seat-draft').textContent=[gpu.selectedOptions[0].textContent,deviceNames(seatRow)].filter(Boolean).join(' · ');
  seatForm.querySelector('.seat-primary-note').hidden=!seatRow.querySelector('.station-primary:checked')||!seatRow.querySelector('.station-usb:checked');
  seatDialog.showModal();seatForm.elements.name.focus();
 });
 const cancelSeat=seatForm.querySelector('[type=button]');
 cancelSeat.addEventListener('click',()=>seatDialog.close());
 seatDialog.addEventListener('cancel',event=>{if(cancelSeat.disabled)event.preventDefault();});
 seatForm.addEventListener('submit',async event=>{
  event.preventDefault();
  const submit=seatForm.querySelector('[type=submit]'),message=seatForm.querySelector('[role=alert]');
  if(submit.disabled)return;
  cancelSeat.disabled=submit.disabled=true;message.hidden=true;
  const row=seatRow,data=new FormData(seatForm);
  data.set('__RequestVerificationToken',csrf);data.set('revision','0');
  data.set('gpu',row.querySelector('.gpu-choices select').value);
  for(const input of pickedDevices(row))data.append(input.classList.contains('station-usb')?'usb':'controller',input.value);
  try{
   const response=await (window.xurFetch??window.fetch)('/seats/save',{method:'POST',body:data,headers:{Accept:'application/json'}});
   const seat=await response.json();
   if(!response.ok){message.textContent=seat.error||'Check the seat name and devices.';message.hidden=false;return;}
   for(const picker of [...rows.querySelectorAll('.seat-picker'),template.querySelector('.seat-picker')]){
    const option=new Option(seat.name,seat.id);
    Object.assign(option.dataset,{revision:seat.revision,gpu:seat.gpu,devices:deviceNames(row),controllers:seat.controllers.join(','),usb:seat.usb.join(',')});
    picker.add(option);
   }
   const picker=row.querySelector('.seat-picker');
   picker.value=seat.id;picker.dispatchEvent(new Event('change',{bubbles:true}));
   seatDialog.close();picker.focus();
  }catch{message.textContent='Could not confirm the save. Check the connection and try again.';message.hidden=false;}
  finally{cancelSeat.disabled=submit.disabled=false;}
 });
 function seatChoice(row,enabled){
  const picker=row.querySelector('.seat-picker'),manual=row.querySelector('.manual-peripherals');
  row.querySelector('.seat-choice').hidden=picker.disabled=!enabled;
  if(!enabled)picker.value='';
  const option=selectedSeat(row);
  const revision=row.querySelector('.seat-revision');
  revision.disabled=!option;revision.value=option?.dataset.revision??'';
  row.querySelector('.save-seat').hidden=!!option;
  row.querySelector('.manage-seats').href=option?'/seats?edit='+encodeURIComponent(option.value):'/seats';
  row.querySelector('.station-devices summary').textContent=option?'Primary input and audio':'Controllers, USB devices, hubs and audio';
  manual.disabled=manual.hidden=!!option;
  row.querySelector('.gpu-choices').hidden=!!option;
  row.querySelector('.seat-summary').hidden=!option;
  usbChoices(row);
 }
 function usbChoices(row){
  const primary=row.querySelector('.station-primary'),attached=selectedSeat(row);
  // Disabled checkboxes need hidden fields to retain saved selections on submit.
  const saved=[];
  row.querySelectorAll('.station-usb').forEach(input=>{
   input.disabled=primary.disabled||primary.checked;
   if(!attached&&!primary.disabled&&primary.checked&&input.checked){const setting=document.createElement('input');setting.type='hidden';setting.name=input.name;setting.value=input.value;saved.push(setting);}
  });
  row.querySelector('.station-usb-settings').replaceChildren(...saved);
  row.querySelectorAll('.station-controller').forEach(input=>{
   if(input.dataset.unavailable===undefined)input.dataset.unavailable=String(input.disabled);
   input.disabled=primary.disabled||input.dataset.unavailable==='true'&&!input.checked;
  });
  row.querySelector('.station-primary-help').hidden=!!attached||primary.disabled||!primary.checked;
 }
 function defaultPrimary(row){
  if(!rows.querySelector('.station-primary:checked:not(:disabled)'))row.querySelector('.station-primary').checked=true;
  usbChoices(row);
 }
 const streamingClient=kind=>kind==='Moonlight'||kind==='SteamLink';
 const usesSeat=kind=>kind==='Workstation'||streamingClient(kind);
 function adjustable(recipe){return ['Unsloth','llama.cpp','QEngine'].includes(recipe?.dataset.engine);}
 function gpuLimits(recipe,count){
  const data=recipe?.dataset,memory=data?.memoryByCount?.split(',').map(Number);
  const min=Number(data?.minGpus||(data?.engine==='Unsloth'?1:0)),max=Number(data?.maxGpus||16);
  const counts=Array.from({length:max-min+1},(_,i)=>min+i).filter(n=>memory?.[n-1]!==0);
  return {min,max,memory,counts,next:counts.find(n=>n>count),previous:counts.findLast(n=>n<count)};
 }
 function gpus(row,count,assignDefaults=true){
  const recipe=row.querySelector('[name=recipe]').selectedOptions[0],group=row.querySelector('.gpu-choices'),flexible=adjustable(recipe);
  const attachment=selectedSeat(row);
  count=count??Number(recipe?.dataset.gpus??0);
  if(flexible)recipe.dataset.gpus=String(count);
  while(group.children.length>count)group.lastElementChild.remove();
  while(group.children.length<count)group.append(document.querySelector('#gpu-template').content.firstElementChild.cloneNode(true));
  const selectors=[...group.querySelectorAll('select')],{min,max,memory,counts,next,previous}=gpuLimits(recipe,count);
  const qengine=recipe?.dataset.engine==='QEngine',nvidia=qengine||recipe?.dataset.engine==='Unsloth';
  const compatible=(option,vendor,total=count)=>option.dataset.compute==='true'&&(!vendor||option.dataset.vendor===vendor)&&
   (flexible&&!qengine||Number(option.dataset.memory)>=Number(memory?.[total-1]||recipe.dataset.memory));
  selectors.forEach((select,index)=>{
   const label=select.closest('label'),title=streamingClient(recipe?.dataset.kind)?'Display GPU':'GPU '+(index+1);
   label.firstChild.textContent=title;
   const others=[...rows.querySelectorAll('.gpu-choices select')].filter(s=>s!==select).map(s=>s.value);
   const peerVendor=selectors.find(s=>s!==select&&s.value)?.selectedOptions[0]?.dataset.vendor;
   for(const option of select.options){
    const vendor=nvidia?'NVIDIA':flexible?peerVendor:recipe.dataset.vendor;
    option.hidden=!!option.value&&(usesSeat(recipe.dataset.kind)?option.dataset.display!=='true':!compatible(option,vendor));
    option.disabled=!!option.value&&others.includes(option.value);
   }
   select.disabled=!!attachment;
   if(attachment){
    if(select.dataset.customGpu===undefined)select.dataset.customGpu=select.value;
    select.value=attachment.dataset.gpu??'';
    const summary=row.querySelector('.seat-summary');
    summary.querySelector('strong').textContent=select.value?select.selectedOptions[0].dataset.baseLabel??select.selectedOptions[0].textContent:'GPU unavailable';
    summary.querySelector('span').textContent=attachment.dataset.devices||'No controllers or USB devices selected';
   }else if(select.dataset.customGpu!==undefined){
    select.value=select.dataset.customGpu;delete select.dataset.customGpu;
    select.dispatchEvent(new CustomEvent('choices-changed'));
   }
   if(!attachment&&(!flexible||nvidia)&&select.selectedOptions[0]?.hidden){select.value='';select.dispatchEvent(new Event('change'));}
   // Availability refreshes must preserve an explicitly cleared selection.
   // Newly added GPU rows still receive an available default.
   if(!attachment&&!select.value&&(assignDefaults||select.dataset.cleared!=='true')){
    const available=[...select.options].filter(o=>o.value&&!o.hidden&&!o.disabled);
    const preferred=available.find(o=>streamingClient(recipe.dataset.kind)?o.dataset.connected==='true':o.dataset.vendor===recipe.dataset.vendor)??available[0];
    if(preferred){delete select.dataset.cleared;select.value=preferred.value;select.dispatchEvent(new Event('change'));}
   }
   enhance(select);
   select.nextElementSibling.querySelector('[role=combobox]').setAttribute('aria-label',title);
   const remove=select.closest('.gpu-choice').querySelector('.remove-gpu');remove.hidden=!flexible;remove.disabled=previous===undefined;remove.setAttribute('aria-label','Remove GPU '+(index+1));
  });
  const actions=row.querySelector('.gpu-actions');actions.hidden=!flexible;
  if(flexible){
   const vendor=nvidia?'NVIDIA':selectors.find(s=>s.value)?.selectedOptions[0]?.dataset.vendor;
   const assigned=[...rows.querySelectorAll('.gpu-choices select')].map(s=>s.value);
   const available=[...document.querySelector('#gpu-template').content.querySelectorAll('option')].filter(o=>o.value&&compatible(o,vendor,next)&&!assigned.includes(o.value));
   actions.querySelector('.add-gpu').disabled=next===undefined||available.length<next-count;
   const mode=actions.querySelector('.gpu-mode');
   if(qengine){
    const range=counts.length===max-min+1?min+'–'+max:new Intl.ListFormat('en',{type:'disjunction'}).format(counts.map(String));
    mode.textContent=(min===max?min:range)+' NVIDIA GPU'+(max===1?'':'s');
   }
   else mode.textContent=count===0?'Runs on CPU.':nvidia?'At least one NVIDIA GPU required.':'Use GPUs from the same vendor.';
  }
  row.querySelector('.gpu-empty').hidden=!!attachment||!(usesSeat(recipe?.dataset.kind) && count>0 && ![...group.querySelectorAll('option')].some(o=>o.value&&!o.hidden&&!o.disabled));
  row.querySelector('.client-display-warning').hidden=!streamingClient(recipe?.dataset.kind)||!selectors[0]?.value||selectors[0].selectedOptions[0]?.dataset.connected==='true';
  renumber();hint(row);
 }
 // Check the draft, including hub descendants. The server repeats these
 // checks against the live inventory and the saved seat revision.
 const usbMembers=new Map([...template.querySelectorAll('.station-usb[data-members]')].map(input=>[input.value,input.dataset.members.split(',')]));
 function seatIssues(){
  const owners=new Map();
  for(const row of rows.children){
   const issue=row.querySelector('.seat-issue'),seat=selectedSeat(row);
   issue.hidden=true;issue.textContent='';
   if(row.querySelector('.seat-picker').disabled)continue;
   if(seat&&!row.querySelector('.gpu-choices option:checked:not([hidden])')?.value){
    issue.textContent='Display GPU unavailable. Edit this seat or choose another.';issue.hidden=false;
   }
   const ids=seat?[seat.dataset.usb,seat.dataset.controllers].join(',').split(','):
    pickedDevices(row).filter(input=>!input.disabled).map(input=>input.value);
   for(const id of new Set(ids.flatMap(key=>[key,...(usbMembers.get(key)??[])]).filter(Boolean))){
    const previous=owners.get(id);
    if(!previous){owners.set(id,{row,seat});continue;}
    if(!seat&&!previous.seat)continue;
    const device=id.startsWith('usb:')?'USB device or hub':'controller';
    const owner=previous.seat?.textContent||previous.row.querySelector('.catalog-engine').selectedOptions[0].textContent;
    const position=[...rows.children].indexOf(previous.row)+1;
    issue.textContent='This '+device+' is also assigned to '+owner+' (workload '+position+'). Choose a different seat or device.';
    issue.hidden=false;
   }
  }
 }
 function refreshGpus(){
  for(const row of rows.children)gpus(row,undefined,false);
  for(const row of rows.children){
   const other=[...rows.children].filter(r=>r!==row).flatMap(r=>[...r.querySelectorAll('.gpu-choices select')].map(s=>s.value));
   for(const option of row.querySelectorAll('.seat-picker option[data-gpu]')){
    option.disabled=!option.selected&&other.includes(option.dataset.gpu);
   }
  }
  seatIssues();
 }
 form.addEventListener('click',event=>{
  const button=event.target.closest('.add-gpu,.remove-gpu');if(!button||button.disabled)return;
  const row=button.closest('.workload-editor'),recipe=row.querySelector('[name=recipe]').selectedOptions[0];if(!adjustable(recipe))return;
  const group=row.querySelector('.gpu-choices');let count=group.children.length;
  const {next,previous}=gpuLimits(recipe,count);
  if(button.matches('.add-gpu')){if(next===undefined)return;count=next;}
  else{if(previous===undefined)return;button.closest('.gpu-choice').remove();count=previous;}
  gpus(row,count,false);refreshGpus();error(row,'');
  if(button.matches('.add-gpu'))group.lastElementChild.querySelector('[role=combobox]').focus();else row.querySelector('.add-gpu').focus();
 });
 function destination(fields){
  const target=fields.querySelector('.moonlight-target').value;
  const message=fields.querySelector('.moonlight-status');
  message.parentElement.hidden=target==='external';
  message.textContent=fields.querySelector('.moonlight-target').selectedOptions[0]?.dataset.missing?'The saved desktop is unavailable. Its selection is preserved.':message.dataset.summary||'';
  for(const group of fields.querySelectorAll('.moonlight-grid')){
   group.hidden=group.matches('.moonlight-external')?target!=='external':target==='picker';
   for(const control of group.querySelectorAll('input,select')){
    control.disabled=group.hidden;
    control.required=!group.hidden&&control.dataset.moonlight!=='bitrate';
   }
  }
 }
 let pendingDirectory;
 async function refreshServers(fields){
  const select=fields.querySelector('.moonlight-target'),status=fields.querySelector('.moonlight-status'),button=fields.querySelector('.moonlight-refresh');
  if(button.disabled)return;
  button.disabled=true;status.textContent='Checking linked servers…';
  try{
   pendingDirectory??=(window.xurFetch??window.fetch)('/api/links').then(async r=>{
    const data=await r.json();if(!r.ok)throw Error(data.error);return data;
   }).finally(()=>{pendingDirectory=null;});
   const {servers}=await pendingDirectory;
   const selected=select.value,options=[...select.options].slice(0,2);
   let ready=0;
   for(const server of servers){
    for(const desktop of server.desktops){
     const key=server.id+'/'+desktop.id;
     const option=new Option(server.name+' / '+desktop.name+(desktop.state==='Ready'?'':' ('+desktop.state+')'),key);
     option.disabled=desktop.state!=='Ready'&&key!==selected;
     if(desktop.state==='Ready')ready++;
     options.push(option);
    }
   }
   const missing=selected&&!options.some(o=>o.value===selected);
   if(missing){const saved=new Option('Saved linked desktop (unavailable)',selected);saved.dataset.missing='true';options.push(saved);}
   select.replaceChildren(...options);select.value=selected;
   status.dataset.summary=!servers.length?'Link a server to see its shared desktops.':
    ready?ready+' linked desktop'+(ready===1?' is':'s are')+' ready. Xur handles pairing.':'No linked desktops are ready. Check sharing and load a remote workstation.';
     destination(fields);
  }catch(e){status.dataset.summary=status.textContent='Could not refresh linked servers. Check Links or choose an external server.';}
  finally{button.disabled=false;}
 }
 function moonlight(row,active){
  const fields=row.querySelector('.moonlight-settings');
  fields.hidden=fields.disabled=!active;
  if(active){destination(fields);refreshServers(fields);}
 }
 rows.addEventListener('click',e=>{if(e.target.matches('.moonlight-refresh'))refreshServers(e.target.closest('fieldset'));});
 rows.addEventListener('change',e=>{if(e.target.matches('.moonlight-target'))destination(e.target.closest('fieldset'));});
 function servingContext(row){
  const engine=row.querySelector('.catalog-engine').value;
  const transcription=row.querySelector('[name=recipe]').selectedOptions[0]?.dataset.transcription==='true';
  const field=row.querySelector('.model-context');
  field.hidden=transcription||!['llama.cpp','vLLM','QEngine'].includes(engine);
  if(field.hidden)field.querySelector('input').value='';
  row.querySelector('.transcription-context').hidden=!transcription;
 }
 function filterRecipes(row){
  const engine=row.querySelector('.catalog-engine').value,select=row.querySelector('[name=recipe]'),station=engine==='Workstation',seat=usesSeat(engine);
  const folders=row.querySelector('.network-folder-choices');if(folders){folders.hidden=seat||engine==='XLeRobot';folders.querySelectorAll('input').forEach(input=>input.disabled=folders.hidden||input.dataset.readonly==='true');}
  row.querySelector('.recipe-label').textContent=station?'Workstation':engine==='Unsloth'?'Unsloth server':engine==='Podman'?'Container':engine==='XLeRobot'?'Robot':'Model';
  row.querySelector('.container-library-link').hidden=engine!=='Podman';
  row.querySelector('.unsloth-link').hidden=engine!=='Unsloth';
  row.querySelector('.qengine-help').hidden=engine!=='QEngine';
  row.querySelector('.audio-link').hidden=engine!=='audio.cpp';
  row.querySelector('.recipe-choice').hidden=seat;row.querySelector('.station-devices').hidden=!seat;
  const devices=row.querySelector('.station-devices');
  devices.open=station||!!devices.querySelector(':scope > [role=alert],.station-controller:checked,.station-usb:checked');
  row.toggleAttribute('data-client',streamingClient(engine));
  row.querySelector('.station-primary-label').textContent=streamingClient(engine)?'Primary client':'Primary workstation';
  for(const control of row.querySelectorAll('[name=stationUser],[name=stationName],[name=stationId]'))control.disabled=!station;
  const primary=row.querySelector('.station-primary');primary.disabled=!seat;if(!seat)primary.checked=false;seatChoice(row,seat);
  row.querySelector('.station-user-choice').hidden=!station||!!row.querySelector('[name=stationId]').value;row.querySelector('.station-new-name').hidden=!station||!!row.querySelector('[name=stationId]').value;row.querySelector('.station-identity-choice').hidden=!station;
  select.dataset.placeholder=station?'Search workstations…':engine==='Unsloth'?'Search Unsloth…':engine==='Podman'?'Search containers…':engine==='XLeRobot'?'Search robots…':'Search models…';
  for(const option of select.options){
   option.hidden=!!option.value&&(seat?option.dataset.kind!==engine:option.dataset.engine!==engine||usesSeat(option.dataset.kind));
   if(!option.value)option.textContent=station?'Select workstation':engine==='Unsloth'?'Select Unsloth':engine==='Podman'?'Select container':engine==='XLeRobot'?'Select robot':'Select model';
  }
  if(select.selectedOptions[0]?.hidden)select.value='';
  if((seat||engine==='Unsloth') && !select.value)select.value=[...select.options].find(o=>o.value&&!o.hidden)?.value??'';
  servingContext(row);
  moonlight(row,engine==='Moonlight');
  const steam=row.querySelector('.steam-link-settings');
  steam.hidden=steam.disabled=engine!=='SteamLink';
  select.dispatchEvent(new CustomEvent('choices-changed'));
 }
 function savedModelOptions(row){
  const saved=row.querySelector('[name=recipe]').selectedOptions[0];
  if(saved?.dataset.repository)modelOptions(row,saved.dataset.repository,saved);
 }
 function initialize(row){filterRecipes(row);row.querySelectorAll('select:not([data-moonlight],.seat-picker)').forEach(enhance);gpus(row);savedModelOptions(row);}
 rows.querySelectorAll('.workload-editor').forEach(initialize);refreshGpus();
 async function modelOptions(row,model,saved){
  const select=row.querySelector('[name=recipe]'),engine=row.querySelector('.catalog-engine').value,version=String(++counter);row.dataset.request=version;
  const group=row.querySelector('.model-options');group.replaceChildren();
  if(!saved){row.querySelector('.gpu-choices').replaceChildren();error(row,'Loading model options…');}
  try{
   const query=new URLSearchParams({model,engine});if(saved)query.set('revision',saved.dataset.revision);
   const options=await api('options?'+query);if(row.dataset.request!==version)return;
   const h3=Array.isArray(options.h3GpuCounts);
   if(saved&&!options.ngram&&!h3)return;
   const variantLabel=document.createElement('label');variantLabel.append(h3?'Video task':'Model format');const variant=document.createElement('select');variant.dataset.placeholder=h3?'Search tasks…':'Search formats…';
   const size=bytes=>(bytes/1024**3).toFixed(1)+' GiB';
   for(const v of options.variants)variant.add(new Option(v.name+' · '+size(v.bytes)+(options.ngram||h3?' download':''),v.id));variantLabel.append(variant);
   if(h3&&saved)variant.value=saved.dataset.videoTask;
   const deviceLabel=document.createElement('label');deviceLabel.append('Run on');const device=document.createElement('select');device.dataset.placeholder='Search devices…';
   if(h3){
    device.add(new Option('Automatic','Auto'));
    // A saved allocation stays visible if hardware has since been removed.
    const savedCount=saved?.dataset.vendor==='NVIDIA'?Number(saved.dataset.gpus):null;
    for(const count of new Set([1,...options.h3GpuCounts,...(savedCount?[savedCount]:[])])){
     const option=new Option(count+' NVIDIA GPU'+(count===1?'':'s'),'NVIDIA-'+count);
     option.dataset.gpuCount=count;device.add(option);
    }
    device.add(new Option('AMD GPUs','AMD'));
    if(saved)device.value=savedCount?'NVIDIA-'+savedCount:saved.dataset.vendor;
   }else{
    for(const [value,label] of [['Auto','Automatic'],['CPU','CPU'],['NVIDIA','NVIDIA GPUs'],['AMD','AMD GPUs'],['Intel','Intel GPUs']])device.add(new Option(label,value));
    if(saved)device.value=saved.dataset.vendor;
   }
   deviceLabel.append(device);group.append(variantLabel);enhance(variant);
   if(engine==='QEngine')device.value='NVIDIA';
   else if(engine!=='llama.cpp'){group.append(deviceLabel);enhance(device);}
   if(h3){
    const note=document.createElement('small');
    function updateVideoTask(){
     const disk=variant.value==='fl2va-disk';
     for(const option of device.options){
      const count=Number(option.dataset.gpuCount);
      option.disabled=disk?option.value!=='Auto'&&count!==1:
       !!count&&!options.h3GpuCounts.includes(count)&&!option.selected;
     }
     if(device.selectedOptions[0].disabled){device.value='Auto';device.dispatchEvent(new CustomEvent('catalog-resolved'));}
     note.textContent='H3 runs code from the selected MiniMax checkpoint. '+(disk?
      'One NVIDIA GPU reads weights on demand. Use a local SSD and lossless quality.':
      'Allow 200 GiB free system RAM for two or four NVIDIA GPUs. Four GPUs process one video in two pairs. For less RAM, choose FL2VA from disk. AMD Instinct needs room for the full model in VRAM.');
    }
    variantLabel.append(note);variant.addEventListener('change',updateVideoTask);updateVideoTask();
   }
   let placement,detail,applyPlacement;
   function updatePlacement(deviceChanged=false){
    if(!placement)return;
    const disk=placement.options[1];disk.disabled=!options.ngram.diskDevices.includes(device.value);
    if(deviceChanged&&disk.disabled)placement.value='ram';
    detail.textContent=size(options.ngram.bytes)+(placement.value==='disk'?' read on demand from the download location. A local SSD reduces read latency.':' in system RAM.')+
     ' '+size(options.variants[0].bytes-options.ngram.bytes)+' of other model weights before runtime overhead.';
   }
   if(options.ngram){
    const label=document.createElement('label');label.append('N-gram table');
    placement=document.createElement('select');placement.add(new Option('System RAM (default)','ram'));placement.add(new Option('Read from model files (SSD recommended)','disk'));
    placement.value=saved?.dataset.ngram||'ram';
    detail=document.createElement('small');detail.id='ngram-size-'+version;placement.setAttribute('aria-label','N-gram table');placement.setAttribute('aria-describedby',detail.id);
    label.append(placement,detail);group.append(label);updatePlacement();
    placement.addEventListener('change',()=>{updatePlacement();resolve();});
    if(saved&&!saved.dataset.ngram){
     // Older recipes retain their original GPU allocation until the user applies placement.
     applyPlacement=document.createElement('button');applyPlacement.type='button';applyPlacement.className='secondary';
     applyPlacement.textContent='Apply n-gram placement';applyPlacement.addEventListener('click',resolve);group.append(applyPlacement);
    }
   }
   let resolveVersion=0;
   async function resolve(){
    const revision=++resolveVersion;row.dataset.resolving='true';error(row,'Preparing model…');
    if(![...select.options].some(o=>o.value==='hub:'+model)){
     const remote=new Option(model,'hub:'+model);Object.assign(remote.dataset,{engine,remote:'true'});select.add(remote);
    }
    select.value='hub:'+model;
    try{
     const gpuCount=Number(device.selectedOptions[0]?.dataset.gpuCount)||undefined;
     const vendor=gpuCount?'NVIDIA':engine==='llama.cpp'?'CPU':device.value;
     const recipe=await api('resolve',{model,revision:options.revision,variant:variant.value,engine,device:vendor,ngramPlacement:placement?.value,gpuCount});if(revision!==resolveVersion||row.dataset.request!==version)return;
     let option=[...select.options].find(o=>o.value===recipe.id);if(!option){option=new Option(recipe.name,recipe.id);select.add(option);}
     const count=engine==='llama.cpp'?row.querySelectorAll('.gpu-choices select').length:recipe.gpuCount;
     Object.assign(option.dataset,{engine,kind:recipe.kind,gpus:count,vendor:recipe.vendor,memory:recipe.memoryMiB});select.value=recipe.id;
     if(engine==='QEngine')Object.assign(option.dataset,{minGpus:options.qEngine.minGpus,maxGpus:options.qEngine.maxGpus,memoryByCount:options.qEngine.memoryByCount});
     if(engine==='vLLM')Object.assign(option.dataset,{repository:model,revision:options.revision,ngram:placement?.value||'',transcription:recipe.isTranscription===true});
     if(h3)Object.assign(option.dataset,{repository:model,revision:options.revision,videoTask:variant.value});
     applyPlacement?.remove();
     // Restore the displayed selection without triggering another metadata fetch.
     select.dispatchEvent(new CustomEvent('catalog-resolved'));servingContext(row);gpus(row);refreshGpus();error(row,'');
    }catch(e){if(revision===resolveVersion&&row.dataset.request===version)error(row,e.message);}
    finally{if(revision===resolveVersion&&row.dataset.request===version)delete row.dataset.resolving;}
   }
   variant.addEventListener('change',resolve);device.addEventListener('change',()=>{updatePlacement(true);resolve();});
   if(!saved)await resolve();
  }catch(e){if(row.dataset.request===version)error(row,e.message);}
 }
 form.addEventListener('change',event=>{
  const row=event.target.closest('.workload-editor');if(!row)return;
  if(event.target.matches('.seat-picker')){error(row,'');seatChoice(row,true);refreshGpus();}
  if(event.target.matches('.gpu-choices select')){event.target.dataset.cleared=String(!event.target.value);refreshGpus();}
  if(event.target.matches('.station-primary')){
   if(event.target.checked)rows.querySelectorAll('.station-primary').forEach(input=>{if(input!==event.target)input.checked=false;});
   for(const row of rows.children)usbChoices(row);
  }
  if(event.target.matches('.station-primary,.station-controller,.station-usb'))seatIssues();
  if(event.target.name==='stationId'){
   row.querySelector('.station-user-choice').hidden=!!event.target.value;row.querySelector('.station-new-name').hidden=!!event.target.value;
   const option=event.target.selectedOptions[0];row.querySelector('[name=stationName]').value=option.dataset.name||'';
   const user=row.querySelector('[name=stationUser]');const value=option.dataset.user||'temporary';
   if(value==='legacy'&&![...user.options].some(o=>o.value===value))user.add(new Option('Existing workstation user','legacy'));
   user.value=value;user.dispatchEvent(new CustomEvent('choices-changed'));
  }
  if(event.target.matches('.catalog-engine')){
   row.dataset.request=String(++counter);delete row.dataset.resolving;
   const select=row.querySelector('[name=recipe]');select.value='';
   select.querySelectorAll('[data-remote]').forEach(option=>option.remove());
   const gpu=row.querySelector('.gpu-choices select');
   if(streamingClient(event.target.value) && gpu?.selectedOptions[0]?.dataset.connected==='false')gpu.value='';
   row.querySelector('.model-options').replaceChildren();error(row,'');filterRecipes(row);gpus(row);refreshGpus();
   if(usesSeat(event.target.value))defaultPrimary(row);
  }
  if(event.target.name==='recipe'){
   servingContext(row);
   if(event.target.value.startsWith('hub:'))modelOptions(row,event.target.value.slice(4));
   else{row.dataset.request=String(++counter);delete row.dataset.resolving;row.querySelector('.model-options').replaceChildren();error(row,'');gpus(row);refreshGpus();savedModelOptions(row);}
  }
 });
 form.addEventListener('submit',async event=>{
  if(!finishRename(true)){event.preventDefault();return;}
  seatIssues();
  const issue=rows.querySelector('.seat-issue:not([hidden])');
  if(issue){event.preventDefault();issue.focus();return;}
  const selected=new Set();
  for(const row of rows.children)for(const select of row.querySelectorAll('.gpu-choices select')){
   if(!select.value||select.selectedOptions[0]?.hidden||selected.has(select.value)){
    event.preventDefault();
    const seat=selectedSeat(row);
    error(row,seat?'This seat needs an available display GPU. Edit the seat or choose another.':'Select a different compatible GPU for each GPU row.');
    (seat?row.querySelector('.seat-picker'):select.nextElementSibling.querySelector('[role=combobox]')).focus();return;
   }
   selected.add(select.value);
  }
  const unresolved=[...rows.children].find(row=>row.dataset.resolving||row.querySelector('[name=recipe]').value.startsWith('hub:'));
  if(unresolved){event.preventDefault();error(unresolved,'Choose a model format that can run on this machine before saving.');return;}
  if(![...rows.children].some(selectedSeat))return;
  event.preventDefault();
  const message=form.querySelector('.profile-save-error'),submit=form.querySelector('.action-bar button');
  if(submit.disabled)return;
  submit.disabled=true;message.hidden=true;
  try{
   const response=await (window.xurFetch??window.fetch)(form.action,{method:'POST',body:new URLSearchParams(new FormData(form)),headers:{Accept:'application/json'}});
   if(response.status===204){location.assign('/profiles');return;}
   message.textContent=(await response.json()).error||'Could not save this profile.';
  }catch{message.textContent='Could not confirm the save. Check the connection and try again.';}
  submit.disabled=false;message.hidden=false;message.focus();
 });
 form.addEventListener('click',event=>{if(event.target.matches('.remove-workload')){event.target.closest('.workload-editor').remove();renumber();refreshGpus();}});
 document.querySelector('#add-workload').addEventListener('click',()=>{
  const row=template.cloneNode(true);row.querySelector('[name=workloadId]').value='';row.querySelectorAll('.network-folder-choices input').forEach(input=>{input.checked=false;if(input.type==='hidden')input.remove();});row.querySelector('[name=stationId]').value='';row.querySelector('[name=stationName]').value='';row.querySelectorAll('.station-devices input').forEach(input=>input.checked=false);row.querySelector('[name=recipe]').value='';row.querySelector('.catalog-engine').value='Workstation';row.querySelector('[name=stationUser] option[value=legacy]')?.remove();row.querySelector('[name=stationUser]').value='temporary';
  const fields=row.querySelector('.moonlight-settings');
  const defaults={target:'picker',host:'',port:'47989',app:'Desktop',resolution:'1920x1080',fps:'60',bitrate:''};
  row.querySelector('.steam-link-settings input').checked=false;row.querySelector('.seat-picker').value='';
  fields.querySelectorAll('[data-moonlight]').forEach(control=>control.value=defaults[control.dataset.moonlight]);
  row.querySelector('.gpu-choices').replaceChildren();row.querySelector('.model-options').replaceChildren();rows.append(row);initialize(row);defaultPrimary(row);renumber();refreshGpus();
  row.querySelector('.catalog-engine').nextElementSibling.querySelector('[role=combobox]').focus();
 });
})();
