const {chromium}=require('../../.build/browser/node_modules/playwright');
const fs=require('node:fs'),assert=require('node:assert/strict');
(async()=>{
 const out='.build/evidence/storage-dashboard';
 const fixtures=process.env.XUR_RENDER_OUTPUT||'.build/fast/control-panel';
 fs.mkdirSync(out,{recursive:true});
 const browser=await chromium.launch({headless:true});
 try{
  const page=await browser.newPage(),errors=[],starts=[];
  const sharePath='/var/mnt/xur-smb/smb-'+'b'.repeat(32);
  page.on('pageerror',error=>errors.push(error.message));
  page.setDefaultTimeout(5000);
  let fail=false,visits=0,coldScan=false,canMove=true;
  let storageFixture='storage';
  let fileJob=null;
  const fileMoves=[],jobRequests=[];
  const inventory=()=>({scanning:false,
    filesystems:['/dev/nvme0n1p2','/dev/nvme2n1p1','/dev/sdb1','/dev/sdc1','/dev/mapper/data'].map(source=>({source,bytes:2**40})),
    inventory:{canMove,items:[{id:'1'.repeat(64),name:'Qwen/Qwen4-32B',paths:['/var/lib/xur/models/huggingface/hub/models--Qwen--Qwen4-32B'],folders:['/var/lib/xur/models/huggingface/hub/models--Qwen--Qwen4-32B']},{id:'2'.repeat(64),paths:['/data/training/Studio training set']}]}
   });
  await page.addInitScript(()=>{
   if(location.pathname==='/files')window.xurLive={localTime(){},watch(topic,receive){
    if(topic==='storage')window.finishScan=receive;
    if(topic==='file-moves')window.fileProgress=receive;
    return ()=>{if(topic==='storage')delete window.finishScan;if(topic==='file-moves')delete window.fileProgress;};
   }};
  });
  await page.route('https://storage.test/**',async route=>{
   const req=route.request(),path=new URL(req.url()).pathname;
   if(req.method()==='POST')assert.equal(req.headers().requestverificationtoken,'fixture-only');
   if(path==='/api/storage/moves/preview'){
    const request=req.postDataJSON();
    if(fail)return route.fulfill({status:409,json:{error:request.group==='containers'?
     'Container storage cannot use /var/mnt/xur/a111-b222/xur because it is writable by everyone. Restrict write access to root on this folder or choose another drive.':
     'Insufficient storage for this move.'}});
    const bytes=request.group==='containers'?93*2**30:request.items?.reduce((n,id)=>n+[0,62,25,15,6][Number(id[0])]*2**30,0);
    const available=(request.destination==='a111-b222'?824:128)*2**30;
    const protection=request.group==='containers'&&request.destination==='a111-b222'?
     {path:'/var/mnt/xur/11111111-2222-3333-4444-555555555555',currentMode:'0777',protectedMode:'1777',digest:'drive'}:null;
    return route.fulfill({json:{request,digest:'review',profile:'Local assistant',workloads:['Unsloth'],
     services:[{id:'t3-code',name:'T3 Code',revision:3,failed:false},{id:'tools',name:'Build tools',revision:1,failed:true}],
     estimate:bytes?{bytes,available,required:bytes+10*2**30,protection}:null}});
   }
   if(path==='/api/storage/moves'){
    if(req.method()==='POST'){
     starts.push(req.postDataJSON());
     return route.fulfill({status:202,json:{id:'move1',stage:'Preparing',busy:true,message:'Checking storage'}});
    }
    return route.fulfill({json:{id:'move1',stage:'Complete',busy:false,message:'Reloaded Local assistant.'}});
   }
   if(path==='/api/storage/usage'&&coldScan){
    coldScan=false;
    return route.fulfill({json:{scanning:true,filesystems:[],inventory:null}});
   }
   if(path==='/api/storage/usage')return route.fulfill({json:inventory()});
   if(path==='/api/files/roots')return route.fulfill({json:[]});
   if(path==='/api/storage/files/transfer'||path.startsWith('/api/jobs')){
    jobRequests.push(path);return route.fulfill({status:404});
   }
   if(path==='/api/storage/files/move'){
    const body=req.postDataJSON();
    fileMoves.push({source:new URL(req.url()).searchParams.get('path'),...body});
    fileJob={id:'transfer'+fileMoves.length,name:body.destination.split('/').at(-1),destination:body.destination,verify:body.verify,stage:'Complete',busy:false};
    return route.fulfill({status:202,json:{ok:true,transfer:{...fileJob,stage:'Checking',busy:true}}});
   }
   if(path==='/api/storage/mounts')return route.fulfill({json:[
    ['system','/var','/dev/nvme0n1p2',500,24],['projects','/projects','/dev/nvme2n1p1',1024,128],
    ['data','/data','/dev/mapper/data',1024,824],['scratch','/scratch','/dev/sdc1',500,208],['archive','/archive','/dev/sdb1',2048,468],
    ['remote',sharePath,'//nas.example/models',8192,3072,'cifs']
   ].map(([id,path,source,bytes,available,type])=>({id,path,source,type,bytes:bytes*2**30,available:available*2**30,readOnly:id==='scratch'}))});
   if(path==='/api/storage/files/list'&&new URL(req.url()).searchParams.get('id')==='remote'){
    const params=new URL(req.url()).searchParams,folder=params.get('path');
    if(folder==='missing')return route.fulfill({status:400,json:{error:'Folder unavailable.'}});
    if(folder==='snapshots'){
     const query=params.get('q');
     const entries=query==='recent'?[{kind:'folder',name:'Recent runs'}]:[];
     return route.fulfill({json:{ok:true,truncated:!query,entries}});
    }
    const folders=folder==='archive'?['Experiments','Fine-tunes','Training data']:folder?[]:['archive','snapshots'];
    return route.fulfill({json:{ok:true,truncated:false,entries:folders.map(name=>({kind:'folder',name}))}});
   }
   if(path==='/api/storage/files/list')return route.fulfill({json:{ok:true,truncated:false,entries:[
    {kind:'folder',name:'Studio training set'},{kind:'folder',name:'Validation images'},
    {kind:'file',name:'Spring experiments.zip',allocated:8*2**30},{kind:'file',name:'README.md',allocated:8192},
    {kind:'link',name:'latest.pt'}
   ]}});
   if(path==='/api/storage/files/size'&&new URL(req.url()).searchParams.get('path')==='training')
    return route.fulfill({json:{bytes:45*2**30,children:{'Studio training set':{bytes:25*2**30,partial:false,scanning:false},'Validation images':{bytes:12*2**30,partial:false,scanning:false}}}});
   if(path==='/api/storage/files/size')return route.fulfill({json:{bytes:({system:476,projects:890,archive:1580,scratch:292,data:200,remote:5120})[new URL(req.url()).searchParams.get('id')]*2**30}});
   if(path.startsWith('/api/'))return route.fulfill({status:503,body:'unavailable'});
   if(path==='/storage')visits++;
   const fixture=({'/storage':storageFixture,'/models':'models','/files':'files','/storage/network':'network-shares'})[path];
   const file=fixture?fixtures+'/'+fixture+'.html':path==='/vendor/ag-grid/ag-grid-community.min.js'?
    'src/Xur.Control/.build/libman/ag-grid/dist/ag-grid-community.min.js':'src/Xur.Control/wwwroot'+path;
   return route.fulfill({body:fs.readFileSync(file),contentType:path.endsWith('.js')?'application/javascript':path.endsWith('.css')?'text/css':path.endsWith('.ttf')?'font/ttf':path.endsWith('.svg')?'image/svg+xml':'text/html'});
  });
  const bar=page.getByRole('navigation',{name:'Storage manager'});
  const tab=name=>bar.getByRole('link',{name,exact:true});
  const select=async name=>{
   await tab(name).click();
   await tab(name).and(bar.locator('[aria-current=page]')).waitFor();
   assert.equal(await bar.locator('[aria-current]').count(),1);
  };
  for(const width of [1440,1024,768,390,320]){
   await page.setViewportSize({width,height:900});
   await page.goto('https://storage.test/storage');
   const checkWidth=async()=>assert(!(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth+1||[...document.querySelectorAll('.storage-tabs,.storage-tabs a,.item-list,.storage-overview,.drive-controls,.drive-rail,.overview-share,dialog[open]')].some(e=>e.scrollWidth>e.clientWidth+1))),'Overflow at '+width);
   await checkWidth();
   const menu=page.getByRole('navigation',{name:'Primary navigation'});
   const more=menu.locator('.mobile-nav-more summary');
   if(width<700)await more.click();
   assert(await menu.locator('a.active:visible').filter({hasText:'Storage manager'}).isVisible());
   assert.equal(await menu.locator('a[href="/files"],a[href="/models"]').count(),0);
   if(width<700)await more.click();
   assert.deepEqual((await bar.getByRole('link').allTextContents()).map(t=>t.trim()),['Overview','Files','Models','Move files','Disks','SSD TRIM','Shares','Defaults']);
   assert.equal(await tab('Overview').getAttribute('aria-current'),'page');
   assert(await page.locator('#move-search').isHidden());
   assert(await page.locator('#trim-heading').isHidden());
   assert(await page.getByRole('status').isVisible(),'Usage status remains visible at '+width);
   assert.equal(await page.locator('.drive-rail').count(),5);
   assert.equal(await page.locator('.drive-segment').count(),5);
   assert.match(await page.locator('.capacity-summary').innerText(),/3.4 TiB.*used of 5 TiB on local drives/s);
   assert.match(await page.locator('.capacity-free').innerText(),/6 GiB reserved.*1.6 TiB.*free/s);
   assert.equal(await page.locator('.drive-title a').first().innerText(),'System SSD');
   assert.equal(await page.locator('.drive-rail.drive-low').count(),1);
   const colors=await page.evaluate(()=>['.drive-segment','.drive-track span'].map(s=>[...document.querySelectorAll(s)].map(e=>getComputedStyle(e).backgroundColor)));
   assert.deepEqual(colors[0],colors[1]);
   assert.equal(new Set(colors[0]).size,5);
   const stripUsed=await page.locator('.drive-segment').evaluateAll(segments=>segments.reduce((a,b)=>a+parseFloat(b.style.width),0));
   assert(Math.abs(stripUsed-100*(476+890+1580+292+200)/(500+1024+2048+500+1024))<0.001);
   const shares=page.locator('.overview-shares'),remote=shares.locator('.overview-share').filter({hasText:'NAS models'});
   assert.equal(await shares.locator('.overview-share').count(),3);
   assert.match(await remote.innerText(),/5 TiB used of 8 TiB.*3 TiB free.*62\.5% used/s);
   assert.equal(new URL(await remote.getByRole('link').getAttribute('href'),page.url()).searchParams.get('location'),sharePath);
   const shareColor=await remote.locator('svg').evaluate(icon=>getComputedStyle(icon).color);
   const disconnected=shares.locator('.overview-share').filter({hasText:'NAS datasets'});
   assert.equal(await disconnected.locator('meter').count(),0);
   assert.equal(await disconnected.getByRole('link').getAttribute('href'),'/storage/network');
   assert.equal(await shares.locator('[data-drive-filter]').count(),0);
   assert.equal(await page.locator('[data-view=low] span').innerText(),'2');
   await page.screenshot({path:out+'/dashboard-'+width+'.png'});
   await page.getByRole('button',{name:/Low space/}).click();
   assert.deepEqual(await page.locator('.drive-rail:visible .drive-title a').allTextContents(),['System SSD']);
   assert.deepEqual(await shares.locator('.overview-share:visible a').allTextContents(),['datasets']);
   if(width===1440)await page.screenshot({path:out+'/low-space-1440.png'});
   assert.match(await page.locator('.space-action').innerText(),/83 GiB in 3 movable items/);
   await page.getByRole('link',{name:'Review files on System SSD'}).click();
   assert.equal(await page.locator('#move-filter').inputValue(),'system');
   assert.equal(await page.locator('.move-item:visible').count(),3);
   assert.equal(await page.locator('.move-item input:checked').count(),0);
   await select('Overview');
   await page.getByRole('button',{name:'Categories'}).click();
   await page.getByText('Folder usage',{exact:true}).waitFor();
   assert.equal(await page.locator('.storage-breakdown .storage-usage-row:visible').count(),5);
   assert(await page.locator('#persistent-volumes').isVisible());
   assert(await page.locator('#drive-sort').isHidden());
   assert(await shares.isHidden());
   await checkWidth();
   if(width===1440)await page.screenshot({path:out+'/categories-1440.png'});
   await page.getByRole('button',{name:/All storage/}).click();
   for(const [key,first] of [['free','Data SSD'],['name','Archive HDD'],['capacity','Archive HDD'],['full','System SSD']]){
    await page.locator('#drive-sort').selectOption(key);
    assert.equal(await page.locator('.drive-title a').first().innerText(),first);
    assert.equal(await page.locator('.drive-segment').first().getAttribute('data-color'),await page.locator('.drive-rail').first().getAttribute('data-color'));
    if(key!=='name'){
     assert.equal(await shares.locator('.overview-share a').first().textContent(),key==='full'?'datasets':'NAS models');
     assert.equal(await shares.locator('.overview-share a').last().textContent(),'NAS datasets','Missing space sorts last');
    }
   }
   await page.locator('.drive-segment').first().click();
   assert(await page.locator('.drive-rail').first().evaluate(row=>row.contains(document.activeElement)));
   const snapshot=visits;
   await tab('Overview').press('End');
   assert(await tab('Defaults').evaluate(e=>e===document.activeElement));
   await page.keyboard.press('ArrowRight');
   assert(await tab('Overview').evaluate(e=>e===document.activeElement));
   await page.keyboard.press('ArrowLeft');
   await page.keyboard.press('Enter');
   await page.locator('#storage-default').waitFor();
   assert.equal(await page.locator('.storage-heading form').getAttribute('action'),'/storage/refresh?view=defaults');
   await checkWidth();
   await tab('Defaults').blur();
   await page.screenshot({path:out+'/defaults-'+width+'.png'});
   const storage=page.locator('#storage-containers');
   assert.deepEqual(await storage.locator('option').evaluateAll(options=>options.map(o=>o.value)),['system','a111-b222','a222-c333']);
   assert.equal(await storage.inputValue(),'system');
   await storage.selectOption('a111-b222');
   fail=true;
   await page.locator('form[data-group=containers] button').click();
   await page.getByText(/a111-b222\/xur because it is writable by everyone/).waitFor();
   assert(await page.locator('#move-confirm').isDisabled());
   assert(await page.locator('#move-interruption').isHidden());
   assert(await page.locator('#move-review').evaluate(dialog=>dialog.scrollWidth<=dialog.clientWidth+1));
   await page.locator('#move-cancel').click();
   fail=false;
   await page.locator('form[data-group=containers] button').click();
   await page.getByRole('button',{name:'Move 93 GiB'}).waitFor();
   assert.equal(await page.locator('#move-after').innerText(),'731 GiB');
   assert.match(await page.locator('#review-removal').innerText(),/T3 Code.*removing the original/);
   assert.match(await page.locator('#protection-mode').innerText(),/0777.*1777/);
   assert.match(await page.locator('#protection-path').innerText(),/^\/var\/mnt\/xur\//);
   assert(!await page.locator('#move-protect').isChecked());
   assert(await page.locator('#move-plan').evaluate(plan=>plan.scrollWidth<=plan.clientWidth+1));
   assert(await page.locator('#move-confirm').evaluate(button=>button.getBoundingClientRect().bottom<=innerHeight));
   await checkWidth();
   await page.screenshot({path:out+'/shared-drive-'+width+'.png'});
   await page.locator('#move-protect').check();
   assert(await page.locator('#move-confirm').isDisabled());
   await page.locator('#move-cancel').click();
   await storage.selectOption('a222-c333');
   await page.locator('form[data-group=containers] button').click();
   await page.getByRole('button',{name:'Move 93 GiB'}).waitFor();
   assert(await page.locator('#move-protection').isHidden());
   assert(!await page.locator('#move-protect').isChecked());
   await page.locator('#move-cancel').click();
   await storage.selectOption('system');
   await select('Disks');
   assert(await page.locator('.storage-table').isVisible());
   await checkWidth();
   await page.screenshot({path:out+'/disks-'+width+'.png'});
   assert(await page.locator('.storage-table').evaluate(e=>e.scrollWidth<=e.parentElement.clientWidth+1));
   await page.getByRole('button',{name:/^Unmounted/}).click();
   assert.equal(await page.locator('#disk-rows tr:visible').count(),1);
   assert(await page.getByText('USB archive',{exact:true}).isVisible());
   await page.locator('#disk-search').fill('projects');
   await page.locator('#disk-empty button').click();
   await page.locator('#disk-search').fill('/sysroot');
   assert.equal(await page.locator('#disk-rows tr:visible').count(),1);
   await page.locator('#disk-search').fill('');
   await select('SSD TRIM');
   assert(await page.locator('.storage-table').isHidden());
   await page.getByText('Schedule enabled',{exact:true}).waitFor();
   assert.match(await page.locator('.trim-schedule').innerText(),/Dec 14, 2026 · 00:30 MST/);
   assert.equal(await page.getByRole('button',{name:'Trim SSD'}).count(),1);
   await page.getByText('Scheduled TRIM',{exact:true}).click();
   await page.getByText(/Result=success/).waitFor();
   await checkWidth();
   await page.screenshot({path:out+'/trim-'+width+'.png'});
   await page.goBack();
   assert(await page.locator('.storage-table').isVisible());
   await page.goForward();
   assert(await page.getByText(/Result=success/).isVisible());
   await select('Overview');
   await page.getByRole('link',{name:'Show movable items on Data SSD'}).click();
   assert.equal(await tab('Move files').getAttribute('aria-current'),'page');
   assert.equal(visits,snapshot,'Dashboard tabs share one snapshot');
   assert.equal(await page.locator('#move-filter').inputValue(),'a111-b222');
   assert.equal(await page.locator('.move-item:visible').count(),1);
   await page.locator('#move-filter').selectOption('');
   assert.equal(await page.locator('.item-size').first().textContent(),'62 GiB');
   assert(await page.getByText('Studio export <April>.zip',{exact:true}).isVisible());
   await checkWidth();
   await page.mouse.move(0,0);
   await page.locator('#move-filter').blur();
   await page.screenshot({path:out+'/moves-'+width+'.png'});
   await page.locator('[data-move-scope=workspace]').click();
   assert.equal(await page.locator('.move-item:visible').count(),2);
   await page.getByLabel('Select visible').check();
   await page.getByText('2 selected · 31 GiB',{exact:true}).waitFor();
   await page.locator('[data-move-scope=library]').click();
   assert.equal(await page.locator('.move-item:visible').count(),2);
   assert.equal(await page.locator('.move-item:visible input:checked').count(),0);
   assert.equal(await page.locator('#move-reveal').innerText(),'2 hidden · Show all');
   await page.locator('#move-reveal').click();
   assert.equal(await page.locator('.move-item:visible input:checked').count(),2);
   await page.locator('#move-clear').click();
   assert(await page.locator('#move-open').isDisabled());
   await page.locator('#move-search').fill('Fine-tuning');
   assert.equal(await page.locator('.move-item:visible').count(),2);
   await page.locator('#move-filter').selectOption('system');
   assert.equal(await page.locator('.move-item:visible').count(),1);
   await page.getByRole('checkbox',{name:/Studio export/}).check();
   await page.locator('#move-search').fill('');
   await page.getByRole('checkbox',{name:/Qwen/}).check();
   await page.getByText('2 selected · 68 GiB').waitFor();
   await select('Defaults');
   await select('Move files');
   assert.equal(await page.locator('#move-filter').inputValue(),'system');
   assert.equal(await page.locator('.move-item input:checked').count(),2);
   for(const [name,selector] of [['Files','#usage-list .ag-row'],['Models','#model-filter'],['Shares','#network-shares']]){
    await select(name);
    await page.locator(selector).first().waitFor();
    if(name==='Files'){
     const table=page.locator('#usage-list');
     await table.getByText('476 GiB',{exact:true}).waitFor();
     await table.getByText('5 TiB',{exact:true}).waitFor();
     assert.equal(await table.locator('.file-usage-bar:visible').count(),6);
     assert.equal(await table.getByRole('link',{name:sharePath,exact:true}).evaluate(link=>getComputedStyle(link.closest('.file-cell').querySelector('svg')).color),shareColor,'Overview and Files share a connection color');
     assert(await table.evaluate(list=>list.querySelector('.ag-body-horizontal-scroll-viewport').scrollWidth<=list.querySelector('.ag-body-horizontal-scroll-viewport').clientWidth+1),'Files grid scrolls horizontally at '+width);
     const archive=table.getByRole('link',{name:'/archive',exact:true});
     assert.equal(await archive.evaluate(link=>getComputedStyle(link.closest('.file-cell').querySelector('svg')).color),colors[0][2]);
     assert(await table.getByText(width<880?'24 GiB free':'24 GiB',{exact:true}).isVisible());
    }
    if(name==='Models'){
     const models=page.locator('.model-library-row:visible');
     await page.getByRole('link',{name:'Change drive for Qwen/Qwen4-32B'}).waitFor();
     assert.equal(await models.first().getAttribute('data-bytes'),String(62*2**30));
     assert(await page.locator('.model-library-row>a').first().evaluate(link=>link.clientWidth>=link.parentElement.clientWidth-2));
     await page.locator('#model-movable').click();
     assert.equal(await models.count(),4,'Movable includes one managed repository and three external models');
     assert.equal(await models.locator('.model-import').count(),3);
     assert.equal(await models.locator('.model-change:visible').getAttribute('href'),'/storage?view=move#item-'+'1'.repeat(64));
     await page.locator('#model-filter').fill('nothing here');
     await page.locator('#model-reset').click();
     await page.locator('#model-filter').fill('gguf');
     assert.equal(await models.count(),2);
     await page.locator('#model-filter').fill('');
     await page.locator('#model-order').selectOption('name');
     assert.equal(await models.first().getAttribute('data-model'),'External fixture');
     await page.locator('#model-order').selectOption('size');
     await page.locator('#model-filter').blur();
     await page.mouse.move(0,0);
    }
    if(name==='Shares'){
     assert.equal(await page.locator('.share-row').filter({hasText:'NAS models'}).locator('.share-name svg').evaluate(icon=>getComputedStyle(icon).color),shareColor,'Files and Shares use the same color for a saved connection');
     const show=async id=>page.locator('[data-share-tab='+id+']').click();
     await show('hosted');
     await page.locator('#hosting-heading').waitFor();
     await checkWidth();
     await page.screenshot({path:out+'/hosted-'+width+'.png'});
     await page.locator('button[aria-controls=smb-host-form]').click();
     await page.locator('#smb-host-form input[name=name]').fill('Sample folder');
     await checkWidth();
     await page.goBack();
     await page.locator('#connections-heading').waitFor();
     await show('hosted');
     assert.equal(await page.locator('#smb-host-form input[name=name]').inputValue(),'Sample folder');
     await show('connections');
     const compose=page.locator('button[aria-controls=smb-connection-form]');
     await compose.click();
     await checkWidth();
     await compose.click();
     await compose.blur();
    }
    assert.equal(await page.locator('aside a[aria-current=page][href="/storage"]').count(),2);
    await checkWidth();
    await page.screenshot({path:out+'/'+name.toLowerCase()+'-'+width+'.png'});
   }
   await select('Move files');
   await page.getByText('2 selected · 68 GiB').waitFor();
   await page.locator('#move-open').click();
   await page.getByText('756 GiB',{exact:true}).waitFor();
   assert.deepEqual(await page.locator('#move-destination option').allTextContents(),['Data SSD','Project NVMe']);
   assert.match(await page.locator('#review-profile').innerText(),/reload/);
   assert.match(await page.locator('#review-profile').innerText(),/Unsloth/);
   assert.match(await page.locator('#review-services').innerText(),/T3 Code/);
   assert.match(await page.locator('#review-failed').innerText(),/Build tools stopped after an earlier failure/);
   assert(await page.locator('#move-confirm').isDisabled());
   await checkWidth();
   await page.screenshot({path:out+'/review-'+width+'.png'});
   await page.getByRole('checkbox',{name:/Stop these workloads/}).check();
   assert(await page.locator('#move-confirm').isEnabled());
   await page.locator('#move-destination').selectOption('a222-c333');
   await page.getByText('60 GiB',{exact:true}).waitFor();
   assert(!await page.locator('#move-restart').isChecked());
   assert(await page.locator('#move-confirm').isDisabled());
   assert.equal(await page.locator('#move-use').evaluate(el=>el.style.width),'53.125%');
   await page.keyboard.press('Escape');
   assert.equal(starts.length,0);
  }
  await select('Defaults');
  await page.locator('#storage-default').selectOption('a111-b222');
  await page.locator('form[data-group=default] button').click();
  assert.match(await page.locator('#review-items').innerText(),/Also changes Xur model library and Unsloth workspace/);
  assert.doesNotMatch(await page.locator('#review-items').innerText(),/Container storage/);
  await page.locator('#move-cancel').click();
  await page.locator('#storage-default').selectOption('system');
  assert(await page.locator('form[data-group=default] button').isDisabled());
  await page.locator('#storage-models').selectOption('a111-b222');
  await page.locator('form[data-group=models] button').click();
  await page.getByRole('dialog').getByText(/keeps the originals/).waitFor();
  assert.equal(await page.locator('#move-destination').inputValue(),'a111-b222');
  await page.locator('#move-cancel').click();
  await select('Move files');
  fail=true;
  await page.getByRole('button',{name:/Move Qwen/}).click();
  await page.getByText('Insufficient storage for this move.').waitFor();
  assert(await page.locator('#move-confirm').isDisabled());
  await page.locator('#move-cancel').click();
  fail=false;
  await page.locator('#move-open').click();
  await page.getByText('756 GiB',{exact:true}).waitFor();
  assert.equal(await page.locator('#move-destination').inputValue(),'a111-b222');
  await page.locator('#move-destination').selectOption('a222-c333');
  await page.getByText('60 GiB',{exact:true}).waitFor();
  await page.locator('#move-restart').check();
  const before=visits;
  await Promise.all([page.waitForNavigation(),page.locator('#move-confirm').click()]);
  assert.equal(visits,before+1);
  assert.deepEqual(starts,[{request:{group:'items',items:['1'.repeat(64),'4'.repeat(64)],destination:'a222-c333',removeSource:true},digest:'review',stopAndRestart:true}]);
  assert.equal(await tab('Move files').getAttribute('aria-current'),'page');
  assert.equal(await page.locator('.move-item input:checked').count(),0);
  await page.goto('https://storage.test/storage#persistent-volumes');
  await page.getByRole('link',{name:'Move container storage'}).click();
  await page.locator('#storage-containers').selectOption('a111-b222');
  await page.locator('form[data-group=containers] button').click();
  await page.getByRole('button',{name:'Move 93 GiB'}).waitFor();
  assert(await page.locator('#move-confirm').isDisabled());
  await page.locator('#move-restart').check();
  assert(await page.locator('#move-confirm').isDisabled());
  await page.locator('#move-protect').check();
  await Promise.all([page.waitForNavigation(),page.getByRole('button',{name:'Move 93 GiB'}).click()]);
  assert.deepEqual(starts.pop(),{request:{group:'containers',destination:'a111-b222',removeSource:true},digest:'review',stopAndRestart:true,protectDrive:true});
  for(const [suffix,heading] of [['#data-storage','move-heading'],['#storage-defaults','storage-defaults'],['#storage-devices','storage-devices'],['#persistent-volumes','persistent-volumes'],['?trimStarted=true','trim-heading'],['?trimError=true','trim-heading'],['?view=trim','trim-heading'],['?view=unknown','drive-heading']]){
   await page.goto('https://storage.test/storage'+suffix);
   await page.locator('#'+heading).waitFor();
  }
  for(const width of [1440,1024,820,768,390,320]){
   await page.setViewportSize({width,height:900});
   coldScan=width===320;
   await page.goto('https://storage.test/files?tab=storage&location=%2Fdata%2Ftraining');
   await page.locator('#usage-list').getByText('25 GiB',{exact:true}).waitFor();
   assert(await page.locator('#usage-list').getByText('Studio training set',{exact:true}).isVisible());
   const changeDrive=page.getByRole('link',{name:'Change drive for Studio training set'});
   if(width===320){
    await page.waitForFunction(()=>window.finishScan!==undefined);
    await page.evaluate(data=>window.finishScan(data),inventory());
   }
   await changeDrive.waitFor({timeout:10000});
   assert.equal(await page.locator('#usage-list .file-transfer').count(),1);
   assert(await changeDrive.evaluate(e=>e.getBoundingClientRect().right<=e.closest('.ag-cell').getBoundingClientRect().right),'Drive link fits at '+width);
   assert(await page.locator('#usage-path').evaluate(nav=>nav.clientHeight<=44&&nav.scrollWidth<=nav.clientWidth),'Folder navigation fits on one line at '+width);
   await page.screenshot({path:out+'/folder-'+width+'.png'});
   const menuFor=name=>page.getByRole('button',{name:'Actions for '+name,exact:true});
   await menuFor('Spring experiments.zip').click();
   await page.getByRole('menuitem',{name:'Rename / move…'}).click();
   const picker=page.getByRole('dialog',{name:'Move or rename'});
   const pickerPath=picker.getByLabel('Destination folder',{exact:true}),drives=picker.getByRole('combobox');
   const verify=picker.getByRole('checkbox',{name:'Verify file contents'});
   const moveHere=picker.getByRole('button',{name:'Move here'});
   await picker.getByRole('button',{name:'Validation images'}).waitFor();
   assert.equal(await pickerPath.inputValue(),'/data/training');
   assert(await verify.isHidden(),'A rename or same-drive move has no copy to verify');
   assert(await moveHere.isDisabled());
   assert(await drives.locator('[value="scratch"]').evaluate(option=>option.disabled),'Read-only drives remain visible but cannot be selected');
   assert.equal(await picker.getByRole('button',{name:'README.md'}).count(),0);
   await drives.selectOption('remote');
   await verify.waitFor();
   assert(!await verify.isChecked(),'Verification is opt-in for each move');
   await picker.getByRole('button',{name:'archive',exact:true}).click();
   await picker.getByRole('button',{name:'Experiments'}).waitFor();
   assert.equal(await pickerPath.inputValue(),sharePath+'/archive');
   assert.equal(await picker.getByLabel('Name',{exact:true}).inputValue(),'Spring experiments.zip');
   assert(await moveHere.isEnabled());
   assert(await picker.evaluate(d=>d.scrollWidth<=d.clientWidth+1&&d.getBoundingClientRect().right<=innerWidth),'Picker fits at '+width);
   await page.screenshot({path:out+'/file-picker-'+width+'.png'});
   if(width===1440){
    await verify.check();
    await picker.getByRole('navigation',{name:'Folder path'}).getByRole('button',{name:'models',exact:true}).click();
    await picker.getByRole('button',{name:'archive',exact:true}).waitFor();
    await picker.getByRole('button',{name:'snapshots',exact:true}).click();
    await picker.getByRole('searchbox',{name:'Find a folder'}).fill('recent');
    await picker.getByRole('button',{name:'Recent runs'}).waitFor();
    await picker.getByRole('button',{name:'Up one folder'}).click();
    await picker.getByRole('button',{name:'archive',exact:true}).waitFor();
    await picker.getByRole('button',{name:'Edit path'}).click();
    await pickerPath.fill('/var/mnt/xur-smb/absent/folder');await pickerPath.press('Enter');
    await picker.getByText(/not mounted/).waitFor();assert(await moveHere.isDisabled());
    await pickerPath.fill('/data/training');await pickerPath.press('Enter');
    await picker.getByRole('button',{name:'Validation images'}).waitFor();
    assert.equal(await drives.inputValue(),'data');
    assert(await verify.isHidden());
    await picker.getByRole('button',{name:'Edit path'}).click();
    await pickerPath.fill(sharePath+'/missing');await pickerPath.press('Enter');
    await picker.getByText('Folder unavailable.').waitFor();assert(await moveHere.isDisabled());
    await pickerPath.fill(sharePath+'/archive/');await pickerPath.press('Enter');
    const first=picker.getByRole('button',{name:'Experiments'});await first.waitFor();
    await first.press('ArrowDown');await page.keyboard.press('Enter');
    await picker.getByText('No subfolders here.').waitFor();
    assert(await verify.isChecked(),'Browsing preserves the choice within this move');
    await moveHere.click();
    await page.locator('#file-move-progress').getByText(/Checking Spring/).waitFor();
    await page.evaluate(job=>window.fileProgress(job),{...fileJob,stage:'Moving',busy:true,progress:0.42,total:1,completed:0});
    await page.locator('#file-move-progress').getByText('42%').waitFor();
    assert.equal(await page.getByRole('progressbar',{name:'Copy and verification progress'}).evaluate(p=>p.value),0.42);
    await page.evaluate(()=>window.fileProgress(null,true));
    await page.getByText(/Move status unavailable. Reconnecting/).waitFor();
    await page.evaluate(job=>window.fileProgress(job),fileJob);
    await page.locator('#file-move-progress').getByText(/Moved to/).waitFor();
    assert(await page.locator('#file-move-progress').getByRole('link',{name:'Open destination'}).isVisible());
    assert.deepEqual(fileMoves,[{source:'training/Spring experiments.zip',destinationId:'remote',destination:sharePath+'/archive/Fine-tunes/Spring experiments.zip',verify:true}]);
    await page.getByRole('button',{name:'Dismiss',exact:true}).click();
    await page.evaluate(job=>window.fileProgress(job),fileJob);
    assert(await page.locator('#file-move-progress').isHidden(),'Resubscribing does not reopen a dismissed result');
   }else await picker.getByRole('button',{name:'Cancel'}).click();
   assert(fileMoves.length<=1,'Cancelling a move sends no mutation');
   await menuFor('Validation images').click();
   assert.equal(await page.getByRole('menuitem',{name:'Show in Move files'}).count(),0);
   await page.getByRole('menuitem',{name:'Rename / move…'}).click();
   await drives.selectOption('remote');
   await picker.getByText(/outside this folder still need their original paths/).waitFor();
   await picker.getByRole('button',{name:'archive',exact:true}).waitFor();
   assert(await moveHere.isEnabled());
   assert(!await verify.isChecked(),'A new folder move starts with verification off');
   if(width===320){
    await moveHere.click();
    const progress=page.locator('#file-move-progress');
    await progress.getByText(/Checking Validation/).waitFor();
    assert.deepEqual(fileMoves.at(-1),{source:'training/Validation images',destinationId:'remote',destination:sharePath+'/Validation images',verify:false});
    await page.evaluate(job=>window.fileProgress(job),{...fileJob,stage:'Moving',busy:true,progress:0.6,total:5,completed:3});
    await progress.getByText('60% · 3 of 5 files copied').waitFor();
    assert.equal(await progress.getByRole('progressbar',{name:'Copy progress'}).evaluate(p=>p.value),0.6);
    await page.evaluate(job=>window.fileProgress(job),fileJob);
    await progress.getByText(/Moved to/).waitFor();
    await progress.getByRole('button',{name:'Dismiss',exact:true}).click();
   }else await picker.getByRole('button',{name:'Cancel'}).click();
   await menuFor('latest.pt').click();
   await page.getByRole('menuitem',{name:'Rename / move…'}).click();
   await drives.selectOption('remote');
   await picker.getByRole('button',{name:'archive',exact:true}).waitFor();
   await picker.getByText(/Only the link moves/).waitFor();
   assert(await verify.isHidden(),'A standalone link has no file contents to verify');
   assert(await moveHere.isEnabled());
   await picker.getByRole('button',{name:'Cancel'}).click();
   assert.equal(fileMoves.length,width===320?2:1,'Reviewing links does not submit another transfer');
   await menuFor('Studio training set').click();
   await page.getByRole('menuitem',{name:'Rename / move…'}).click();
   await page.getByText(/Changing this path can break saved profiles/).waitFor();
   assert(await picker.getByRole('button',{name:'Studio training set',exact:true}).isDisabled());
   await page.keyboard.press('Escape');
   if(width===1440){
    await menuFor('Studio training set').click();
    await page.getByRole('menuitem',{name:'Show in Move files'}).click();
   }else await changeDrive.click();
   await page.locator('.move-item:target').waitFor();
   assert.equal(await page.locator('.move-item:target').getAttribute('data-name'),'Studio training set');
   assert.equal(await page.locator('.move-item input:checked').count(),0);
   assert.equal(starts.length,1,'Following a file link does not submit a move');
  }
  fileJob={id:'link-transfer',name:'Training runs',destination:sharePath+'/Training runs',stage:'Checking',busy:true};
  await page.goto('https://storage.test/files?tab=storage&location=%2Fdata%2Ftraining');
  const progress=page.locator('#file-move-progress');
  await page.evaluate(job=>window.fileProgress(job),fileJob);
  await progress.getByText(/Checking Training runs/).waitFor();
  assert.equal(await progress.getByRole('link').count(),0);
  await page.evaluate(job=>window.fileProgress(job),{...fileJob,stage:'Moving',progress:0.63,total:12,completed:5});
  await progress.getByText('63% · 5 of 12 files verified').waitFor();
  assert(await progress.evaluate(el=>el.scrollWidth<=el.clientWidth+1),'Move progress fits on a phone');
  fileJob={...fileJob,busy:false,stage:'Failed',error:'Reconnect to preserve symbolic links.',reconnectId:sharePath.split('/').at(-1)};
  await page.evaluate(job=>window.fileProgress(job),fileJob);
  const recovery=progress.getByRole('link',{name:'Open network shares'});
  await recovery.waitFor();
  assert.equal(await recovery.getAttribute('href'),'/storage/network#'+fileJob.reconnectId);
  assert.equal(fileMoves.length,2,'The reconnect instructions do not retry the move');
  assert.deepEqual(jobRequests,[],'Files receives progress over the Blazor circuit without a jobs or transfer fetch');
  fileJob=null;
  canMove=false;
  await page.goto('https://storage.test/models');
  await page.waitForFunction(()=>document.querySelector('#model-movable span')?.textContent==='3');
  assert.equal(await page.locator('.model-change:visible').count(),0);
  assert.equal(await page.locator('.model-import:visible').count(),3);
  await page.goto('https://storage.test/files?tab=storage&location=%2Fdata%2Ftraining');
  await page.getByRole('button',{name:'Actions for Studio training set',exact:true}).click();
  assert.equal(await page.getByRole('menuitem',{name:'Show in Move files'}).count(),0);
  await page.getByRole('menuitem',{name:'Rename / move…'}).click();
  await page.getByText(/Changing this path can break saved profiles/).waitFor();
  assert.equal(await page.getByRole('dialog').getByRole('link',{name:'Move files'}).count(),0);
  await page.setViewportSize({width:1440,height:900});
  storageFixture='storage-remote';
  await page.goto('https://storage.test/storage');
  const shares=page.locator('.overview-shares');
  const remote=shares.locator('.overview-share').filter({hasText:'NAS models'});
  const color=await remote.locator('svg').evaluate(icon=>getComputedStyle(icon).color);
  await page.getByRole('button',{name:/Low space/}).click();
  assert.equal(await page.locator('.drive-rail:visible,.drive-scale:visible').count(),0,'No local scale when only a share is low');
  assert.equal(await shares.evaluate(el=>getComputedStyle(el).borderTopWidth),'0px');
  assert.deepEqual(await shares.locator('.overview-share:visible a').allTextContents(),['datasets']);
  await page.getByRole('button',{name:/All storage/}).click();
  assert(await page.locator('.drive-scale').isVisible());
  await select('Defaults');
  const current=page.locator('form[data-group=models] .item-source');
  assert.equal(await current.innerText(),'NAS models');
  assert.equal(await current.evaluate(el=>getComputedStyle(el,'::before').backgroundColor),color,'Defaults matches the Overview share icon');
  storageFixture='storage-unavailable';
  await page.goto('https://storage.test/storage');
  assert.equal(await shares.locator('.overview-share').count(),3,'Saved shares remain listed after a mount probe fails');
  assert.equal(await remote.locator('.share-space').innerText(),'Usage unavailable');
  assert.equal(await shares.locator('meter').count(),0);
  assert.equal(await shares.locator('.overview-share.drive-low').count(),0);
  assert.equal(await shares.getByText('Connect to see usage').count(),1);
  assert.equal(await page.locator('#move-destination').count(),0);
  assert.deepEqual(errors,[]);
  console.log('Storage manager passed at five widths, including tabs, deep links, preserved selections, batch review and confirmation.');
 }finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
