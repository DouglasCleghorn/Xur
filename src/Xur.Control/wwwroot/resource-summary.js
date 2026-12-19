(()=>{
 if(!document.querySelector("#control-usage-status"))return;
 const status=document.querySelector('#control-usage-status');
 function set(key,used,total){const row=[...document.querySelectorAll('[data-usage]')].find(x=>x.dataset.usage===key);if(!row)return;const valid=Number.isFinite(used)&&Number.isFinite(total)&&total>0;row.querySelector('[data-usage-text]').textContent=valid?(used/1073741824).toFixed(1)+' / '+(total/1073741824).toFixed(1)+' GiB':'Not reported';const meter=row.querySelector('meter');meter.hidden=!valid;if(valid){meter.max=total;meter.value=Math.max(0,Math.min(total,used));}}
 function storageRows(snapshot){const root=document.querySelector('#control-storage-devices');if(!root)return;root.replaceChildren();const size=n=>n>=1099511627776?(n/1099511627776).toFixed(1)+' TiB':(n/1073741824).toFixed(1)+' GiB';const el=(tag,text,cls)=>{const e=document.createElement(tag);e.textContent=text;if(cls)e.className=cls;return e;};
  for(const disk of snapshot.disks){const row=el('article','','control-disk'),head=el('div','','control-disk-heading'),link=el('a',disk.model||disk.path);link.href='/storage';link.title=disk.model;head.append(link,el('span',size(disk.bytes)));row.append(head,el('div',disk.path,'secondary-text control-disk-path'));const files=snapshot.filesystems.filter(f=>disk.filesystems.includes(f.source)||f.mounts.some(m=>disk.mounts.includes(m)));
   if(!files.length)row.append(el('span',disk.mounts.length?'Usage unavailable':'Not mounted','secondary-text'));
   for(const f of files){const line=el('div','','control-disk-fs'),label=el('span',f.mounts[0]||f.source),meter=document.createElement('meter');label.title=f.mounts.join(', ');meter.min=0;meter.max=f.bytes;meter.value=f.used;meter.setAttribute('aria-label','Used space on '+f.source);line.append(label,meter,el('span',size(f.used)+' / '+size(f.bytes)));row.append(line);}root.append(row);
  }if(!snapshot.disks.length)root.textContent=snapshot.scanning?'Reading storage devices…':'No storage devices detected';document.querySelector('#control-storage-status').textContent=snapshot.error||('Filesystem usage '+(snapshot.capturedAt?'as of '+new Date(snapshot.capturedAt).toLocaleTimeString():'is loading')+'. Shared filesystems can appear under more than one device.');
 }
 window.xurLive?.watch('storage',data=>{
  if(data)storageRows(data);
  else document.querySelector('#control-storage-status').textContent='Storage refresh unavailable. Last readings shown.';
 });
 window.xurLive?.watch('system',system=>{
  if(system)set('ram',system.memoryUsedBytes,system.memoryTotalBytes);
  else status.textContent='Memory usage unavailable. Last readings shown.';
 });
 window.xurLive?.watch('gpu-sample',sample=>{
  if(!sample){status.textContent='GPU usage unavailable. Last readings shown.';return;}
  if(!sample.capturedAt){status.textContent=sample.error||'Waiting for GPU readings…';return;}
  const empty=document.querySelector('#gpu-empty'), template=document.querySelector('#gpu-usage-template');
  const rows=new Map([...document.querySelectorAll('.control-vram [data-usage]')].map(row=>[row.dataset.usage,row]));
  for(const {device,reading} of sample.gpus){
   const row=rows.get(device.pci)||template.content.firstElementChild.cloneNode(true);
   rows.delete(device.pci);
   const name=device.displayName+' · '+device.pci,link=row.querySelector('a');
   row.dataset.usage=device.pci;
   link.textContent=name;link.href='/gpus#gpu-'+device.pci.replace(/[:.]/g,'-');
   row.querySelector('meter').setAttribute('aria-label',name);
   if(!row.isConnected)empty.before(row);
   set(device.pci,reading.memoryUsedMiB==null?null:reading.memoryUsedMiB*1048576,reading.memoryTotalMiB==null?null:reading.memoryTotalMiB*1048576);
  }
  for(const row of rows.values())row.remove();
  empty.hidden=sample.gpus.length>0;empty.textContent='No GPUs detected';
  status.textContent=sample.error||'GPU sample at '+new Date(sample.capturedAt).toLocaleTimeString();
 });
})();
