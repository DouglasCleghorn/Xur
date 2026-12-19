(()=>{
 const report=document.querySelector('#diagnostic-report'),copy=document.querySelector('#diagnostic-copy'),refresh=document.querySelector('#diagnostic-refresh'),summary=document.querySelector('#diagnostic-summary'),devices=document.querySelector('#diagnostic-devices'),status=document.querySelector('#diagnostic-copy-status');
 if(!report)return;
 const download=document.querySelector('#diagnostic-download');
 async function load(){
  refresh.disabled=true;copy.disabled=true;download.disabled=true;status.textContent='';summary.textContent='Collecting display information…';
  try{
   const response=await (window.xurFetch ?? window.fetch)('/api/diagnostics/display');if(!response.ok)throw Error('Could not collect the report ('+response.status+').');
   const data=await response.json();report.value=JSON.stringify(data,null,2);summary.textContent=data.summary;devices.replaceChildren();
   for(const entry of data.inventory){
    const item=document.createElement('article'),title=document.createElement('h3'),reason=document.createElement('p');
    title.textContent=(entry.gpu.displayName||entry.gpu.name);reason.textContent=entry.workstationEligible?'Available for workstation':entry.excludedBecause.join('; ');item.append(title,reason);devices.append(item);
   }
   copy.disabled=false;download.disabled=false;
  }catch(e){summary.textContent=e.message;report.value='';devices.replaceChildren();}
  finally{refresh.disabled=false;}
 }
 copy.addEventListener('click',async()=>{
  try{
   if(navigator.clipboard&&window.isSecureContext)await navigator.clipboard.writeText(report.value);
   else{report.focus();report.select();if(!document.execCommand('copy'))throw Error();}
   status.textContent='Report copied.';
  }catch{report.focus();report.select();status.textContent='Press Ctrl+C or use Copy to copy the selected report.';}
 });
 download.addEventListener('click',()=>{
  if(!report.value)return;
  const url=URL.createObjectURL(new Blob([report.value+'\n'],{type:'application/json'}));
  const a=document.createElement('a');a.href=url;a.download='xur-diagnostics-'+new Date().toISOString().replace(/[:.]/g,'-')+'.json';
  document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),1000);
 });
 refresh.addEventListener('click',load);load();
})();

(() => {
    const panel = document.getElementById('request-traces');
    if (!panel) return;
    const field = name => panel.querySelector('#trace-' + name);
    const base = '/diagnostics/traces';
    let id, timer, expiry, busy = false;
    function show(state) {
        clearTimeout(expiry);
        id = state.id;
        const results = state.summary;
        field('start').hidden = !!id;
        field('stop').hidden = !id || !!results;
        field('download').hidden = field('clear').hidden = !results;
        field('send').hidden = !results || !state.collector;
        field('status').textContent = !id ? 'Capture is off.' : results
            ? 'Capture complete · ' + results.count + ' spans'
            : 'Recording · ' + state.secondsLeft + ' seconds left';
        const warnings = [];
        if (state.unavailable?.length) warnings.push('No spans available from ' + state.unavailable.join(' or ') + '.');
        if (results?.dropped) warnings.push(results.dropped + ' spans dropped because the capture buffer filled.');
        field('warning').hidden = !warnings.length;
        field('warning').textContent = warnings.join(' ');
        field('results').hidden = !results?.slowest.length;
        field('list').replaceChildren();
        if (results) {
            expiry = setTimeout(() => update(), state.expiresInSeconds * 1000 + 500);
            field('download').href = base + '/' + id + '/download';
            for (const row of results.slowest) {
                const item = document.createElement('li'), route = document.createElement('code');
                route.textContent = row.name;
                item.append(route, ' · HTTP ' + row.statusCode + ' · ' + Math.round(row.milliseconds) + ' ms');
                if (row.dependency) item.append(' · ' + row.dependency + ' (' + Math.round(row.dependencyMs) + ' ms)');
                for (const [op, label] of [[row.commands, 'command'], [row.native, 'native call']]) {
                    if (!op) continue;
                    const duration = op.milliseconds < 1 ? '<1' : Math.round(op.milliseconds);
                    item.append(' · ' + op.count + ' ' + label + (op.count === 1 ? ' ' : 's, longest ') +
                        op.service + ' ' + op.name + ' (' + duration + ' ms)');
                }
                if (row.retries) item.append(' · ' + row.retries + (row.retries === 1 ? ' retry' : ' retries') +
                    ' (' + Math.round(row.retryMs) + ' ms waiting)');
                field('list').append(item);
            }
        } else if (id) timer = setTimeout(() => update(), Math.min(5000, Math.max(500, state.secondsLeft * 1000)));
    }
    async function update(action) {
        if (busy) return;
        busy = true;
        clearTimeout(timer);
        const buttons = panel.querySelectorAll('button');
        buttons.forEach(button => button.disabled = true);
        const message = field('message');
        message.textContent = action === 'send' ? 'Sending trace…' : '';
        try {
            const url = action ? base + '/' + (action === 'start' ? '' : id + '/') + action : base;
            const response = await window.xurFetch(url, {method:action ? 'POST' : 'GET'});
            if (response.status === 409) {
                show(await (await window.xurFetch(base)).json());
                message.textContent = 'Capture changed or expired. Review the current status.';
            } else if (!response.ok) {
                message.textContent = (await response.json()).error || 'Could not update capture. Refresh Diagnostics to retry.';
            } else if (action === 'send') {
                message.textContent = 'The collector received the trace.';
            } else show(await response.json());
        } catch {
            message.textContent = 'Could not reach the capture service. Refresh Diagnostics to retry.';
        } finally {
            busy = false;
            buttons.forEach(button => button.disabled = false);
        }
    }
    for (const action of ['start','stop','send','clear']) field(action).addEventListener('click', () => update(action));
    update();
})();
