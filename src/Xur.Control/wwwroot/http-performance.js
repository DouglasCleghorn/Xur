(()=>{
 const el=id=>document.getElementById('http-'+id);
 const service=el('service'),minutes=el('minutes'),filter=el('filter'),bars=el('bars');
 const number=new Intl.NumberFormat(),clock=new Intl.DateTimeFormat(undefined,{hour:'2-digit',minute:'2-digit',second:'2-digit'});
 const duration=ms=>ms>=1000?(ms/1000).toFixed(2)+' s':ms<0.01?'<0.01 ms':ms.toFixed(ms<10?2:1)+' ms';
 const label=row=>row.method+' '+row.template;
 let data,selected,loading,slots=[],cursor=0;

 function inspect(index){
  if(!slots.length)return;
  bars.children[cursor]?.classList.remove('active');
  cursor=Math.max(0,Math.min(slots.length-1,index));
  bars.children[cursor].classList.add('active');
  const {end,point}=slots[cursor];
  const text=clock.format(end-data.stepSeconds*1000)+' – '+clock.format(end)+' · '+
   (point?'p99 '+duration(point.p99Ms)+' · '+number.format(point.requests)+(point.requests===1?' request':' requests')+
     (point.requests<100?' · Low volume':''):'No samples');
  el('reading').textContent=text;
  bars.setAttribute('aria-valuenow',cursor+1);
  bars.setAttribute('aria-valuetext',text);
 }
 function pointAt(event){
  const rect=bars.getBoundingClientRect();
  inspect(Math.floor((event.clientX-rect.left)*slots.length/rect.width));
 }
 bars.addEventListener('pointermove',pointAt);
 bars.addEventListener('pointerdown',pointAt);
 bars.addEventListener('keydown',event=>{
  const index={ArrowLeft:cursor-1,ArrowDown:cursor-1,ArrowRight:cursor+1,ArrowUp:cursor+1,Home:0,End:slots.length-1}[event.key];
  if(index!==undefined){event.preventDefault();inspect(index);}
 });

 function chart(row){
  selected=label(row);
  el('template').textContent=selected;
  el('p99').textContent='p99 '+duration(row.p99Ms);
  const step=data.stepSeconds,end=Date.parse(data.at),start=end-data.minutes*60000;
  const points=new Map(row.history.map(p=>[Date.parse(p.at),p]));
  const max=Math.max(...row.history.map(p=>p.p99Ms),0.01);
  el('scale').textContent=duration(max);
  el('interval').textContent='p99 every '+(step<60?step+' s':step/60+' min');
  el('start').textContent=clock.format(start);
  el('end').textContent=clock.format(end);
  slots=[];bars.replaceChildren();
  for(let t=start+step*1000;t<=end;t+=step*1000){
   const point=points.get(t),slot=document.createElement('span');
   if(point){
    const bar=document.createElement('i');
    bar.style.height=(100*point.p99Ms/max)+'%';slot.append(bar);
   }
   slots.push({end:t,point});bars.append(slot);
  }
  bars.setAttribute('aria-valuemax',slots.length);
  inspect(document.activeElement===bars?cursor:slots.findLastIndex(slot=>slot.point));
  for(const button of el('rows').querySelectorAll('button'))button.setAttribute('aria-pressed',button.textContent===selected);
 }

 function render(){
  const query=filter.value.trim().toLowerCase();
  const rows=data?.routes.filter(row=>label(row).toLowerCase().includes(query))??[];
  el('chart').hidden=el('results').hidden=!rows.length;
  if(!data){el('status').textContent=loading?'Loading HTTP history…':'';return;}
  el('status').textContent=!data.routes.length?'No requests recorded for this range yet. Checking every 15 seconds.':
   !rows.length?'No matching routes.':number.format(rows.length)+(rows.length===1?' route':' routes')+' · Updated '+clock.format(Date.parse(data.at))+' · Refreshes every 15 seconds';
  const focus=el('rows').contains(document.activeElement)?document.activeElement.textContent:null;
  el('rows').replaceChildren();
  if(!rows.length)return;
  for(const row of rows){
   const tr=el('rows').insertRow(),th=document.createElement('th'),button=document.createElement('button');
   th.scope='row';tr.append(th);
   button.type='button';button.textContent=label(row);button.setAttribute('aria-controls','http-chart');
   button.addEventListener('click',()=>{
    chart(row);
    el('chart').scrollIntoView({block:'nearest'});
   });
   th.append(button);
   tr.insertCell().textContent=duration(row.p99Ms);
   const count=tr.insertCell();count.textContent=number.format(row.requests);
   if(row.requests<100){
    const note=document.createElement('span');note.className='low';note.textContent='Low volume';count.append(note);
   }
   tr.insertCell().textContent=duration(row.p95Ms);
   tr.insertCell().textContent=duration(row.p50Ms);
   tr.insertCell().textContent=number.format(row.clientErrors);
   const errors=tr.insertCell();errors.textContent=number.format(row.serverErrors);
   if(row.serverErrors)errors.classList.add('failures');
   if(button.textContent===focus)button.focus({preventScroll:true});
  }
  chart(rows.find(r=>label(r)===selected)??rows[0]);
 }
 function notice(text){
  el('error').textContent=text??'';
  el('error').hidden=!text;
 }
 async function refresh(reset=false){
  if(reset){
   loading?.abort();data=null;notice(null);
  }else if(loading||document.hidden)return;
  const request=loading=new AbortController();
  if(reset)render();
  try{
   const params=new URLSearchParams({service:service.value,minutes:minutes.value});
   const response=await window.xurFetch('/api/monitoring/http?'+params,{signal:request.signal});
   if(!response.ok)throw Error();
   const report=await response.json();
   if(loading!==request)return;
   data=report;notice(data.error);render();
  }catch{
   if(loading!==request)return;
   if(!data)el('status').textContent='';
   notice('HTTP history is unavailable.'+(data?' Showing the last successful report.':'')+' Retrying every 15 seconds.');
  }finally{if(loading===request)loading=null;}
 }
 for(const control of [service,minutes])control.addEventListener('change',()=>refresh(true));
 filter.addEventListener('input',render);
 document.addEventListener('visibilitychange',()=>refresh());
 setInterval(()=>refresh(),15000);
 refresh();
})();
