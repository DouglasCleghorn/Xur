(() => {
 if(!document.querySelector('#model-lab'))return;
 const $=id=>document.getElementById(id),el=(tag,text,cls)=>{const n=document.createElement(tag);if(text!=null)n.textContent=text;if(cls)n.className=cls;return n;};
 const token=$('lab-token').querySelector('input').value,number=id=>Number($(id).value),fmt=(n,suffix='',digits=1)=>n==null?'Unknown':Number(n).toFixed(digits)+suffix;
 let targets=[],selectedRun=null,lastRender="",history=[],chatAbort=null,messages=[],stopRun;
 async function api(path,body){const r=await (window.xurFetch ?? window.fetch)(path,body===undefined?{}:{method:'POST',headers:{'Content-Type':'application/json',RequestVerificationToken:token},body:JSON.stringify(body)});const data=await r.json().catch(()=>({}));if(!r.ok)throw Error(data.error||'Request failed. Refresh and try again.');return data;}
 const target=()=>targets.find(t=>t.workload.id===$('lab-target').value);
 function controls(){const active=history.some(r=>['Running','Cancelling'].includes(r.state));$('bench-start').disabled=!target()||active;$('chat-send').disabled=!target()||!!chatAbort;$('lab-target').disabled=!!chatAbort;$('lab-refresh').disabled=!!chatAbort;$('chat-clear').disabled=!!chatAbort;}
 function targetInfo(){const t=target();$('lab-target-info').textContent=t?t.workload.recipe.engine+' · '+(t.workload.recipe.hub?.repository||t.workload.recipe.name)+' · '+t.workload.gpus.join(', '):'No ready text models. Load a llama.cpp, QEngine or vLLM workload in Profiles, then refresh.';controls();}
 async function loadTargets(){try{const previous=$('lab-target').value,oldInstance=target()?.instance.instanceId;targets=await api('/api/model-lab/targets');$('lab-target').replaceChildren(...targets.map(t=>new Option(t.workload.name+' · '+t.workload.recipe.name,t.workload.id)));if(targets.some(t=>t.workload.id===previous))$('lab-target').value=previous;if(previous&&(previous!==$('lab-target').value||oldInstance!==target()?.instance.instanceId))clearChat();targetInfo();}catch(e){$('lab-target-info').textContent=e.message;}}
 function clearChat(){$('chat-messages').replaceChildren();messages=[];$('chat-status').textContent='';}
 $('lab-target').onchange=()=>{clearChat();targetInfo();};$('lab-refresh').onclick=loadTargets;$('chat-clear').onclick=clearChat;
 const tabs={bench:'benchmarks',chat:'chat',video:'video'};
 let textLoaded=false;
 function tab(){
  const current=Object.keys(tabs).find(key=>'#'+tabs[key]===location.hash)||'bench';
  $('lab-text-controls').hidden=current==='video';
  if(current!=='video'&&!textLoaded){textLoaded=true;loadTargets();refresh();}
  for(const key of Object.keys(tabs)){
   const button=$('lab-'+key+'-tab'),active=key===current;
   $('lab-'+key).hidden=!active;
   button.setAttribute('aria-pressed',active);
   button.classList.toggle('quiet',!active);
  }
 }
 for(const [key,hash] of Object.entries(tabs))$('lab-'+key+'-tab').onclick=()=>{location.hash=hash;};
 async function loadHistory(items){history=items??await api('/api/benchmarks');
  if(history.some(r=>['Running','Cancelling'].includes(r.state))){
   const outage='Could not refresh benchmark progress. Retrying…';
   stopRun??=window.xurLive?.watch('benchmark',async (data,failed)=>{
    if(failed){$('bench-status').textContent=outage;return;}
    if($('bench-status').textContent===outage)$('bench-status').textContent='';
    if(!data||!history.some(r=>r.id===data.run.id)){
     await loadHistory();
     if(selectedRun)await showRun(selectedRun);
     return;
    }
    await loadHistory(history.map(r=>r.id===data.run.id?data.summary:r));
    if(selectedRun===data.run.id)await showRun(selectedRun,data);
   });
  }else{stopRun?.();stopRun=null;}
  $('bench-history').replaceChildren();if(!history.length)$('bench-history').append(el('p','No benchmarks yet.'));
  for(const r of history){const row=el('div',null,'lab-history-row');row.setAttribute('role','listitem');const button=el('button',null,'quiet');button.type='button';button.append(el('strong',r.model),el('span',new Date(r.started).toLocaleString()+' · '+r.state),el('span',r.completed+'/'+r.requested+' requests · '+fmt(r.outputTokensPerSecond,' tokens/s')));button.setAttribute('aria-current',String(r.id===selectedRun));button.onclick=()=>showRun(r.id).catch(e=>$('bench-status').textContent=e.message);row.append(button);$('bench-history').append(row);}controls();
 }
 function chart(points,label){
  const ns='http://www.w3.org/2000/svg',svg=document.createElementNS(ns,'svg');svg.setAttribute('viewBox','0 0 500 100');svg.setAttribute('role','img');svg.setAttribute('aria-label',label);
  const good=points.filter(p=>p.value!=null);if(!good.length)return el('p','VRAM readings unavailable.','secondary-text');
  const start=points[0].at,end=points.at(-1).at,max=Math.max(1,...good.map(p=>p.total||p.value));let segment=[];
  const draw=()=>{if(!segment.length)return;const line=document.createElementNS(ns,'polyline');line.setAttribute('points',segment.join(' '));line.setAttribute('fill','none');line.setAttribute('stroke','currentColor');line.setAttribute('stroke-width','2');svg.append(line);segment=[];};
  for(const p of points){if(p.value==null){draw();continue;}const x=10+480*(p.at-start)/Math.max(1,end-start),y=85-70*p.value/max;segment.push(x+','+y);const dot=document.createElementNS(ns,'circle');dot.setAttribute('cx',x);dot.setAttribute('cy',y);dot.setAttribute('r','2');dot.setAttribute('fill','currentColor');svg.append(dot);}draw();return svg;
 }
 async function showRun(id,snapshot){selectedRun=id;const {run:r,summary:s}=snapshot??await api('/api/benchmarks/'+id);if(selectedRun!==id)return;const signature=JSON.stringify([id,r.state,r.responses.length,r.samples.length,r.error,r.samples.map(p=>p.error)]);if(signature===lastRender)return;lastRender=signature;
  $('bench-detail').hidden=false;$('bench-title').textContent=s.model;$('bench-export').href='/api/benchmarks/'+id+'/export';$('bench-cancel').hidden=!['Running','Cancelling'].includes(r.state);$('bench-cancel').disabled=r.state==='Cancelling';
  $('bench-progress').textContent=r.state+' · '+s.completed+'/'+s.requested+' requests'+(r.error?' · '+r.error:'');
  $('bench-metrics').replaceChildren();for(const [label,value] of [['Mean first token',fmt(s.meanFirstTokenMs,' ms')],['Output throughput',fmt(s.outputTokensPerSecond,' tokens/s')],['Successful requests',r.responses.filter(x=>!x.warmup&&!x.error).length+'/'+r.settings.requests]]){const card=el('div');card.append(el('span',label,'secondary-text'),el('strong',value));$('bench-metrics').append(card);}
  $('bench-vram').replaceChildren();const cards=new Map();for(const p of r.samples)for(const g of p.gpus)cards.set(g.device.pci,g.device);
  for(const [pci,gpu] of cards){const panel=el('div',null,'lab-vram-card');panel.append(el('h3',(gpu.displayName||gpu.name)+' · '+pci),el('p',fmt(s.peakVramMiB[pci],' MiB sampled peak')+(r.target.workload.gpus.includes(pci)?' · Assigned model GPU':'')));
   const points=r.samples.map(p=>{const g=p.gpus.find(g=>g.device.pci===pci);return {at:new Date(g?.reading.at||p.at).getTime(),value:g?.reading.memoryUsedMiB,total:g?.reading.memoryTotalMiB};});panel.append(chart(points,'VRAM over time for '+gpu.name));if(points.length)panel.append(el('small',new Date(points[0].at).toLocaleTimeString()+' – '+new Date(points.at(-1).at).toLocaleTimeString(),'secondary-text'));$('bench-vram').append(panel);}
  if(!cards.size)$('bench-vram').append(el('p','No GPU samples available yet.'));
  const errors=[...new Set(r.samples.map(p=>p.error).filter(Boolean))];for(const error of errors)$('bench-vram').append(el('p',error,'error'));
  const context=$('bench-context');context.replaceChildren();const recipe=r.target.workload.recipe;
  for(const [label,value] of [['Profile',r.context.profile||'No active profile'],['Engine',recipe.engine],['Model revision',recipe.hub?.revision||recipe.model?.revision||'See model files in JSON export'],['Engine image',recipe.image],['Launch arguments',JSON.stringify(recipe.command)],['Workload instance',r.target.instance.instanceId],['Xur bundle',r.context.bundle],['Settings',r.settings.requests+' requests · concurrency '+r.settings.concurrency+' · '+r.settings.maxTokens+' max tokens · temperature '+r.settings.temperature]]){const line=el('p');line.append(el('strong',label+': '),document.createTextNode(value));context.append(line);}
  const prompt=el('details');prompt.append(el('summary','Benchmark prompt'),el('pre',r.settings.prompt));context.append(prompt);
  context.append(el('h3','Workloads at start'));for(const w of r.context.workloads)context.append(el('p',w.name+' · '+w.kind+' · '+w.engine+' · '+w.state+' · '+(w.gpus.join(', ')||'CPU')));
  if(r.samples.some(p=>p.workloads&&JSON.stringify(p.workloads)!==JSON.stringify(r.context.workloads)))context.append(el('p','Running workloads changed during this run. The JSON export includes each sampled snapshot.'));
  const responses=$('bench-responses');responses.replaceChildren();for(const x of [...r.responses].sort((a,b)=>a.number-b.number)){const d=el('details');d.append(el('summary',(x.warmup?'Warm-up':'Request '+x.number)+' · '+(x.error||fmt(x.durationMs,' ms')+' · '+fmt(x.outputTokens,' output tokens',0))));d.append(el('p','First token: '+fmt(x.firstTokenMs,' ms')+' · Input tokens: '+fmt(x.inputTokens,'',0)+' · Finish: '+(x.finishReason||'Unknown')));if(x.reasoning){const thought=el('details');thought.append(el('summary','Reasoning'),el('pre',x.reasoning));d.append(thought);}d.append(el('pre',x.text));responses.append(d);}
 }
 $('benchmark-form').onsubmit=async e=>{e.preventDefault();$('bench-start').disabled=true;$('bench-status').textContent='Starting benchmark…';try{const r=await api('/api/benchmarks',{workloadId:$('lab-target').value,prompt:$('bench-prompt').value,requests:number('bench-requests'),concurrency:number('bench-concurrency'),maxTokens:number('bench-tokens'),temperature:number('bench-temperature'),warmup:$('bench-warmup').checked});await showRun(r.id);await loadHistory();$('bench-status').textContent='Run started. You can leave this page; results are saved on the server.';}catch(e){$('bench-status').textContent=e.message;controls();}};
 $('bench-cancel').onclick=async()=>{try{await api('/api/benchmarks/'+selectedRun+'/cancel',{});await showRun(selectedRun);}catch(e){$('bench-status').textContent=e.message;}};
 $('bench-history-refresh').onclick=()=>loadHistory().catch(e=>$('bench-status').textContent=e.message);
 function bubble(role){const article=el('article',null,'lab-message '+role);article.append(el('strong',role==='user'?'You':'Model'));const body=el('pre');article.append(body);$('chat-messages').append(article);return {article,body};}
 $('chat-form').onsubmit=async e=>{e.preventDefault();if(chatAbort||!target())return;const prompt=$('chat-prompt').value.trim();if(!prompt)return;
  const requestMessages=[...($('chat-system').value.trim()?[{role:'system',content:$('chat-system').value.trim()}]:[]),...messages,{role:'user',content:prompt}];
  bubble('user').body.textContent=prompt;const response=bubble('assistant');const thoughts=el('details');thoughts.append(el('summary','Reasoning'));const reasoning=el('pre');thoughts.append(reasoning);thoughts.hidden=true;response.article.prepend(thoughts);
  const controller=new AbortController();chatAbort=controller;controls();$('chat-stop').hidden=false;$('chat-prompt').value='';$('chat-status').textContent='Waiting for the model…';let completed=false;
  try{
   const r=await (window.xurFetch ?? window.fetch)('/api/model-lab/chat',{method:'POST',headers:{'Content-Type':'application/json',RequestVerificationToken:token},body:JSON.stringify({workloadId:$('lab-target').value,messages:requestMessages,maxTokens:number('chat-tokens'),temperature:number('chat-temperature')}),signal:controller.signal});
   if(!r.ok)throw Error((await r.json().catch(()=>({}))).error||'Chat request failed.');
   const reader=r.body.getReader(),decoder=new TextDecoder();let pending='';
   function event(line){if(!line.trim())return;const x=JSON.parse(line);if(x.type==='error')throw Error(x.error);if(x.type==='delta'){response.body.textContent+=x.text;reasoning.textContent+=x.reasoning;thoughts.hidden=!reasoning.textContent;$('chat-status').textContent='Generating…';}if(x.type==='result'){if(x.result.error)throw Error(x.result.error);completed=true;messages.push({role:'user',content:prompt},{role:'assistant',content:x.result.text||x.result.reasoning});$('chat-status').textContent='First token '+fmt(x.result.firstTokenMs,' ms')+' · '+fmt(x.result.durationMs/1000,' s')+' · '+fmt(x.result.outputTokens,' output tokens',0)+' · '+(x.result.finishReason||'Complete');}}
   while(true){const {done,value}=await reader.read();pending+=decoder.decode(value||new Uint8Array(),{stream:!done});let split;while((split=pending.indexOf('\n'))>=0){event(pending.slice(0,split));pending=pending.slice(split+1);}if(done)break;}if(pending)event(pending);if(!completed)throw Error('The stream ended before completion.');
   const copy=el('button','Copy response','quiet');copy.type='button';copy.onclick=async()=>{try{await navigator.clipboard.writeText(response.body.textContent);copy.textContent='Copied';}catch{copy.textContent='Select the response text to copy';}};response.article.append(copy);
  }catch(e){controller.abort();$('chat-status').textContent=e.name==='AbortError'?'Stopped. The partial response is not included in the next message.':e.message;response.article.append(el('small','Incomplete response','secondary-text'));}
  finally{chatAbort=null;controls();$('chat-stop').hidden=true;$('chat-prompt').focus();}
 };
 $('chat-stop').onclick=()=>chatAbort?.abort();$('chat-prompt').onkeydown=e=>{if(e.ctrlKey&&e.key==='Enter'){e.preventDefault();$('chat-form').requestSubmit();}};
 async function refresh(){
  try{await loadHistory();if(!selectedRun&&history.length)await showRun(history[0].id);}
  catch(e){$('bench-status').textContent=e.message;}
 }
 window.addEventListener('hashchange',tab);tab();
})();
