(()=>{
 const page=document.getElementById('t3-code-page');if(!page)return;
 const csrf=page.querySelector('[name=__RequestVerificationToken]').value;
 const error=document.getElementById('t3-setup-error'),modelStatus=document.getElementById('t3-models-status'),modelList=document.getElementById('t3-model-list');
 const origin=new URL(location.href);origin.protocol='http:';origin.port='3773';origin.pathname='/settings/providers';origin.search='';origin.hash='';
 const cards=[...page.querySelectorAll('[data-provider]')],flows=new Map(),follow=new Map(),busy=new Set();
 let running=false,modelsBusy=false,connecting=false,previous='';
 const active=s=>['Starting','Installing','Waiting','Verifying','Checking'].includes(s);
 const el=(tag,text,cls)=>{const n=document.createElement(tag);if(text!=null)n.textContent=text;if(cls)n.className=cls;return n;};
 function providerUrl(id){const url=new URL(origin);url.searchParams.set('instanceId',id);return url.href;}
 page.querySelectorAll('.t3-provider-link').forEach(a=>a.href=providerUrl(a.dataset.instance));
 async function api(path,body){
  const response=await (window.xurFetch??fetch)('/api/t3-code/'+path,body?{method:'POST',headers:{'Content-Type':'application/json','RequestVerificationToken':csrf},body:JSON.stringify(body)}:{});
  const data=await response.json();if(!response.ok)throw Error(data.error||'Setup unavailable. Check the workload and retry.');return data;
 }
 function fail(e){error.textContent=e.message;error.hidden=false;}
 function auth(card,data){
  const area=card.querySelector('.t3-auth'),provider=card.dataset.provider;
  // Preserve a code being typed when receiving an unchanged interaction.
  const signature=JSON.stringify([data.flowId,data.state,data.url,data.deviceCode,data.needsCode,data.needsCallback,data.providerInstanceId]);
  if(area.dataset.signature===signature)return;area.dataset.signature=signature;area.replaceChildren();area.hidden=!active(data.state)&&data.state!=='Succeeded';
  if(data.url){
   const url=new URL(data.url),allowed=provider==='codex'?['auth.openai.com']:['claude.com','claude.ai','platform.claude.com','console.anthropic.com'];
   if(url.protocol!=='https:'||!allowed.includes(url.hostname)||url.username||url.password)throw Error('The provider returned an unexpected sign-in address.');
   const link=el('a','Open '+(provider==='codex'?'ChatGPT':'Claude')+' sign-in','button secondary');link.href=url.href;link.target='_blank';link.rel='noopener noreferrer';area.append(link);
  }
  if(data.deviceCode)area.append(el('p','Enter this code on the provider’s site:'),el('code',data.deviceCode),el('p','If prompted, enable device-code login in ChatGPT security settings.'));
  if(data.needsCallback)area.append(el('p','After signing in, the localhost page may fail to load. Copy its full address from your browser and paste it below.'));
  if(data.needsCode||data.needsCallback){
   const form=el('form'),label=el('label',data.needsCallback?'Localhost callback URL':'One-time Claude sign-in code'),input=el('input');input.name='code';input.autocomplete='off';input.spellcheck=false;input.maxLength=data.needsCallback?8192:2048;input.required=true;label.append(input);
   const submit=el('button','Complete sign-in');submit.type='submit';form.append(label,submit);
   form.onsubmit=async e=>{e.preventDefault();const code=input.value.trim();input.value='';submit.disabled=true;await action(card,'respond',{flowId:data.flowId,code});};area.append(form);
  }
  if(active(data.state)&&data.state!=='Installing'&&data.state!=='Checking'){
   const cancel=el('button','Cancel sign-in','quiet');cancel.type='button';cancel.onclick=()=>action(card,'cancel',{flowId:data.flowId});area.append(cancel);
  }
  if(data.state==='Succeeded'){
   const link=el('a','Continue in T3');link.href=providerUrl(data.providerInstanceId||card.querySelector('.t3-provider-link')?.dataset.instance||provider);link.target='_blank';link.rel='noopener noreferrer';area.append(link);
  }
 }
 const gh=page.querySelector('[data-provider="gh"]');
 const ghCode=gh.querySelector('#t3-gh-code'),ghCopy=gh.querySelector('#t3-gh-copy');
 ghCopy.onclick=async()=>{
  try{await navigator.clipboard.writeText(ghCode.textContent);ghCopy.textContent='Copied';}
  catch{const range=document.createRange();range.selectNodeContents(ghCode);const selection=getSelection();selection.removeAllRanges();selection.addRange(range);ghCopy.textContent='Code selected';}
 };
 gh.querySelector('#t3-gh-cancel').onclick=()=>action(gh,'cancel',{flowId:flows.get('gh')});
 function renderGithub(data){
  const signingIn=data.state==='Waiting'||(data.state==='Starting'&&gh.dataset.setupAction==='login');
  const connected=data.state==='Signed in';
  const state=gh.querySelector('.t3-provider-status');
  state.textContent=connected?'Connected':data.state==='Waiting'?'Awaiting approval':data.state;
  state.classList.toggle('running',connected);
  state.classList.toggle('pending',signingIn);
  const note=gh.querySelector('#t3-gh-note');
  note.hidden=signingIn&&!!data.deviceCode;
  note.textContent=connected?'Your GitHub account is ready for gh commands in T3 Code.':
   data.state==='Signed out'?'Connect your GitHub account to run gh commands in T3 Code.':data.message;
  gh.querySelector('#t3-gh-actions').hidden=signingIn;
  gh.querySelector('.t3-auth').hidden=!signingIn;
  gh.querySelector('#t3-gh-device').hidden=!data.deviceCode;
  gh.querySelector('#t3-gh-open').hidden=!data.deviceCode;
  gh.querySelector('#t3-gh-cancel').disabled=!signingIn;
  if(ghCode.textContent!==(data.deviceCode||''))ghCopy.textContent='Copy code';
  ghCode.textContent=data.deviceCode||'';
  ghCopy.disabled=!data.deviceCode;
 }
 function render(card,data){
  const providerLink=card.querySelector('.t3-provider-link');
  if(providerLink&&data.providerInstanceId){providerLink.dataset.instance=data.providerInstanceId;if(running)providerLink.href=providerUrl(data.providerInstanceId);}
  card.querySelector('.t3-provider-status').textContent=data.state+' · '+data.message;
  const login=card.querySelector('[data-action="login"]');
  if(login){
   const signedIn=data.state==='Signed in'||(data.state==='Succeeded'&&['login','login-browser'].includes(card.dataset.setupAction));
   login.classList.toggle('quiet',signedIn);
   login.textContent=signedIn?'Sign in again':card.dataset.provider==='codex'?'Sign in with device code':card.dataset.provider==='gh'?'Sign in with GitHub':'Sign in with Claude';
  }
  const provider=card.dataset.provider,flow=data.flowId&&active(data.state)?data.flowId:undefined;
  if(flows.get(provider)!==flow){
   follow.get(provider)?.();follow.delete(provider);flows.delete(provider);
   if(flow){
    flows.set(provider,flow);
    follow.set(provider,window.xurLive?.watch('setup:'+provider+':'+flow,(state,failed)=>{
     if(!running||busy.has(provider)||flows.get(provider)!==flow)return;
     if(failed){fail(Error('Could not refresh sign-in progress. Retry setup if the session expired.'));return;}
     render(card,state);
    }));
   }
  }
  card.querySelectorAll('[data-action]').forEach(b=>b.disabled=!running||active(data.state)||busy.has(card.dataset.provider)||(['login','login-browser'].includes(b.dataset.action)&&data.state==='Missing'));
  card.querySelectorAll('[data-action="install"]').forEach(b=>b.hidden=data.state!=='Missing'&&data.state!=='Failed');
  card.dataset.state=data.state;
  if(card===gh)renderGithub(data);else auth(card,data);
 }
 async function action(card,operation,extra={}){
  const provider=card.dataset.provider;if(busy.has(provider)||!running)return;busy.add(provider);const actionError=card.querySelector('.t3-gh-error')||error;actionError.hidden=true;
  if(['install','login','login-browser'].includes(operation))card.dataset.setupAction=operation;
  if(operation!=='status')card.querySelectorAll('button').forEach(b=>b.disabled=true);
  try{const data=await api('setup',{action:operation,provider,...extra});busy.delete(provider);render(card,data);}
  catch(e){busy.delete(provider);
   if(card===gh&&extra.flowId)render(card,{state:'Unavailable',message:'Check the connection or start sign-in again.'});
   actionError.textContent=e.message;actionError.hidden=false;card.querySelectorAll('button').forEach(b=>b.disabled=!running);}
 }
 cards.forEach(card=>card.querySelectorAll('[data-action]').forEach(b=>b.onclick=()=>action(card,b.dataset.action)));
 async function localStatuses(group,force){
  if(!group.length)return;
  const providers=group.map(c=>c.dataset.provider);
  providers.forEach(p=>busy.add(p));
  try{
   const results=await api('setup',{action:'statuses',providers,refresh:force});
   for(const card of group){
    const name=card.dataset.provider;busy.delete(name);
    if(running)render(card,results.find(s=>s.provider===name));
   }
  }catch(e){fail(e);}
  finally{providers.forEach(p=>busy.delete(p));}
 }
 async function refresh(snapshot,force=false){
  try{
   const status=snapshot===undefined?await api('status'):snapshot;if(!status)throw Error('T3 status unavailable.');running=status.state==='Running';document.getElementById('t3-setup-stopped').hidden=running;
   page.querySelectorAll('.t3-provider-link').forEach(a=>{a.setAttribute('aria-disabled',String(!running));a.tabIndex=running?0:-1;if(running)a.href=providerUrl(a.dataset.instance);else a.removeAttribute('href');});
   if(!running){cards.forEach(c=>render(c,{state:'Stopped',message:'Enable T3 Code to continue.'}));return;}
   // gh auth status contacts GitHub. Recheck settled accounts only on request.
   const due=cards.filter(c=>c!==gh||!['Signed out','Signed in','Unverified','Cancelled','Failed'].includes(c.dataset.state));
   const local=due.filter(c=>c!==gh&&!flows.has(c.dataset.provider)&&!busy.has(c.dataset.provider));
   await Promise.all([localStatuses(local,force),...due.filter(c=>!local.includes(c)).map(c=>action(c,'status',flows.has(c.dataset.provider)?{flowId:flows.get(c.dataset.provider)}:{}))]);
  }catch(e){running=false;cards.forEach(c=>render(c,{state:'Unavailable',message:'Check the T3 workload and retry.'}));fail(e);}
 }
 const openCodeList=document.getElementById('t3-opencode-models'),reconnect=document.getElementById('t3-opencode-reconnect');
 function openCode(data){
  const entries=data.openCode||[],status=data.status;
  modelStatus.textContent=!running?'Enable T3 Code to use OpenCode.':status&&status.state!=='Succeeded'?status.message:
   entries.length?entries.length+' running '+(entries.length===1?'model':'models')+' · Updates automatically':'No running language models.';
  reconnect.hidden=!running||status?.state!=='Revoked'||!entries.length;
  page.querySelector('[data-provider="opencode"] .t3-provider-link').hidden=!running||!entries.length||status?.state!=='Succeeded';
  openCodeList.replaceChildren(...entries.map(model=>el('li',model.name+(model.contextTokens?' · '+model.contextTokens.toLocaleString()+' tokens':''))));
 }
 reconnect.onclick=async()=>{
  reconnect.disabled=true;
  try{
   const state=await api('connect',{harness:'opencode',workloadId:'',modelId:'',origin:location.origin});
   modelStatus.textContent=state.message;reconnect.hidden=state.state==='Succeeded';
  }catch(e){fail(e);}finally{reconnect.disabled=false;}
 };
 let pendingModels;
 function flushModels(){
  if(pendingModels!==undefined&&!modelsBusy&&!connecting&&!modelList.contains(document.activeElement))models(pendingModels);
 }
 modelList.addEventListener('focusout',()=>requestAnimationFrame(flushModels));
 async function models(snapshot){
  if(snapshot)openCode(snapshot);
  if(modelsBusy||connecting||modelList.contains(document.activeElement)){
   if(snapshot!==undefined)pendingModels=snapshot;
   return;
  }
  pendingModels=undefined;modelsBusy=true;
  try{
   const data=snapshot===undefined?await api('models'):snapshot;if(!data)throw Error('Models unavailable.');
   if(snapshot===undefined)openCode(data);
   const signature=JSON.stringify([data.models,data.connections,running]);if(signature===previous)return;previous=signature;modelList.replaceChildren();
   if(!data.models.length)modelList.append(el('p','No local language models. Add one to a profile first.'));
   for(const model of data.models){
    const row=el('article',null,'t3-model'),name=el('h3',model.name),state=el('p',model.state+' · '+model.engine);row.append(name,state);
    if(model.profiles.length)row.append(el('p','Profiles: '+model.profiles.join(', '),'secondary-text'));
    if(model.error)row.append(el('p',model.error));
    if(model.state==='Ready'&&model.modelIds.length){
     const modelLabel=el('label','Served model'),select=el(model.modelIds.length===1?'input':'select');
     if(model.modelIds.length===1){select.value=model.modelIds[0];select.readOnly=true;}
     else for(const id of model.modelIds)select.add(new Option(id,id));
     modelLabel.append(select);
     const contextLabel=el('label','Context limit (tokens)'),context=el('input');context.type='number';context.min='1024';context.max='2097152';const contextHelp=el('small');contextLabel.append(context,contextHelp);
     function servingLimit(){const limit=model.contextLimits?.[select.value]||0;context.max=String(limit||2097152);context.required=!limit;context.value='';context.placeholder=limit?'Automatic · '+limit.toLocaleString():'Enter serving limit';contextHelp.textContent=limit?'Defaults to the running model’s '+limit.toLocaleString()+'-token serving limit. Change serving context in the profile editor and reload to increase it.':'This server did not report its context. Enter its configured serving limit.';}
     select.onchange=servingLimit;servingLimit();
     const button=el('button','Connect to Codex'),result=el('p');result.setAttribute('role','status');button.type='button';button.disabled=!running;
     const fields=el('div',null,'t3-model-fields');fields.append(modelLabel,contextLabel,button);row.append(fields,result);
     button.onclick=async()=>{
      if(connecting||!context.reportValidity())return;
      connecting=true;button.disabled=true;result.textContent='Checking compatibility from T3. This can take a few minutes…';
      try{const connection=await api('connect',{workloadId:model.workloadId,harness:'codex',modelId:select.value,origin:location.origin,contextTokens:Number(context.value)});
       result.textContent='Connected. In T3, refresh provider status and select this model. ';const link=el('a','Open model in T3');link.href=providerUrl(connection.id);link.target='_blank';link.rel='noopener noreferrer';result.append(link);
      }catch(e){result.textContent=e.message;}finally{connecting=false;button.disabled=!running;flushModels();}
     };
    }else{const link=el('a','Review profiles','button secondary');link.href='/profiles';row.append(link);}
    for(const connection of data.connections.filter(c=>c.workloadId===model.workloadId&&c.configured)){
     const link=el('a','Saved Codex connection · '+connection.modelId);link.href=providerUrl(connection.id);link.target='_blank';link.rel='noopener noreferrer';const p=el('p');p.append(link);row.append(p);
    }
    modelList.append(row);
   }
   const focus=new URL(location.href).searchParams.get('workload');if(focus){const index=data.models.findIndex(m=>m.workloadId===focus);if(index>=0)modelList.children[index]?.scrollIntoView({block:'nearest'});}
  }catch(e){previous='';modelList.replaceChildren();modelStatus.textContent=e.message;}finally{modelsBusy=false;flushModels();}
 }
 document.getElementById('t3-setup-refresh').onclick=()=>refresh(undefined,true);document.getElementById('t3-models-refresh').onclick=()=>{previous='';models();};
 if(window.xurLive){
  let latest;
  window.xurLive.watch('t3',async status=>{await refresh(status);if(latest)models(latest);});
  window.xurLive.watch('t3-models',snapshot=>{latest=snapshot;models(snapshot);});
 }else refresh().then(()=>models());
 window.addEventListener('pagehide',()=>{ghCode.textContent='';gh.querySelector('.t3-auth').hidden=true;page.querySelectorAll('.t3-provider .t3-auth').forEach(a=>{a.replaceChildren();delete a.dataset.signature;});});
 window.addEventListener('pageshow',event=>{if(event.persisted)refresh();});
})();
