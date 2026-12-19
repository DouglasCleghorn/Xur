const {chromium}=require('../../.build/browser/node_modules/playwright');
const {spawn}=require('child_process');
const http=require('http'),fs=require('fs'),path=require('path'),crypto=require('crypto');
const assert=require('assert/strict');
(async()=>{
 const evidence=path.resolve('.build/evidence');fs.mkdirSync(evidence,{recursive:true});
 // Keep the switcher socket below the Unix path length limit in worktrees.
 const root=fs.mkdtempSync(path.resolve('.build/h-'));
 fs.mkdirSync(path.join(root,"bin"));fs.writeFileSync(path.join(root,"bin/tailscale"),"#!/bin/sh\necho '{\"BackendState\":\"NeedsLogin\"}'\n",{mode:0o700});
 let process,browser,agent,collector,settingsProbe,failWorkloads=false;
 const exports=[],tls='https://127.0.0.1:19063',plain='http://127.0.0.1:18700';
 const local=(socket,url,headers={})=>new Promise((resolve,reject)=>{http.get({socketPath:path.join(root,socket),path:url,headers},r=>{let body='';r.on('data',x=>body+=x);r.on('end',()=>resolve({status:r.statusCode,body,headers:r.headers}));}).on('error',reject);});
 const start=async(request)=>{
  const endpoint='http://127.0.0.1:'+collector.address().port+'/v1/traces';
  process=spawn(path.resolve(global.process.env.XUR_CONTROL_BINARY||'.build/context/publish/control/Xur.Control'),[],{env:{...global.process.env,OTEL_EXPORTER_OTLP_TRACES_ENDPOINT:endpoint,XUR_MODE:'Installed',XUR_STATE:root,PATH:path.join(root,'bin')+':'+global.process.env.PATH,XUR_RUN:root,XUR_PORT:'18700',XUR_CONSOLE:'stdio'},stdio:['pipe','ignore','ignore'],detached:true});
  for(let n=0;n<100;n++){try{if((await request.get(tls+'/health')).ok())return;}catch{}await new Promise(r=>setTimeout(r,100));}
  throw Error('HTTPS host did not start');
 };
 const stop=async(signal='SIGTERM')=>{if(process&&process.exitCode===null){const ended=new Promise(r=>process.once('exit',r));global.process.kill(-process.pid,signal);await ended;}process=null;};
 try{
  browser=await chromium.launch({headless:true});const context=await browser.newContext({ignoreHTTPSErrors:true});const request=context.request;
  const logBody='Synthetic workload log line without credentials.\n'.repeat(6000);
  const wifiRequests=[];
  let windowNotice=null,noticeReads=0,networkRead=0,networkOutage=true;
  let fileMove=null,fileReads=0,fileStarts=0;
  const scanId='a'.repeat(32),sizeReads=[],sizeWaits=[];
  let firstWait;
  const watchingSize=new Promise(resolve=>firstWait=resolve);
  let jobReads=0,prepares=0;
  const containerJobs=[{kind:'container-prepare',id:'old',stage:'Ready',busy:false,updated:'2026-10-01T00:00:00Z'}];
  const logReads=[];
  const setupReads=[];
  const library={capturedAt:null,scanning:true,avatarsPending:true,searched:[],warnings:[],
   models:[{name:'Fixture',path:'/models/fixture.gguf',format:'GGUF',files:1,bytes:42,source:'Test'}]};
  collector=http.createServer(async(req,res)=>{
   let body='';for await(const chunk of req)body+=chunk;
   exports.push({url:req.url,headers:req.headers,body});
   if(exports.length===1){res.statusCode=307;res.setHeader('Location','/redirect');return res.end();}
   res.setHeader('Content-Type','application/json');res.end('{}');
  });
  await new Promise(resolve=>collector.listen(0,'127.0.0.1',resolve));
  agent=http.createServer(async(req,res)=>{
   if(settingsProbe)await settingsProbe(req.url);
   if(req.url==='/workloads'&&failWorkloads){res.statusCode=503;return res.end('{}');}
   if(req.url==='/jobs?kind=container-prepare'){
    jobReads++;res.setHeader('Content-Type','application/json');
    return res.end(JSON.stringify(containerJobs));
   }
   if(req.method==='POST'&&['/container-jobs','/t3-code/prepare'].includes(req.url)){
    const job={kind:'container-prepare',id:'new'+(++prepares),stage:'Building',busy:true,updated:new Date().toISOString()};
    containerJobs.unshift(job);res.setHeader('Content-Type','application/json');
    return res.end(JSON.stringify(job));
   }
   if(req.url.startsWith('/container-jobs')){
    logReads.push(req.url);res.setHeader('Content-Type','application/json');
    const id=new URL(req.url,'http://fixture').searchParams.get('id');
    return res.end(JSON.stringify(containerJobs.filter(job=>job.id===id).map(job=>({...job,log:'Build output '+id}))));
   }
   if(req.url==='/container-volumes'){res.setHeader('Content-Type','application/json');return res.end('[]');}
   if(req.url==='/jobs?kind=file-move'){
    fileReads++;res.setHeader('Content-Type','application/json');
    return res.end(JSON.stringify(fileMove?[fileMove]:[]));
   }
   if(req.url.startsWith('/storage/files/move?')&&req.method==='POST'){
    fileStarts++;
    fileMove={kind:'file-move',id:'move1',name:'Weights',destination:'/share/Weights',verify:false,busy:true,stage:'Moving',progress:0.25,total:4,completed:1};
    res.writeHead(202,{'Content-Type':'application/json'});
    return res.end(JSON.stringify({ok:true,transfer:fileMove}));
   }
   if(req.url==='/storage/mounts'||req.url==='/files/roots'){
    res.setHeader('Content-Type','application/json');
    return res.end(JSON.stringify(req.url==='/storage/mounts'&&!fileStarts?[{id:'a',path:'/data',source:'/dev/a',bytes:2**30,available:2**28,type:'ext4'}]:[]));
   }
   if(req.url.startsWith('/storage/files/size?')){
    sizeReads.push(req.url);res.setHeader('Content-Type','application/json');
    return res.end(JSON.stringify({scanning:true,scanId,bytes:null}));
   }
   if(req.url.startsWith('/files/size-')){
    sizeWaits.push(req.url);res.setHeader('Content-Type','application/json');
    if(sizeWaits.length===1){firstWait();return;} // Held until the first circuit drops.
    return res.end(JSON.stringify({scanning:false,bytes:17*2**20}));
   }
   if(req.url==='/models'){
    res.setHeader('Content-Type','application/json');
    return res.end(JSON.stringify(library));
   }
   if(req.url==='/models/avatars/fixture'){
    res.setHeader('Content-Type','image/png');
    return res.end(fs.readFileSync('src/Xur.Control/wwwroot/icons/xur-icon-32.png'));
   }
   if(req.url.startsWith('/network-usage?minutes=')){
    // Hold the outage across the Agent client's transient GET retries.
    if(networkRead===2&&networkOutage){res.statusCode=503;return res.end('{}');}
    const tick=++networkRead;
    const history=Array.from({length:tick},(_,i)=>({at:new Date(1700000000000+i*1000).toISOString(),receivedBytes:i,sentBytes:i}));
    res.setHeader('Content-Type','application/json');
    return res.end(JSON.stringify({capturedAt:history.at(-1).at,adapters:[{name:'test',state:'up',reading:history.at(-1),history}]}));
   }
   if(req.url==='/t3-code/setup'){
    let body='';for await(const chunk of req)body+=chunk;
    const {action,provider,flowId}=JSON.parse(body);
    setupReads.push({action,provider,flowId});
    res.setHeader('Content-Type','application/json');
    return res.end(JSON.stringify({state:'Waiting',message:'Test',flowId,deviceCode:'code-'+flowId}));
   }
   if(req.url==='/updates'&&req.method==='POST'){
    let body='';for await(const chunk of req)body+=chunk;
    const action=JSON.parse(body);
    assert.equal(action.action,'skip');assert.equal(action.windowId,windowNotice.id);
    windowNotice=null;res.statusCode=202;return res.end('{}');
   }
   if(req.url==='/updates/window'){
    noticeReads++;res.setHeader('Content-Type','application/json');
    return res.end(JSON.stringify({ready:true,window:windowNotice}));
   }
   if(req.url==='/logs'){res.setHeader('Content-Type','text/plain');return res.end(logBody);}
   if(req.url.startsWith('/network/wifi')){
    let body='';for await(const chunk of req)body+=chunk;
    wifiRequests.push({path:req.url,body:body?JSON.parse(body):null});res.setHeader('Content-Type','application/json');
    return res.end(JSON.stringify(req.url.endsWith('/scan')?[{ssid:'Example Home',bssid:'02:00:00:00:00:20',security:'WPA2',signal:80,keyManagement:'wpa-psk',supported:true,needsPassword:true}]:req.url.endsWith('/connect')?{stage:'Kept',addresses:['192.0.2.30/24']}:{enabled:true,hardwareEnabled:true,adapters:[{interface:'wlan0',macAddress:'02:00:00:00:00:30',state:'disconnected',connection:null,devicePath:'/device/1'}]}));
   }
   res.statusCode=404;res.end('{}');
  });
  await new Promise(resolve=>agent.listen(path.join(root,'agent.sock'),resolve));
  await start(request);
  const redirect=await request.get(plain+'/login',{maxRedirects:0});assert.equal(redirect.status(),308);assert.equal(redirect.headers().location,tls+'/login');
  const rejected=await request.post(plain+'/api/auth/login',{data:{username:'owner',password:'not-a-real-password'},maxRedirects:0});assert.equal(rejected.status(),426);
  const serve=await local('serve.sock','/login');assert.equal(serve.status,200);assert(serve.headers['set-cookie'].some(x=>x.includes('secure')));
  for(const headers of [redirect.headers(),rejected.headers(),serve.headers,(await local('control.sock','/local/status')).headers])
   assert.equal(headers.server,undefined,'Manager responses must omit Server on every listener');
  assert.equal((await local('serve.sock','/local/login')).status,404);
  const proxyHeaders={Origin:'https://xur.example.ts.net','X-Forwarded-Host':'xur.example.ts.net','Sec-Fetch-Site':'same-origin'};
  assert.equal((await local('serve.sock','/health',proxyHeaders)).status,200,'Private Serve socket restores the original host');
  assert.equal((await local('serve.sock','/health',{...proxyHeaders,Origin:'https://evil.example'})).status,403);
  assert.equal((await local('serve.sock','/health',{...proxyHeaders,'X-Forwarded-Host':'xur.example.ts.net,evil.example'})).status,400);
  assert.equal((await request.get(tls+'/health',{headers:proxyHeaders})).status(),403,'Public listener must ignore forwarded host');
  assert.equal((await request.get(tls+'/setup-account/logs',{maxRedirects:0})).status(),302);
  const code=(await local('control.sock','/local/login')).body.match(/Access code: ([0-9A-Z-]+)/)[1];
  const manifest=await request.get(tls+'/manifest.webmanifest');assert(manifest.ok());const app=await manifest.json();assert.equal(app.display,'standalone');assert.equal(app.icons.length,2);
  for(const icon of app.icons)assert((await request.get(tls+icon.src)).ok());
  for(const iconPath of ['/icons/xur-icon.svg','/icons/xur-icon-32.png','/icons/xur-icon-180.png'])assert((await request.get(tls+iconPath)).ok(),'Brand assets must load before login');
  const qrPage=await context.newPage();await qrPage.goto(tls+'/login#code='+encodeURIComponent(code));assert.equal(await qrPage.locator('#code').inputValue(),code);assert.equal(new URL(qrPage.url()).hash,'');assert.equal(await qrPage.locator('link[rel=manifest]').count(),1);await qrPage.close();
  const phone=await browser.newContext({ignoreHTTPSErrors:true,viewport:{width:390,height:844},isMobile:true,hasTouch:true,userAgent:'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 Version/18.0 Mobile/15E148 Safari/604.1'});
  const mobile=await phone.newPage();await mobile.goto(tls+'/login');await mobile.getByRole('button',{name:'How to add',exact:true}).click();await mobile.getByText('Tap Share → Add to Home Screen → Add.').waitFor();await mobile.getByRole('button',{name:'Dismiss home screen suggestion'}).click();await mobile.reload();assert.equal(await mobile.locator('.install-suggestion').count(),0);await phone.close();
  const password=crypto.randomBytes(24).toString('base64url');
  const signup=await context.newPage();await signup.goto(tls+'/login');
  await signup.locator('#code').fill(code);await signup.getByRole('button',{name:'Sign in',exact:true}).click();await signup.waitForURL(tls+'/setup-account');
  assert.equal(await signup.locator('[name=password]').getAttribute('autocomplete'),'new-password');
  assert.equal(await signup.locator('[name=username]').getAttribute('autocomplete'),'username');
  assert.equal(await signup.locator('#generate-password').count(),0);
  await signup.locator('[name=username]').fill('owner@example.test');await signup.locator('[name=password]').fill(password);
  for(const width of [1440,390,320]) {
   await signup.setViewportSize({width,height:900});
   const eye=signup.getByRole('button',{name:'Show password',exact:true});
   const bounds=await eye.boundingBox();assert(bounds.width>=44&&bounds.height>=44);
   assert(await signup.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
   await eye.click();assert.equal(await signup.locator('[name=password]').getAttribute('type'),'text');
   await signup.getByRole('button',{name:'Hide password',exact:true}).press('Space');
   assert.equal(await signup.locator('[name=password]').getAttribute('type'),'password');
   assert.equal(await signup.locator('[name=password]').inputValue(),password);
  }
  const setupCookie=(await context.cookies()).find(c=>c.name==='xur.session').value;
  // A failed write must leave a usable page and protected diagnostics, then allow retry.
  fs.mkdirSync(path.join(root,'manager-account.json'));
  const failedPost=signup.waitForResponse(r=>r.url()===tls+'/auth/setup');
  await signup.getByRole('button',{name:'Create account',exact:true}).click();assert.equal((await failedPost).status(),500);
  await signup.getByRole('link',{name:'Download setup logs'}).waitFor();
  const setupLogs=await request.get(tls+'/setup-account/logs');assert.equal(setupLogs.status(),200);
  assert(setupLogs.headers()['content-disposition'].includes('xur-setup-logs.txt'));
  const failure=await setupLogs.text();assert(failure.includes('Browser request failed: /auth/setup'));assert(failure.includes('manager-account.json'));assert(!failure.includes(password));assert(!failure.includes(code));assert(!failure.includes(setupCookie));
  fs.rmdirSync(path.join(root,'manager-account.json'));
  await signup.getByRole('link',{name:'Return to account setup'}).click();
  await signup.locator('[name=username]').fill('owner@example.test');await signup.locator('[name=password]').fill(password);
  await signup.getByRole('button',{name:'Create account',exact:true}).click();await signup.waitForURL(tls+'/');
  const staleSetup=await browser.newContext({ignoreHTTPSErrors:true});
  await staleSetup.addCookies([{name:'xur.session',value:setupCookie,url:tls,secure:true}]);
  assert.equal((await staleSetup.request.get(tls+'/setup-account/logs',{maxRedirects:0})).status(),302);await staleSetup.close();

  assert.equal((await request.post(tls+'/api/bootstrap',{data:{token:code}})).status(),401);
  // Two independent manager circuits share a single Agent sampler. No browser
  // status fetches, even when an update arrives after the initial render.
  assert.equal((await request.post(tls+'/_blazor/negotiate?negotiateVersion=1')).status(),400);
  assert.equal((await request.post(tls+'/_blazor/negotiate?negotiateVersion=1',{headers:{Origin:'https://evil.example'}})).status(),403);
  const disconnect=tls+'/_blazor/disconnect';
  assert.equal((await request.post(disconnect,{form:{circuitId:'invalid'}})).status(),400);
  assert.equal((await request.post(disconnect,{headers:{Origin:'https://evil.example'},form:{circuitId:'invalid'}})).status(),403);
  const tabs=[signup,await context.newPage()],reads=[],sockets=[];
  function trackManagerSocket(){
   window.WebSocket=class extends WebSocket {
    constructor(...args){super(...args);window.managerSocket=this;}
   };
  }
  await signup.addInitScript(trackManagerSocket);
  for(const tab of tabs){
   tab.on('request',req=>{if(/\/(updates\/notice|api\/monitoring\/http|api\/page-state)/.test(req.url()))reads.push(req.url());});
   tab.on('websocket',ws=>sockets.push(new URL(ws.url()).pathname));
   await tab.goto(tls+'/monitoring/http');
   await tab.locator('#http-error').waitFor({state:'visible'}); // No metrics service in this fixture.
   await tab.evaluate(()=>{window.noticeRegion=document.getElementById('update-window-notice');});
  }
  assert.deepEqual(sockets, ['/_blazor','/_blazor']);
  const before=noticeReads;
  windowNotice={id:'later',scheduledAt:1800000000,startsAt:1800000600,version:'test-live',state:'Waiting'};
  await Promise.all(tabs.map(tab=>tab.getByText(/OS update test-live/).waitFor({timeout:12000})));
  assert.equal(noticeReads-before,1,'Both visible tabs receive the same read');
  for(const tab of tabs)assert(await tab.evaluate(()=>window.noticeRegion===document.getElementById('update-window-notice')));
  assert.deepEqual(reads,[]);
  // A dropped connection must resubscribe without losing unsaved page input.
  await signup.locator('#http-filter').fill('unsaved');
  await signup.evaluate(()=>window.managerSocket.close(4001,'test connection loss'));
  await signup.waitForFunction(()=>window.managerSocket.readyState===WebSocket.OPEN);
  await tabs[1].getByRole('button',{name:'Skip this window'}).click();
  await signup.locator('#update-window-notice').waitFor({state:'hidden',timeout:4000});
  assert.equal(await signup.locator('#http-filter').inputValue(),'unsaved');
  assert.equal(sockets.length,3);
  const leaving=await context.newPage();
  await leaving.goto(tls+'/monitoring/http');
  await leaving.locator('#http-error').waitFor({state:'visible'});
  const receipt=leaving.waitForResponse(disconnect);
  await leaving.evaluate(()=>Blazor.disconnect());
  assert((await receipt).ok(),'The framework must be able to dispose a circuit on navigation');
  await leaving.close();
  // Files wakes a shared idle feed on acceptance, including tabs that did not start the move.
  const files=await context.newPage(),fileFetches=[];
  await files.addInitScript(trackManagerSocket);
  files.on('request',req=>{if(/\/api\/(jobs|storage\/files\/transfer)/.test(req.url()))fileFetches.push(req.url());});
  await files.goto(tls+'/files');
  await files.evaluate(()=>{window.stopFileWatch=xurLive.watch('file-moves',()=>window.fileSnapshot=true);});
  await files.waitForFunction(()=>window.fileSnapshot);
  await files.evaluate(()=>window.stopFileWatch());
  await files.evaluate(()=>{xurLive.watch('size:../invalid',()=>window.badScan=true);});
  await Promise.race([watchingSize,files.waitForTimeout(5000).then(()=>{throw Error('No live size subscription');})]);
  assert.deepEqual(sizeWaits,['/files/size-results/'+scanId]);
  assert.equal(fileReads,1);
  assert.equal(await files.evaluate(async()=> (await xurFetch('/api/storage/files/move?id=a&path=Weights',{
   method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({destinationId:'b',destination:'/share/Weights',verify:false})
  })).status),202);
  const progress=files.locator('#file-move-progress');
  await progress.getByText('25% · 1 of 4 files copied').waitFor({timeout:5000});
  await files.evaluate(()=>window.managerSocket.close(4001,'test move connection loss'));
  fileMove={...fileMove,progress:0.75,completed:3};
  await files.waitForFunction(()=>window.managerSocket.readyState===WebSocket.OPEN);
  await files.locator('#usage-list').getByText('17.0 MiB',{exact:true}).waitFor({timeout:5000});
  assert.deepEqual(sizeWaits,Array(2).fill('/files/size-results/'+scanId),'Reconnect collects the same pending scan');
  assert.equal(await files.evaluate(()=>window.badScan),undefined,'Invalid scan topics are ignored');
  assert.equal(sizeReads.length,1,'The browser only requests the initial measurement');
  await progress.getByText('75% · 3 of 4 files copied').waitFor({timeout:5000});
  const readsAfterStart=fileReads;
  fileMove={...fileMove,stage:'Complete',busy:false,progress:1,completed:4};
  await progress.getByText('Moved to /share/Weights').waitFor({timeout:5000});
  assert.equal(fileReads,readsAfterStart+1);
  assert.deepEqual(fileFetches,[],'Blazor delivers file progress without browser status requests');
  assert.equal(fileStarts,1);
  assert.equal((await request.get(tls+'/api/storage/files/transfer')).status(),404);
  await files.close();
  // Containers subscribes to lightweight summaries shared by all visible tabs.
  const containers=await context.newPage(),browserJobs=[];
  containers.on('request',r=>{if(r.method()==='GET'&&/\/api\/(jobs|container-jobs)/.test(r.url()))browserJobs.push(new URL(r.url()).pathname+new URL(r.url()).search);});
  await containers.goto(tls+'/containers');
  await containers.getByText('Preparation history',{exact:true}).click();
  const jobs=containers.locator('#container-jobs');
  await jobs.getByText('Ready',{exact:true}).waitFor({timeout:5000});
  await signup.evaluate(()=>{window.stopJobWatch=xurLive.watch('jobs',jobs=>window.jobSnapshot=jobs);});
  await signup.waitForFunction(()=>window.jobSnapshot?.length===1);
  assert.equal(jobReads,1);assert.deepEqual(logReads,[]);
  await jobs.getByText('Logs',{exact:true}).click();
  await jobs.getByText('Build output old').waitFor({timeout:5000});
  assert.deepEqual(logReads,['/container-jobs?id=old']);
  await containers.locator('#container-form [name=image]').fill('mirror.gcr.io/library/nginx');
  await containers.getByRole('button',{name:'Prepare container',exact:true}).click();
  await jobs.getByText('Building',{exact:true}).waitFor({timeout:5000});
  assert(await containers.locator('#prepare-container').isDisabled());
  assert.equal(jobReads,2,'Submitting a job wakes the shared reader immediately');
  Object.assign(containerJobs[0],{stage:'Failed',busy:false});
  await jobs.getByText('Failed',{exact:true}).waitFor({timeout:6000});
  assert(await containers.locator('#prepare-container').isEnabled());
  assert(await jobs.getByText('Build output old').isVisible(),'An unrelated job does not reset an open log');
  const finishedReads=jobReads;
  // Both consumers share the models feed. Only the scan finishing reloads the page.
  const models=await context.newPage();
  let loads=0;
  models.on('domcontentloaded',()=>loads++);
  await models.goto(tls+'/models');
  await models.getByText('Searching model folders…').waitFor();
  library.models[0].avatarPublisher='fixture';
  library.avatarsPending=false;
  await models.locator('.model-icon img').waitFor({timeout:8000});
  assert.equal(loads,1,'Publisher changes must not reload the model library');
  const scanFinished=models.waitForEvent('domcontentloaded',{timeout:8000});
  library.scanning=false;
  await scanFinished;
  await models.getByText('Searching model folders…').waitFor({state:'hidden',timeout:8000});
  await models.locator('.model-icon img').waitFor({timeout:8000});
  assert.equal(loads,2,'The completed scan must refresh the model list exactly once');
  await models.close();
  assert.equal(jobReads,finishedReads,'Completed container preparation stops reading the agent while the page remains open');
  assert.deepEqual(logReads,['/container-jobs?id=old']);
  assert.deepEqual(browserJobs,['/api/container-jobs?id=old'],'Only explicitly opened log details use browser GETs');
  assert.equal(await containers.evaluate(async()=> (await xurFetch('/api/t3-code/prepare',{
   method:'POST',headers:{'Content-Type':'application/json'},body:'{}'
  })).status),200);
  await signup.waitForFunction(()=>window.jobSnapshot[0]?.id==='new2');
  assert.equal(jobReads,finishedReads+1,'A T3 install also wakes the shared jobs feed');
  await signup.evaluate(()=>window.stopJobWatch());
  await containers.close();
  // Live telemetry sends deltas, then resets its cursor after an outage or range change.
  await signup.evaluate(()=>{
   window.historyFrames=[];
   window.recordHistory=(data,failed,delta)=>historyFrames.push(failed?'outage':[delta,data.adapters[0].history.length]);
   window.stopHistory=xurLive.watch('network:15',recordHistory);
  });
  // Each circuit may follow one existing private setup ID per supported provider.
  for(const [index,tab] of tabs.entries()){
   const flowId=String(index+1).repeat(32);
   await tab.evaluate(flow=>{
    window.setupCodes=[];
    const record=data=>setupCodes.push(data?.deviceCode);
    window.stopSetup=xurLive.watch('setup:codex:'+flow,record);
    xurLive.watch('setup:gh:invalid',record);
    xurLive.watch('setup:unsupported:'+flow,record);
   },flowId);
   await tab.waitForFunction(()=>window.setupCodes.length>0);
   assert.deepEqual(await tab.evaluate(()=>setupCodes),['code-'+flowId]);
   await tab.evaluate(()=>stopSetup());
  }
  assert.deepEqual(setupReads,['1','2'].map(d=>({action:'status',provider:'codex',flowId:d.repeat(32)})));
  await signup.waitForFunction(()=>historyFrames.includes('outage'),null,{timeout:20000});
  networkOutage=false;
  await signup.waitForFunction(()=>historyFrames.length>=4);
  assert.deepEqual(await signup.evaluate(()=>historyFrames.slice(0,4)),[[false,1],[true,1],'outage',[false,3]]);
  await signup.evaluate(()=>{stopHistory();window.stopHistory=xurLive.watch('network:60',recordHistory);});
  await signup.waitForFunction(()=>historyFrames.length>=5);
  assert.deepEqual(await signup.evaluate(()=>historyFrames[4]),[false,4]);
  await signup.evaluate(()=>stopHistory());
  // A graceful restart pauses the circuit and resumes in the existing document.
  await signup.locator('#http-filter').blur();
  const cleanTab=tabs[1];
  await cleanTab.locator('#http-filter').fill('restart edit');
  await cleanTab.evaluate(()=>document.getElementById('components-reconnect-modal').addEventListener('components-reconnect-state-changed',e=>{
   if(e.detail.state==='paused')window.paused=true;
  }));
  await stop();
  assert(await cleanTab.evaluate(()=>window.paused),'Manager must request pause before exiting');
  windowNotice={id:'resumed',scheduledAt:1800000000,startsAt:1800000600,version:'after-restart',state:'Waiting'};
  await start(request);
  await cleanTab.getByText(/OS update after-restart/).waitFor({timeout:15000});
  await signup.getByText(/OS update after-restart/).waitFor({timeout:15000});
  assert(await cleanTab.evaluate(()=>window.paused),'Resume keeps the document alive');
  assert.equal(await cleanTab.locator('#http-filter').inputValue(),'restart edit');
  await cleanTab.locator('#http-filter').blur();
  windowNotice=null;
  // A hard stop cannot checkpoint. Both tabs must then load a fresh circuit.
  const reloaded=tabs.map(tab=>tab.waitForEvent('domcontentloaded',{timeout:20000}));
  await stop('SIGKILL');await start(request);
  await Promise.all(reloaded);
  for(const tab of tabs)await tab.locator('#http-error').waitFor({state:'visible'});
  const independent=await browser.newContext({ignoreHTTPSErrors:true});
  const negotiation=tls+'/_blazor/negotiate?negotiateVersion=1';
  assert.equal((await independent.request.post(negotiation)).status(),401);
  assert.equal((await independent.request.get(tls+'/_blazor',{maxRedirects:0})).status(),401);
  const credentials={username:'owner@example.test',password};
  const bearer=await (await independent.request.post(tls+'/api/auth/login',{data:credentials})).json();
  assert(bearer.accessToken);
  const authHeaders={Authorization:'Bearer '+bearer.accessToken};
  assert.equal((await independent.request.post(negotiation,{headers:authHeaders})).status(),403);
  assert.equal((await independent.request.get(tls+'/_blazor',{headers:authHeaders})).status(),403);
  const other=await independent.newPage();
  await other.goto(tls+'/login');
  const token=await other.locator('meta[name=xur-csrf]').getAttribute('content');
  assert((await independent.request.post(tls+'/auth/login',{form:credentials,headers:{RequestVerificationToken:token,Accept:'application/json'}})).ok());
  await other.goto(tls+'/monitoring/http');
  await other.locator('#http-error').waitFor({state:'visible'});
  const logoutToken=await signup.locator('meta[name=xur-csrf]').getAttribute('content');
  await signup.evaluate(()=>window.managerSocket.close(4001,'sign-out while disconnected'));
  await signup.locator('#components-reconnect-modal').waitFor({state:'visible'});
  await request.post(tls+'/auth/logout',{headers:{RequestVerificationToken:logoutToken}});
  for(const tab of tabs){await tab.waitForURL(tls+'/login',{timeout:10000});await tab.close();}
  windowNotice={id:'other',scheduledAt:1800000000,startsAt:1800000600,version:'other-session',state:'Waiting'};
  await other.getByText(/OS update other-session/).waitFor({timeout:12000});
  await independent.close();
  windowNotice=null;
  let passwordSaves=0;
  const page=await context.newPage();
  await page.exposeFunction('verifyPasswordSave',async credential=>{
   assert.equal(credential.id,'owner@example.test');assert.equal(credential.password,password);
   assert.equal((await request.get(tls+'/api/api-keys')).status(),200,'Saving must follow successful authentication');
   passwordSaves++;
  });
  await page.addInitScript(()=>{
   if(typeof PasswordCredential==='function'&&navigator.credentials?.store)
    navigator.credentials.store=async credential=>{await window.verifyPasswordSave({id:credential.id,password:credential.password});throw Error('Synthetic declined save');};
  });
  await page.goto(tls+'/login#code=ABC-DEF');assert.equal(await page.locator('#code').count(),0);assert.equal(new URL(page.url()).hash,'');
  const explicitSave=await page.evaluate(()=>typeof PasswordCredential==='function'&&!!navigator.credentials?.store);
  await page.locator('[name=username]').fill('owner@example.test');await page.locator('[name=password]').fill('wrong password');
  const wrongLogin=page.waitForResponse(r=>r.url()===tls+'/auth/login');await page.getByRole('button',{name:'Sign in',exact:true}).click();
  assert.equal((await wrongLogin).status(),explicitSave?401:302);await page.getByRole('alert').filter({hasText:'Invalid username or password.'}).waitFor();
  assert.equal(passwordSaves,0,'Failed authentication cannot ask to save a password');
  await page.locator('[name=username]').fill('owner@example.test');await page.locator('[name=password]').fill(password);
  // Submit a form rendered by the previous manager process, using its cookie.
  await stop();await start(request);
  const posted=page.waitForResponse(r=>r.url()===tls+'/auth/login');
  await page.getByRole('button',{name:'Sign in',exact:true}).click();
  const loginResponse=await posted;assert([200,302].includes(loginResponse.status()),'Login form must confirm authentication or redirect');
  await page.waitForURL(tls+'/');
  assert.equal(passwordSaves,explicitSave?1:0,'Declining an explicit save must not block sign-in');
  const cookies=await context.cookies();assert(cookies.find(c=>c.name==='xur.session')?.secure);assert(cookies.find(c=>c.name==='xur.csrf.https')?.secure);
  const htmlHeaders={Accept:'text/html'};
  for(const action of ['/profiles/load','/profiles/cancel','/storage/trim','/settings/ntp']) {
   const error=await request.post(tls+action,{headers:htmlHeaders,form:{},maxRedirects:0});assert.equal(error.status(),400);assert(error.headers()['content-type'].includes('text/html'));assert((await error.text()).includes('This form expired'));
  }
  const assertRecovery=async(response,status,title,href,label)=>{
   assert.equal(response.status(),status);assert(response.headers()['content-type'].includes('text/html'));
   const html=await response.text();
   const content=await page.evaluate(html=>{
    const document=new DOMParser().parseFromString(html,'text/html');
    return {heading:document.querySelector('h1')?.textContent,links:[...document.querySelectorAll('.actions a')].map(a=>({href:a.getAttribute('href'),label:a.textContent}))};
   },html);
   assert.equal(content.heading,title);assert.deepEqual(content.links,[{href,label}]);
  };
  const missing=await request.get(tls+'/no-such-page',{headers:htmlHeaders});
  await assertRecovery(missing,404,'Page not found','/','Return home');
  const blockedForm=await request.post(tls+'/profiles/load',{headers:{...htmlHeaders,Origin:'https://evil.example'},form:{}});
  await assertRecovery(blockedForm,403,'Request blocked','/profiles','Return to Profiles');
  const csrf=await page.locator('meta[name=xur-csrf]').getAttribute('content');
  const wifiIdentity={interface:'wlan0',macAddress:'02:00:00:00:00:30'};
  const wifiConnect={...wifiIdentity,ssid:'Example Home',bssid:'02:00:00:00:00:20',keyManagement:'wpa-psk',password:'  fixture password '};
  const anonymous=await browser.newContext({ignoreHTTPSErrors:true});
  assert.equal((await anonymous.request.post(tls+'/diagnostics/traces/start')).status(),401);
  for(const action of ['scan','connect','enable']){
   const data=action==='scan'?wifiIdentity:action==='connect'?wifiConnect:{};
   const before=wifiRequests.length;
   assert.equal((await anonymous.request.post(tls+'/api/network/wifi/'+action,{data})).status(),401);
   assert.equal((await request.post(tls+'/api/network/wifi/'+action,{data})).status(),400);
   assert.equal((await request.post(tls+'/api/network/wifi/'+action,{headers:{RequestVerificationToken:csrf,Origin:'https://evil.example'},data})).status(),403);
   assert.equal(wifiRequests.length,before,'Rejected Wi-Fi mutations must not reach the agent');
   assert.equal((await request.post(tls+'/api/network/wifi/'+action,{headers:{RequestVerificationToken:csrf},data})).status(),200);
  }
  assert.equal(wifiRequests.find(r=>r.path.endsWith('/connect')).body.password,'  fixture password ');
  assert.equal((await anonymous.request.get(tls+'/local/network/wifi',{maxRedirects:0})).status(),404);await anonymous.close();
  assert.equal((await request.get(tls+'/api/network/wifi')).status(),200);
  await page.goto(tls+'/settings/network');await page.getByRole('heading',{name:'Wi-Fi',exact:true}).waitFor();
  const wifiCsrf=await page.locator('meta[name=xur-csrf]').getAttribute('content');
  assert(wifiCsrf);
  const originalWifiCount=wifiRequests.length;
  await page.getByRole('button',{name:'Scan for networks'}).click();await page.locator('.wifi-connect').waitFor();
  await page.getByLabel('Wi-Fi password').fill('  fixture password ');await page.getByRole('button',{name:'Connect to Wi-Fi'}).click();await page.locator('.wifi-message').filter({hasText:'Saved for automatic reconnection'}).waitFor();
  assert.equal(wifiRequests.length,originalWifiCount+2,'The real authenticated page must forward one scan and one connection');
  assert.equal(await page.getByLabel('Wi-Fi password').inputValue(),'');
  // A development build serves source assets; published compression checks below
  // require the release bundle. Allow Wi-Fi validation without publishing it.
  if(global.process.argv.includes('--wifi-only')){console.log(JSON.stringify({suite:'WifiWebSecurity',https:true,authenticatedPage:true,anonymousDenied:true,csrfRequired:true,crossOriginDenied:true,privateConsoleHidden:true,passwordPrivacy:true}));return;}
  const headers={RequestVerificationToken:csrf,'Accept-Encoding':'gzip'};
  const first=await request.get(tls+'/api/status',{headers});assert.equal(first.status(),200);assert.equal(first.headers()['content-encoding'],'gzip');assert(first.headers().etag);assert((await first.json()).bootId);
  const same=await request.get(tls+'/api/status',{headers:{...headers,'If-None-Match':first.headers().etag}});assert.equal(same.status(),304);assert.equal((await same.body()).length,0);
  const plainPoll=await request.get(tls+'/api/status',{headers:{'Accept-Encoding':'gzip'}});assert.equal(plainPoll.headers()['content-encoding'],undefined);
  assert.equal((await request.get(tls+'/api/status',{headers:{...headers,RequestVerificationToken:'invalid'}})).status(),400);
  const logs=await request.get(tls+'/api/logs',{headers});assert.equal(logs.headers()['content-encoding'],'gzip');assert((await logs.text()).includes(logBody));assert((await logs.text()).includes('Web manager (current process)'));
  const unchangedLogs=await request.get(tls+'/api/logs',{headers:{...headers,'If-None-Match':logs.headers().etag}});assert.equal(unchangedLogs.status(),304);
  const diagnostic=await request.get(tls+'/api/diagnostics/display');assert.equal(diagnostic.status(),200);const report=await diagnostic.json();assert(report.applicationLogs.includes(logBody));assert(report.displayError);assert.deepEqual(report.inventory,[]);
  assert.equal(fs.statSync(path.join(root,'response-spool')).mode&0o777,0o700);assert.deepEqual(fs.readdirSync(path.join(root,'response-spool')),[]);
  const cross=await request.post(tls+'/auth/logout',{headers:{...headers,Origin:'https://evil.example'},maxRedirects:0});assert.equal(cross.status(),403);
  assert.equal((await request.post(tls+'/api/auth/login',{headers:{Origin:'https://evil.example'},data:{username:'owner@example.test',password}})).status(),403);
  assert.equal((await request.get(tls+'/api/status',{headers:{...headers,'Sec-Fetch-Site':'same-site'}})).status(),403);
  assert.equal((await request.post(tls+'/auth/logout',{maxRedirects:0})).status(),400);
  const cancel=await request.post(tls+'/profiles/cancel',{headers,form:{operationId:'stale-operation'},maxRedirects:0});assert.equal(cancel.status(),302);assert(cancel.headers().location.startsWith('/profiles?error='));
  const css=await request.get(tls+'/setup.css',{headers:{'Accept-Encoding':'br'}});assert.equal(css.status(),200);assert.equal(css.headers()['content-encoding'],'br');assert(css.headers().etag);assert.notEqual(css.headers()['cache-control'],'no-store');
  const cssCached=await request.get(tls+'/setup.css',{headers:{'Accept-Encoding':'br','If-None-Match':css.headers().etag}});assert.equal(cssCached.status(),304);
  const stylesheet=await page.locator('link[rel=stylesheet][href*="setup."]').first().getAttribute('href');
  assert.match(stylesheet,/^\/setup\.[\w-]+\.css$/);
  assert.match((await request.get(tls+stylesheet)).headers()['cache-control'],/immutable/);
  const font=await request.get(tls+'/fonts/IBMPlexSans.ttf',{headers:{'Accept-Encoding':'br'}});
  assert.equal(font.headers()['content-encoding'],'br');assert.match(font.headers()['cache-control'],/max-age=3600/);
  for(const result of [css,cssCached,font,first,cross])assert.equal(result.headers().server,undefined);
  // Hold each Settings read until all five have arrived. The deadline only
  // releases hung requests, so this does not depend on a page timing budget.
  const pending=new Set(['/application-updates','/diagnostics/ssh','/huggingface','/timezone','/ntp']);
  let release;
  const barrier=new Promise(resolve=>release=resolve);
  settingsProbe=url=>{
   if(!pending.delete(url))return;
   if(!pending.size)release();
   return barrier;
  };
  const deadline=setTimeout(()=>release([...pending]),5000);
  const settings=await request.get(tls+'/settings');
  clearTimeout(deadline);settingsProbe=null;
  assert.equal(settings.status(),200);
  assert.equal(pending.size,0,'Settings reads all five agent endpoints');
  assert.equal(await barrier,undefined,'Settings should issue independent reads concurrently');
  const keyResponse=await request.post(tls+'/api/api-keys',{headers,data:{name:'security test',scope:'diagnostics',days:1}});assert.equal(keyResponse.status(),201);assert.equal(keyResponse.headers()['content-encoding'],undefined);
  const issued=await keyResponse.json();const api=await request.get(tls+'/api/status',{headers:{Authorization:'Bearer '+issued.token}});assert.equal(api.status(),200);
  assert.equal((await request.get(tls+'/api/status',{headers:{Authorization:'Bearer '+issued.token,Origin:'https://evil.example'}})).status(),403);
  const traceUrl=tls+'/diagnostics/traces';
  assert.equal((await request.post(traceUrl+'/start')).status(),400);
  assert.equal((await request.post(traceUrl+'/start',{headers:{...headers,Origin:'https://evil.example'}})).status(),403);
  assert.equal((await request.get(traceUrl,{headers:{Authorization:'Bearer '+issued.token}})).status(),403);
  assert.equal((await (await request.get(traceUrl)).json()).id,null);
  const diagnostics=await context.newPage();
  await diagnostics.goto(tls+'/diagnostics');
  await diagnostics.click('#trace-start');
  await diagnostics.waitForSelector('#trace-stop');
  assert.equal((await request.post(traceUrl+'/start',{headers})).status(),409);
  failWorkloads=true;
  assert.equal((await request.get(tls+'/profiles?token=private-query')).status(),200);
  failWorkloads=false;
  await diagnostics.click('#trace-stop');
  await diagnostics.waitForSelector('#trace-results');
  assert.match(await diagnostics.locator('#trace-list').innerText(),/GET \/profiles .*2 retries/);
  assert.match(await diagnostics.locator('#trace-warning').textContent(),/agent/);
  const download=tls+await diagnostics.locator('#trace-download').getAttribute('href');
  const result=await request.get(download);
  assert.equal(result.status(),200);assert.match(result.headers()['cache-control'],/no-store/);
  const body=await result.text();
  assert(!body.includes('private-query')&&!body.includes(issued.token)&&!body.includes(csrf));
  const spans=JSON.parse(body).resourceSpans.flatMap(service=>service.scopeSpans.flatMap(scope=>scope.spans));
  const profile=spans.find(s=>s.name==='GET /profiles');
  assert.equal(profile.kind,2);assert.match(profile.traceId,/^[a-f0-9]{32}$/);
  assert(spans.some(s=>s.name==='Read profile state'&&s.parentSpanId===profile.spanId));
  assert.equal(exports.length,0);
  await diagnostics.click('#trace-send');
  await diagnostics.getByText(/did not confirm receipt/).waitFor();
  assert.equal(exports.length,1);assert.equal((await (await request.get(download)).text()),body);
  await diagnostics.click('#trace-send');
  await diagnostics.getByText(/collector received/).waitFor();
  assert.equal(exports.length,2);
  for(const upload of exports){
   assert.equal(upload.url,'/v1/traces');assert.equal(upload.body,body);
   assert.equal(upload.headers['content-type'],'application/json');
   assert(!upload.headers.cookie&&!upload.headers.authorization);
  }
  await diagnostics.click('#trace-clear');await diagnostics.waitForSelector('#trace-start');
  assert.equal((await request.get(download)).status(),404);
  await diagnostics.close();
  const cached=await page.evaluate(async()=>{const a=await window.xurFetch('/api/status');const b=await window.xurFetch('/api/status');return {first:await a.json(),next:await b.json(),status:b.status};});assert.equal(cached.status,200);assert.deepEqual(cached.first,cached.next);
  let samples=0;await page.route('**/api/network-usage*',async route=>{
   const since=new URL(route.request().url()).searchParams.get('since');samples++;const at=samples===1?'2026-09-19T00:00:00Z':'2026-09-19T00:00:05Z';
   if(samples===2)assert.equal(since,'2026-09-19T00:00:00Z');
   await route.fulfill({status:200,contentType:'application/json',headers:since?{'X-Xur-History-Delta':'true'}:{},body:JSON.stringify({capturedAt:at,adapters:[{name:'eth0',state:'up',reading:{at},history:[{at,receivedBytes:samples}]}]})});
  });
  const history=await page.evaluate(async()=>{await window.xurTelemetry('/api/network-usage?minutes=15');await window.xurTelemetry('/api/network-usage?minutes=15');return (await window.xurTelemetry('/api/network-usage?minutes=15')).adapters[0].history;});assert.equal(history.length,2);assert.equal(history[1].receivedBytes,3);
  const bad=await request.post(tls+'/auth/login',{form:{username:'owner@example.test',password},maxRedirects:0});assert.equal(bad.status(),302);assert.equal(bad.headers().location,'/login?error=refresh');
  assert.equal((await request.get(tls+'/local/login')).status(),404);
  const oldCookie=cookies.find(c=>c.name==='xur.session').value;await stop();await start(request);
  const setup=await request.get(tls+'/setup-account',{maxRedirects:0});assert.equal(setup.status(),302);assert.equal(setup.headers().location,'/');
  assert.equal((await context.cookies()).find(c=>c.name==='xur.session').value,oldCookie);
  const remembered=(await context.cookies()).find(c=>c.name==='xur.session');assert.equal(remembered.sameSite,'Lax');assert(remembered.expires>Date.now()/1000+399*86400);
  const returnPage=await context.newPage();
  await returnPage.route('https://external.example.test/**',route=>route.fulfill({contentType:'text/html',body:'<a href="'+tls+'/login">Return to Xur</a>'}));
  await returnPage.goto('https://external.example.test/');
  await returnPage.getByRole('link',{name:'Return to Xur'}).click();await returnPage.waitForURL(tls+'/');
  // Previously issued Strict cookies recover through the login page's same-origin
  // check even when the initial external navigation withholds the cookie.
  await context.addCookies([{...remembered,sameSite:'Strict'}]);
  await returnPage.goto('https://external.example.test/');
  await returnPage.getByRole('link',{name:'Return to Xur'}).click();await returnPage.waitForURL(tls+'/');
  assert.equal((await context.cookies()).find(c=>c.name==='xur.session').sameSite,'Lax');
  assert.equal(passwordSaves,explicitSave?1:0,'Returning through an external link never submits credentials again');
  await returnPage.close();
  console.log(JSON.stringify({suite:'HttpsLogin',result:'Passed',httpRedirect:true,plaintextMutationsDenied:true,oldFormSurvivesRestart:true,secureCookies:true,staleFormRecovery:true,privateServeSocket:true,loginSurvivesRestart:true,externalLinkPersistence:true,legacyStrictCookieRecovery:true,cancelRedirect:true,validatedCompression:true,conditionalPolling:true,liveNotice:true,sharedAgentReads:true,circuitReconnect:true,circuitLogout:true,circuitRestart:true,circuitIsolation:true,liveDeltas:true,privateSetup:true,privateLargeResponseSpool:true,precompressedStaticAssets:true,crossOriginDenied:true}));
 }finally{await stop();agent?.closeAllConnections();if(agent)await new Promise(resolve=>agent.close(resolve));collector?.closeAllConnections();collector?.close();await browser?.close();fs.rmSync(root,{recursive:true,force:true});}
})().catch(e=>{console.error(e.message);process.exitCode=1;});
