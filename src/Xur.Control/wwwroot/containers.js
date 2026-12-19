(()=>{
 const form=document.querySelector('#container-form');if(!form)return;
 const csrf=form.querySelector('[name=__RequestVerificationToken]').value,volumeRows=document.querySelector('#container-volumes'),jobs=document.querySelector('#container-jobs'),error=document.querySelector('#container-error'),submit=document.querySelector('#prepare-container');
 let volumes=[],history=new Map(),loaded=false;
 const e=(tag,text)=>{const node=document.createElement(tag);if(text)node.textContent=text;return node;};
 async function api(path,body){const r=await (window.xurFetch ?? window.fetch)('/api/'+path,body?{method:'POST',headers:{'Content-Type':'application/json','RequestVerificationToken':csrf},body:JSON.stringify(body)}:{});const value=await r.json();if(!r.ok)throw Error(value.error||'Request failed');return value;}
 form.elements.source.addEventListener('change',()=>{document.querySelector('#container-image').hidden=form.elements.source.value!=='image';document.querySelector('#container-build').hidden=form.elements.source.value!=='build';});
 form.elements.vendor.addEventListener('change',()=>document.querySelector('#container-gpu-count').hidden=form.elements.vendor.value==='CPU');
 api('container-volumes').then(v=>volumes=v).catch(()=>{});
 document.querySelector('#add-container-volume').addEventListener('click',()=>{
  const row=e('div');row.className='container-volume-row';
  const choose=e('select');choose.className='volume-choice';choose.add(new Option('New volume',''));volumes.forEach(v=>choose.add(new Option(v.name,v.id)));
  const name=e('input');name.className='volume-name';name.required=true;name.maxLength=80;name.value='Container data';
  const destination=e('input');destination.className='volume-destination';destination.required=true;destination.value='/data';
  for(const [title,input] of [['Volume',choose],['Name',name],['Mount in container',destination]]){const label=e('label',title);label.append(input);row.append(label);}
  choose.addEventListener('change',()=>{name.disabled=!!choose.value;if(choose.value)name.value=volumes.find(v=>v.id===choose.value).name;});
  const remove=e('button','Remove');remove.type='button';remove.className='secondary';remove.onclick=()=>row.remove();row.append(remove);volumeRows.append(row);
 });
 form.addEventListener('submit',async event=>{
  event.preventDefault();submit.disabled=true;error.hidden=true;
  try{
   const command=form.elements.command.value.trim()?JSON.parse(form.elements.command.value):[];
   if(!Array.isArray(command)||command.some(v=>typeof v!=='string'))throw Error('Command must be a JSON array of strings.');
   const environment={};for(const line of form.elements.environment.value.split('\n').filter(l=>l.trim())){const at=line.indexOf('=');if(at<1)throw Error('Environment needs NAME=value on each line.');environment[line.slice(0,at).trim()]=line.slice(at+1);}
   const files=[];for(const file of form.elements.files.files)files.push({name:file.name,content:await file.text()});
   const body={name:form.elements.name.value, image:form.elements.source.value==='image'?form.elements.image.value:null,dockerfile:form.elements.source.value==='build'?form.elements.dockerfile.value:null,files:form.elements.source.value==='build'?files:[],vendor:form.elements.vendor.value,gpuCount:form.elements.vendor.value==='CPU'?0:Number(form.elements.gpuCount.value),port:Number(form.elements.port.value),healthPath:form.elements.healthPath.value,command,environment,volumes:[...volumeRows.children].map(row=>({volume:row.querySelector('.volume-choice').value||null,name:row.querySelector('.volume-name').value,destination:row.querySelector('.volume-destination').value}))};
   await api('container-jobs',body);jobs.parentElement.open=true;if(!window.xurLive)await showJobs();jobs.scrollIntoView({block:'nearest'});
  }catch(e){error.textContent=e.message;error.hidden=false;submit.disabled=false;}
 });
 function jobRow(job,open){
  const article=e('article'),details=e('details'),log=e('pre');
  article.className='panel container-job';
  article.append(e('h3',job.stage),details);
  details.append(e('summary','Logs'),log);
  let requested=false;
  details.addEventListener('toggle',async()=>{
   if(!details.open||requested)return;
   requested=true;log.textContent='Loading logs…';
   try{
    const rows=await api('container-jobs?id='+encodeURIComponent(job.id));
    const match=rows.find(row=>row.id===job.id);
    log.textContent=match?(match.log||'No log output yet.'):'This job is no longer available.';
   }catch{requested=false;log.textContent='Could not load logs. Close and reopen to retry.';}
  });
  details.open=open;
  if(job.stage==='Ready'){const link=e('a','Select in a profile');link.href='/profiles';article.append(link);}
  return {job,article,details};
 }
 async function showJobs(snapshot){
  const unavailable='Container status unavailable.';
  try{
   const list=snapshot===undefined?await api('jobs?kind=container-prepare'):snapshot;
   if(!list)throw Error(unavailable);
   if(error.textContent===unavailable)error.hidden=true;
   submit.disabled=list.some(j=>j.busy);
   if(loaded&&list.some(j=>j.stage==='Ready'&&history.get(j.id)?.job.stage!=='Ready')){location.reload();return;}
   const next=new Map();
   for(const job of list){
    const prior=history.get(job.id);
    const unchanged=prior&&prior.job.stage===job.stage&&prior.job.updated===job.updated;
    next.set(job.id,unchanged?prior:jobRow(job,prior?.details.open??false));
   }
   loaded=true;history=next;
   jobs.replaceChildren(...Array.from(history.values(),row=>row.article));
  }catch(e){error.textContent=e.message;error.hidden=false;}
 }
 if(window.xurLive)window.xurLive.watch('jobs',showJobs);else showJobs();
})();
