const {chromium}=require('../../.build/browser/node_modules/playwright');
const {execFileSync}=require('child_process'),fs=require('fs'),path=require('path'),assert=require('assert/strict');
(async()=>{
 const out=path.resolve('.build/fast/control-panel');fs.mkdirSync(out,{recursive:true});
 execFileSync(process.env.XUR_DOTNET||'dotnet',['run','--project','tests/Xur.Unit.Tests','-c','Release','--artifacts-path','.build/dotnet','--','--control-panel-render',out],{stdio:'pipe'});
 const browser=await chromium.launch({headless:true});
 try{
 const page=await browser.newPage();let mutations=0;
 const studioUrl='https://training.example.ts.net:8444/';
 await page.context().route(studioUrl,r=>r.fulfill({body:'Studio fixture'}));
 await page.addInitScript(()=>{
  window.xurLive={localTime(){},watch(topic,receive){
   if(topic==='gpu-sample')window.updateGpuSample=receive;
   if(topic==='unsloth'){window.setStudio=receive;return;}
   if(!topic.startsWith('http:'))return;
   const [,service,range]=topic.split(':'),minutes=Number(range),at='2026-11-01T12:00:00Z';
   if(service==='gateway')return receive(null,true);
   const routes=service==='agent'?[]:[
    {method:'GET',template:'/api/updates',requests:187,clientErrors:0,serverErrors:1,p99Ms:213,p95Ms:202,p50Ms:191,history:[{at,requests:3,p99Ms:221}]},
    {method:'POST',template:'/api/profiles/{id}/preview',requests:7,clientErrors:1,serverErrors:0,p99Ms:8,p95Ms:7,p50Ms:6,history:[{at,requests:2,p99Ms:8}]}];
   receive({service,minutes,at,stepSeconds:({15:15,60:60,1440:900})[minutes],routes});
  }};
 });
 await page.route('http://home.test/**',r=>{
  const u=new URL(r.request().url());if(r.request().method()==='POST'){mutations++;return r.fulfill({body:'accepted'});}
  if(u.pathname.startsWith('/api/'))return r.fulfill({status:503,body:'unavailable'});
  if(u.pathname==='/home-unsloth')return r.fulfill({path:path.join(out,'home-unsloth.html')});
  const asset=/\.(css|js|ttf|svg)$/.test(u.pathname),file=asset?'src/Xur.Control/wwwroot'+u.pathname:path.join(out,u.pathname==='/monitoring/http'?'http-performance.html':u.pathname==='/monitoring'?'monitoring.html':'home.html');
  return r.fulfill({body:fs.readFileSync(file),contentType:u.pathname.endsWith('.css')?'text/css':u.pathname.endsWith('.js')?'application/javascript':u.pathname.endsWith('.ttf')?'font/ttf':u.pathname.endsWith('.svg')?'image/svg+xml':'text/html'});
 });
 for(const [label,width,height] of [['desktop',1440,1000],['mobile',390,844]]){
  await page.setViewportSize({width,height});await page.goto('http://home.test/');
  await page.getByRole('heading',{name:'Control panel',exact:true}).waitFor();
  assert(await page.locator('.brand img').evaluate(img=>img.complete&&img.naturalWidth>0),'Brand icon must load');
  assert.equal(await page.locator('#network-panels').count(),0);
  assert.equal(await page.locator('.control-resources').count(),0);
  await page.getByText('An update is ready.',{exact:false}).waitFor();
  await page.locator('.profile-workload').getByText('Gaming',{exact:true}).waitFor();
  assert.equal(await page.locator('form[action="/updates/all"]').count(),1);
  await page.locator('input[name=id][value="2"]').check();assert.equal(mutations,0,'Selection alone must not apply a profile');
  await page.locator('#home-reboot').click();assert(await page.getByRole('dialog').isVisible());
  await page.locator('#home-reboot-cancel').click();assert.equal(mutations,0,'Cancelling reboot must not send a mutation');
  const launcher=page.locator('.control-heading + #home-unsloth');
  const open=page.getByRole('link',{name:/Unsloth Studio.*Open Studio in a new tab/});
  assert(await launcher.isHidden());
  await page.goto('http://home.test/home-unsloth');
  assert(await launcher.isVisible()&&await open.isHidden(),'Reserve space while checking the running Studio connection');
  const profileTop=(await page.locator('.control-profile').boundingBox()).y;
  await page.evaluate(()=>window.setStudio({running:true,ready:false,needsPassword:true}));
  assert.equal(await launcher.getAttribute('href'),'/unsloth');
  await launcher.getByText('Setup required').waitFor();
  await launcher.getByText('View status').waitFor();
  assert(await open.isHidden());
  await launcher.focus();
  await page.evaluate(url=>window.setStudio({running:true,ready:true,url}),studioUrl);
  assert(await open.isVisible()&&await open.evaluate(el=>el===document.activeElement));
  assert(await open.getByText('Running',{exact:true}).isVisible());
  assert(await open.getByText('View status').isHidden());
  assert(await open.locator('img').evaluate(img=>img.complete&&img.naturalWidth>0));
  assert.equal((await page.locator('.control-profile').boundingBox()).y,profileTop,'Connecting Studio must not move the profile controls');
  const [studio]=await Promise.all([page.waitForEvent('popup'),label==='desktop'?page.keyboard.press('Enter'):open.getByText('Open Studio').click()]);
  assert.equal(studio.url(),studioUrl);
  assert(await studio.evaluate(()=>window.opener===null));
  await studio.close();
  await launcher.blur();
  assert(!(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth+1)),label+' home overflow');
  await page.screenshot({path:path.join(out,label+'.png'),fullPage:true});
  for(const [snapshot,failed] of [[{running:false},false],[null,true]]){
   await page.evaluate(([data,error])=>window.setStudio(data,error),[snapshot,failed]);
   assert(await launcher.isHidden());
   assert.equal(await launcher.getAttribute('href'),'/unsloth','Clear stale Studio URLs');
   await page.evaluate(url=>window.setStudio({running:true,ready:true,url}),studioUrl);
   assert(await open.isVisible());
  }
  if(label==='mobile')await page.locator('.mobile-nav-more>summary').click();
  const robotLink=page.getByRole('link',{name:'Robot',exact:true}).filter({visible:true});
  assert(await robotLink.isVisible());assert.equal(await robotLink.getAttribute('href'),'/robot');
  assert.equal(await page.getByRole('link',{name:'Robotics setup',exact:true}).count(),0);
  assert.equal(await page.locator('a[href="/robotics"]').count(),0);
  await page.getByRole('link',{name:'Monitoring',exact:true}).filter({visible:true}).click();await page.getByRole('heading',{name:'Monitoring',exact:true}).waitFor();
  const disks=page.locator('.control-disk');
  assert.deepEqual(await disks.locator('.control-disk-path').allTextContents(),['/dev/nvme0n1','/dev/nvme1n1','/dev/nvme2n1','/dev/sdb','/dev/sdc','/dev/sda']);
  for(const [model,used] of [['System SSD',476*2**30],['Data SSD',200*2**30],['Project NVMe',890*2**30],['Archive HDD',1580*2**30],['Scratch SSD',292*2**30]]){
   const disk=disks.filter({has:page.getByRole('link',{name:model,exact:true})});
   assert.equal(await disk.locator('meter').getAttribute('value'),String(used),model+' mounted usage');
  }
  const archive=disks.filter({has:page.getByRole('link',{name:'USB archive',exact:true})});
  await archive.getByText('Not mounted',{exact:true}).waitFor();
  assert.equal(await archive.locator('meter').count(),0,'Unmounted disks must not report usage');
  assert.equal(await page.locator('[data-usage]').count(),5);
  assert.equal(await page.locator('[data-usage="0000:04:00.0"] meter').isVisible(),false);
  await page.evaluate(()=>window.updateGpuSample({capturedAt:new Date().toISOString(),gpus:[]}));
  assert.equal(await page.locator('.control-vram [data-usage]').count(),0);
  await page.evaluate(()=>window.updateGpuSample({capturedAt:new Date().toISOString(),gpus:[
    {device:{pci:'0000:05:00.0',displayName:'GPU 5'},reading:{memoryUsedMiB:2048,memoryTotalMiB:8192}}]}));
  const card=page.locator('[data-usage="0000:05:00.0"]');
  assert.equal(await card.locator('a').getAttribute('href'),'/gpus#gpu-0000-05-00-0');
  assert.equal(await card.locator('[data-usage-text]').textContent(),'2.0 / 8.0 GiB');
  assert.equal(await page.locator('#network-panels').count(),1);
  assert(!(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth+1)),label+' monitoring overflow');
  assert.equal(await page.locator('.dashboard-metrics').count(),1);
  await page.getByRole('link',{name:'HTTP performance'}).click();
  await page.locator('#http-template').filter({hasText:'GET /api/updates'}).waitFor();
  assert.equal(await page.locator('#http-p99').textContent(),'p99 213.0 ms');
  assert.equal(await page.locator('#http-bars i').count(),1,'Missing intervals must stay empty');
  assert.equal(await page.locator('#http-rows .low').count(),1);
  await page.locator('#http-bars').press('ArrowLeft');
  assert.match(await page.locator('#http-reading').textContent(),/No samples/);
  await page.getByRole('button',{name:'POST /api/profiles/{id}/preview'}).click();
  assert.match(await page.locator('#http-template').textContent(),/preview/);
  await page.locator('#http-filter').fill('UPDATES');
  assert.equal(await page.locator('#http-rows tr').count(),1);
  await page.locator('#http-minutes').selectOption('1440');
  await page.locator('#http-bars span:nth-child(96)').waitFor();
  assert(!(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth+1)),label+' HTTP monitoring overflow');
  await page.locator('#http-service').selectOption('agent');
  await page.getByText(/No requests recorded/).waitFor();
  await page.locator('#http-service').selectOption('gateway');
  await page.getByText(/HTTP history is unavailable/).waitFor();
  assert(await page.locator('#http-chart').isHidden());
  assert.equal(mutations,0,'Monitoring must remain read-only');
 }
 console.log(JSON.stringify({suite:'ControlPanelUi',result:'Passed',desktopAndMobile:true,monitoringMoved:true,explicitLoad:true,rebootConfirmation:true,unknownVramNotZero:true}));
 }finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
