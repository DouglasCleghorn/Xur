(()=>{
 const panels=document.querySelector('#network-panels'),range=document.querySelector('#network-history-range'),message=document.querySelector('#network-updated');if(!panels)return;
 const format=n=>{if(n==null)return 'Collecting…';const units=['B','KiB','MiB','GiB','TiB'];let i=0;while(n>=1024&&i<4){n/=1024;i++;}return n.toFixed(i?1:0)+' '+units[i];};
 function chart(figure,adapter,at){const key=figure.dataset.series,span=Number(range.value)*60000,start=at-span,points=adapter.history.filter(p=>Date.parse(p.at)>=start),valid=points.filter(p=>p[key]!=null);const max=Math.max(1,...valid.map(p=>p[key]));figure.querySelector('.chart-empty').hidden=valid.length>0;figure.querySelector('.chart-scale').textContent=format(max)+'/s';figure.querySelector('.chart-start').textContent=range.selectedOptions[0].textContent+' ago';let pen=false,path='';for(const p of points){if(p[key]==null){pen=false;continue;}path+=(pen?'L':'M')+(400*(Date.parse(p.at)-start)/span).toFixed(2)+' '+(96-90*p[key]/max).toFixed(2);pen=true;}figure.querySelector('.chart-line').setAttribute('d',path);figure.querySelector('output').textContent=valid.length?format(valid.at(-1)[key])+'/s':'';figure.querySelector('svg').setAttribute('aria-label',adapter.name+' '+figure.querySelector('figcaption span').textContent+' history');}
 window.xurLive?.watch('system',system=>{
  if(!system){message.textContent='Could not refresh system monitoring.';return;}
  const value=(key,text)=>{const el=document.querySelector('[data-system='+key+']');if(el)el.textContent=text;};
  value('cpu',system.cpuPercent.toFixed(0)+'%');value('memory',format(system.memoryUsedBytes)+' / '+format(system.memoryTotalBytes));value('storage',format(system.diskUsedBytes)+' / '+format(system.diskTotalBytes));value('uptime',Math.floor(system.uptimeSeconds/86400)+'d '+Math.floor(system.uptimeSeconds%86400/3600)+'h '+Math.floor(system.uptimeSeconds%3600/60)+'m');
 });
 let unsubscribe;
 function subscribe(){
  unsubscribe?.();
  const path='/api/network-usage?minutes='+range.value;
  unsubscribe=window.xurLive?.watch('network:'+range.value,(snapshot,failed,delta)=>{
  if(failed){message.textContent='Could not refresh network monitoring.';return;}
  const data=window.xurMergeTelemetry(path,snapshot,delta);
  for(const panel of panels.children)if(!data.adapters.some(a=>a.name===panel.dataset.adapter))panel.remove();
  for(const adapter of data.adapters){let panel=[...panels.children].find(p=>p.dataset.adapter===adapter.name);if(!panel){panel=document.querySelector('#network-panel-template').content.firstElementChild.cloneNode(true);panel.dataset.adapter=adapter.name;panels.append(panel);}panel.querySelector('[data-network-name]').textContent=adapter.name;panel.querySelector('[data-network-state]').textContent=adapter.state;panel.querySelector('[data-network-rx]').textContent=format(adapter.reading.receiveBytesPerSecond)+'/s';panel.querySelector('[data-network-tx]').textContent=format(adapter.reading.sendBytesPerSecond)+'/s';panel.querySelector('[data-network-rxtotal]').textContent=format(adapter.reading.receivedBytes);panel.querySelector('[data-network-txtotal]').textContent=format(adapter.reading.sentBytes);for(const figure of panel.querySelectorAll('.gpu-history'))chart(figure,adapter,Date.parse(data.capturedAt));}
  message.textContent=(data.error?data.error+' ':'')+'Updated '+new Date(data.capturedAt).toLocaleTimeString()+' · every 5 seconds. Interfaces are shown separately; bridge and VPN traffic may overlap.';
  });
 }
 range.addEventListener('change',subscribe);subscribe();
})();
