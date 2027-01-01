const {chromium}=require('../../.build/browser/node_modules/playwright');
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const fixtures=process.env.XUR_RENDER_OUTPUT||'.build/fast/control-panel';
(async()=>{
 const browser=await chromium.launch({headless:true});
 try{
  const page=await browser.newPage(),errors=[];page.on('pageerror',e=>errors.push(e.message));
  const share='smb-'+'b'.repeat(32),revision='c'.repeat(40),resolutions=[],queries=[];
  const qengine='bpx03/Qwen4-35B-A3B-KF4-DenseINT8-QEngine',future='new-publisher/next-checkpoint';
  const h3='MiniMaxAI/MiniMax-H3';
  const speech='CohereLabs/cohere-transcribe-2.0-nano-vllm';
  let destination='system',job=null,failCopy=false;
  await page.route('https://models.test/**',route=>{
   const url=new URL(route.request().url());
   if(url.pathname==='/api/catalog/search'){
    if(url.searchParams.get('engine')==='vLLM-Omni')return route.fulfill({json:[{id:h3,name:h3}]});
    if(url.searchParams.get('q')===speech)return route.fulfill({json:[{id:speech,name:speech}]});
    if(url.searchParams.get('engine')==='QEngine')return route.fulfill({json:[{id:qengine,name:qengine},{id:future,name:'Future Family · '+future}]});
    return route.fulfill({json:[{id:'example/ngram',name:'example/ngram'}]});
   }
   if(url.pathname==='/api/catalog/options'){
    if(url.searchParams.get('model')===h3){
     queries.push(url.searchParams.get('revision'));
     return route.fulfill({json:{revision,h3GpuCounts:[1,2,4],variants:['fl2va','fl2va-disk','ref2va'].map(id=>({id,name:id,bytes:134*1024**3}))}});
    }
    if(url.searchParams.get('model').startsWith('CohereLabs/'))return route.fulfill({json:{revision,variants:[{id:'upstream',name:'Transcription checkpoint',bytes:1024**3}]}});
    if(url.searchParams.get('model')===future)return route.fulfill({json:{revision,variants:[{id:'upstream',name:'QEngine checkpoint',bytes:24*1024**3}],qEngine:{minGpus:1,maxGpus:3,memoryByCount:[15360,0,7680]}}});
    if(url.searchParams.get('model')===qengine)return route.fulfill({json:{revision,variants:[{id:'upstream',name:'QEngine checkpoint',bytes:43*1024**3}],qEngine:{minGpus:1,maxGpus:3,memoryByCount:[7629,7629,7629]}}});
    queries.push(url.searchParams.get('revision'));
    return route.fulfill({json:{revision,variants:[{id:'upstream',name:'Upstream checkpoint',bytes:56*1024**3}],ngram:{bytes:19*1024**3,diskDevices:['Auto','NVIDIA']}}});
   }
   if(url.pathname==='/api/catalog/resolve'){
    const selection=route.request().postDataJSON();resolutions.push(selection);
    if(selection.model===h3){
     const disk=selection.variant==='fl2va-disk',gpuCount=selection.gpuCount??(disk?1:4);
     return route.fulfill({json:{id:'model-'+selection.variant+'-'+gpuCount,name:'H3 '+selection.variant,kind:'Model',gpuCount,vendor:'NVIDIA',memoryMiB:disk?16128:24320}});
    }
    if(selection.model===speech)return route.fulfill({json:{id:'transcribe',name:'Transcribe Nano',kind:'Model',isTranscription:true,gpuCount:1,vendor:'NVIDIA',memoryMiB:1024}});
    if(selection.model===future)return route.fulfill({json:{id:'new-family',name:'Future fixture',kind:'Model',gpuCount:1,vendor:'NVIDIA',memoryMiB:15360}});
    if(selection.engine==='QEngine')return route.fulfill({json:{id:'model-qengine',name:'Qwen4 fixture',kind:'Model',gpuCount:1,vendor:'NVIDIA',memoryMiB:7629}});
    return route.fulfill({json:{id:'model-'+selection.ngramPlacement,name:'N-gram fixture',kind:'Model',gpuCount:1,vendor:'NVIDIA',memoryMiB:1024}});
   }
   if(url.pathname==='/api/storage/moves/preview')return route.fulfill({json:{request:route.request().postDataJSON(),digest:'review',services:[{name:'T3 Code'}]}});
   if(url.pathname==='/api/storage/moves'){
    if(route.request().method()==='POST'){
     const {request,digest,stopAndRestart}=route.request().postDataJSON();
     assert.equal(stopAndRestart,true);
     assert.equal(request.group,'models');assert.equal(digest,'review');
     if(failCopy)job={id:'failed-move',stage:'Failed',message:'The destination is full.'};
     else{destination=request.destination;job={id:'move',stage:'Complete',message:'Storage verified.'};}
    }
    return route.fulfill({json:{...job,busy:false}});
   }
   if(url.pathname==='/api/storage/locations'){
    return route.fulfill({json:{busy:false,job,groups:[{id:'models',selection:destination,paths:['/mnt/library/models','/mnt/library/model-sets']}]}});
   }
   if(url.pathname.startsWith('/api/'))return route.fulfill({json:{topology:{links:[]}}});
   const asset=/\.(js|css|ttf|svg)$/.test(url.pathname);
   return route.fulfill({body:fs.readFileSync(asset?'src/Xur.Control/wwwroot'+url.pathname:path.join(fixtures,url.pathname+'.html')),contentType:url.pathname.endsWith('.js')?'application/javascript':url.pathname.endsWith('.css')?'text/css':url.pathname.endsWith('.ttf')?'font/ttf':url.pathname.endsWith('.svg')?'image/svg+xml':'text/html'});
  });
  for(const name of ['models','profile-edit']){
   await page.goto('https://models.test/'+name);
   if(name==='models')await page.getByText('Model download storage',{exact:true}).click();
   const picker=page.getByLabel('Download location',{exact:true});
   assert(await picker.isVisible());
   await picker.selectOption(share);
   assert.equal(await picker.inputValue(),share);
   assert(await picker.locator('option[value="smb-'+'a'.repeat(32)+'"]').isDisabled());
   const link=page.locator('#data-storage a').filter({hasText:'/var/lib/xur/models'});
   assert.equal(new URL(await link.getAttribute('href'),'https://models.test').searchParams.get('location'),'/var/lib/xur/models');
   if(name==='profile-edit'){
    const row=page.locator('.workload-editor').first();
    await row.locator('.catalog-engine').selectOption('llama.cpp',{force:true});
    assert.equal(await row.locator('[name=contextTokens]').getAttribute('placeholder'),'Automatic');
    await row.locator('[name=contextTokens]').fill('32768');
    const review=page.locator('#data-storage').getByRole('button',{name:'Review change'});
    const confirm=page.getByRole('button',{name:'Change location'});
    await review.click();
    await page.locator('#review-services').getByText(/T3 Code/).waitFor();
    assert(await confirm.isDisabled());
    await page.locator('#move-restart').check();
    await page.keyboard.press('Escape');
    assert.equal(job,null);
    await review.click();
    await confirm.waitFor();
    assert(await confirm.isDisabled());
    await page.locator('#move-restart').check();
    await confirm.click();
    await page.getByText('Storage verified.',{exact:true}).waitFor();
    assert.equal(destination,share);
    assert.equal(await picker.inputValue(),share);
    assert(await page.getByRole('link',{name:'/mnt/library/models',exact:true}).isVisible());
    assert.equal(await page.locator('#profile-form').evaluate(f=>new FormData(f).get('contextTokens')),'32768');

    failCopy=true;await picker.selectOption('system');
    assert(!await page.locator('#move-restart').isChecked());
    await review.click();
    await confirm.waitFor();
    assert(await confirm.isDisabled());
    await page.locator('#move-restart').check();
    await confirm.click();
    await page.getByText(/The destination is full\. Original files/).waitFor();
    assert.equal(await picker.inputValue(),share,'A failed move restores the appliance’s current location');
    assert(await page.getByRole('link',{name:'/mnt/library/models',exact:true}).isVisible());
    assert.equal(await row.locator('[name=contextTokens]').inputValue(),'32768');
    assert(await page.getByRole('button',{name:'Save profile'}).isEnabled());

    await row.locator('.catalog-engine').selectOption('vLLM',{force:true});
    await row.getByRole('combobox',{name:'Model',exact:true}).fill('example/ngram');
    await row.getByRole('option',{name:'example/ngram',exact:true}).click();
    await page.waitForFunction(()=>document.querySelector('[name=recipe]').value==='model-ram');
    assert.equal(await row.getByLabel('N-gram table',{exact:true}).inputValue(),'ram');
    assert.equal(resolutions[0].ngramPlacement,'ram');
    assert(await row.getByText(/37.0 GiB of other model weights/).isVisible());
   }
  }
  await page.goto('https://models.test/profile-edit-ngram');
  const table=page.getByLabel('N-gram table',{exact:true});
  await table.waitFor();assert.equal(await table.inputValue(),'disk');
  assert.equal(queries.at(-1),revision);assert.equal(resolutions.length,1,'Opening a saved recipe preserves its selection');
  await table.selectOption('ram');
  await page.waitForFunction(()=>document.querySelector('[name=recipe]').value==='model-ram');
  await table.selectOption('disk');
  await page.waitForFunction(()=>document.querySelector('[name=recipe]').value==='model-disk');
  assert.equal(resolutions.at(-1).ngramPlacement,'disk');assert.equal(resolutions.at(-1).revision,revision);
  await page.getByRole('combobox',{name:'Run on',exact:true}).click();await page.getByRole('option',{name:'AMD GPUs',exact:true}).click();
  await page.waitForFunction(()=>document.querySelector('[name=recipe]').value==='model-ram');
  assert.equal(await table.inputValue(),'ram');assert(await table.evaluate(select=>select.querySelector('option[value=disk]').disabled));
  await page.setViewportSize({width:390,height:844});
  await page.locator('[name=recipe]').selectOption('legacy-ngram',{force:true});
  const apply=page.getByRole('button',{name:'Apply n-gram placement'});
  await apply.waitFor();
  assert.equal(await table.inputValue(),'ram');assert.equal(await page.locator('[name=recipe]').inputValue(),'legacy-ngram');
  await apply.click();
  await page.waitForFunction(()=>document.querySelector('[name=recipe]').value==='model-ram');
  assert.equal(await apply.count(),0);assert.equal(resolutions.at(-1).revision,revision);
  const context=page.locator('[name=contextTokens]'),automatic=page.locator('.transcription-context');
  await context.fill('32768');
  await page.getByRole('combobox',{name:'Model',exact:true}).fill(speech);
  await page.getByRole('option',{name:speech,exact:true}).click();
  await automatic.waitFor();
  assert.equal(await page.locator('[name=recipe]').inputValue(),'transcribe');
  assert(await context.isHidden());
  assert.deepEqual(await page.locator('#profile-form').evaluate(f=>new FormData(f).getAll('contextTokens')),['']);
  await page.locator('[name=recipe]').selectOption('ngram-fixture',{force:true});
  assert(await context.isVisible()&&await automatic.isHidden());
  assert.equal(await context.getAttribute('placeholder'),'Automatic');
  assert.equal(await context.inputValue(),'');
  await context.fill('8192');
  await page.locator('[name=recipe]').selectOption('legacy-transcribe',{force:true});
  assert(await context.isHidden()&&await automatic.isVisible());
  assert.equal(await context.inputValue(),'');
  const previous=resolutions.length;
  await page.goto('https://models.test/profile-edit-qengine');
  assert.equal(await page.locator('.catalog-engine').inputValue(),'QEngine');
  assert.equal(await page.locator('[name=contextTokens]').inputValue(),'32768');
  assert.deepEqual(await page.locator('.gpu-choices select').evaluateAll(rows=>rows.map(s=>s.value)),['0000:02:00.0','0000:01:00.0']);
  assert.equal(resolutions.length,previous,'Reopening QEngine uses the saved recipe without resolving it again');
  await page.getByRole('button',{name:'Remove GPU 1',exact:true}).click();
  assert.equal(await page.locator('.gpu-choices select').inputValue(),'','A single 16 GB card cannot load this checkpoint alone');
  assert(await page.getByRole('button',{name:'Add GPU',exact:true}).isEnabled());
  await page.goto('https://models.test/profile-edit-gpus');
  await page.locator('.remove-workload').last().click();
  const inference=page.locator('.workload-editor');
  await inference.locator('.catalog-engine').selectOption('QEngine',{force:true});
  await inference.getByRole('combobox',{name:'Model',exact:true}).fill('Qwen4');
  await inference.getByRole('option',{name:qengine,exact:true}).click();
  await page.waitForFunction(()=>document.querySelector('[name=recipe]').value==='model-qengine');
  assert.deepEqual(resolutions.at(-1),{model:qengine,revision,variant:'upstream',engine:'QEngine',device:'NVIDIA'});
  assert.equal(await inference.getByRole('combobox',{name:'Run on',exact:true}).count(),0);
  assert(await inference.locator('.qengine-help').isVisible());
  await inference.locator('[name=contextTokens]').fill('65536');
  const add=inference.getByRole('button',{name:'Add GPU',exact:true});
  const remove=inference.getByRole('button',{name:'Remove GPU 1',exact:true});
  assert(await remove.isDisabled());
  for(let slot=2;slot<=3;slot++){
   await add.click();
   await inference.getByRole('combobox',{name:'GPU '+slot,exact:true}).press('Escape');
  }
  assert(await add.isDisabled());
  const cards=await inference.locator('.gpu-choices select').evaluateAll(rows=>rows.map(s=>s.value));
  assert.equal(new Set(cards).size,3);
  assert(cards.every(Boolean));
  assert(await inference.locator('.gpu-choices option[data-vendor="AMD"]').evaluateAll(options=>options.length===3&&options.every(o=>o.hidden)));
  await remove.click();
  assert.equal(await inference.locator('.gpu-choices select').count(),2);
  assert.equal(await inference.locator('[name=contextTokens]').inputValue(),'65536');
  await inference.getByRole('combobox',{name:'Model',exact:true}).fill('Future Family');
  await inference.getByRole('option',{name:'Future Family · '+future,exact:true}).click();
  await page.waitForFunction(()=>document.querySelector('[name=recipe]').value==='new-family');
  assert.equal(resolutions.at(-1).model,future);
  assert.equal(await inference.locator('.gpu-mode').textContent(),'1 or 3 NVIDIA GPUs');
  await add.click();
  await inference.getByRole('combobox',{name:'GPU 3',exact:true}).press('Escape');
  assert.equal(await inference.locator('.gpu-choices select').count(),3);
  assert(await add.isDisabled());
  await remove.click();
  assert.equal(await inference.locator('.gpu-choices select').count(),1);
  assert(await remove.isDisabled());
  const beforeVideo=resolutions.length;
  await page.goto('https://models.test/profile-edit-h3');
  const task=page.getByRole('combobox',{name:'Video task',exact:true});
  const runOn=page.getByRole('combobox',{name:'Run on',exact:true});
  const assigned=()=>page.locator('#profile-form').evaluate(form=>new FormData(form).getAll('gpus-0'));
  await task.waitFor();
  assert.equal(await task.inputValue(),'fl2va · 134.0 GiB download');
  assert.equal(await runOn.inputValue(),'4 NVIDIA GPUs');
  assert.deepEqual(await assigned(),['0000:03:00.0','0000:01:00.0','0000:04:00.0','0000:02:00.0']);
  assert.equal(queries.at(-1),revision);
  assert.equal(resolutions.length,beforeVideo,'Opening a saved video task does not replace its recipe');
  await task.click();
  await page.getByRole('option',{name:/ref2va/}).click();
  await page.waitForFunction(()=>document.querySelector('[name=recipe]').value==='model-ref2va-4');
  assert.deepEqual(resolutions.at(-1),{model:h3,revision,variant:'ref2va',engine:'vLLM-Omni',device:'NVIDIA',gpuCount:4});
  assert(await page.getByText(/200 GiB free/).isVisible());
  assert(await page.locator('[name=contextTokens]').isHidden());
  await runOn.click();
  assert.deepEqual(await page.locator('.model-options').getByRole('option').allTextContents(),['Automatic','1 NVIDIA GPU','2 NVIDIA GPUs','4 NVIDIA GPUs','AMD GPUs']);
  await page.getByRole('option',{name:'2 NVIDIA GPUs',exact:true}).click();
  await page.waitForFunction(()=>document.querySelector('[name=recipe]').value==='model-ref2va-2');
  assert.equal(resolutions.at(-1).gpuCount,2);
  assert.deepEqual(await assigned(),['0000:03:00.0','0000:01:00.0']);
  await runOn.click();
  await page.getByRole('option',{name:'4 NVIDIA GPUs',exact:true}).click();
  await page.waitForFunction(()=>document.querySelector('[name=recipe]').value==='model-ref2va-4');
  assert.equal(new Set(await assigned()).size,4);
  assert((await assigned()).every(Boolean));
  await task.click();
  await page.getByRole('option',{name:/fl2va-disk/}).click();
  await page.waitForFunction(()=>document.querySelector('[name=recipe]').value==='model-fl2va-disk-1');
  assert.equal(resolutions.at(-1).device,'Auto');
  assert.equal(resolutions.at(-1).gpuCount,undefined);
  assert.equal((await assigned()).length,1);
  assert(await page.getByText(/H3 runs code.*local SSD/).isVisible());
  await runOn.click();
  assert.deepEqual(await page.locator('.model-options').getByRole('option').allTextContents(),['Automatic','1 NVIDIA GPU']);
  await page.keyboard.press('Escape');
  await page.getByRole('combobox',{name:'Model',exact:true}).fill('Minmax h3');
  await page.getByRole('option',{name:h3,exact:true}).click();
  await page.waitForFunction(()=>document.querySelector('[name=recipe]').value==='model-fl2va-4');
  assert.equal(resolutions.at(-1).variant,'fl2va');
  assert.equal(new Set(await assigned()).size,4);
  assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1));
  await page.goto('https://models.test/storage');
  assert.equal(await page.locator('#storage-default option[value^="smb-"]').count(),0);
  assert.equal(await page.locator('#storage-unsloth option[value^="smb-"]').count(),0);
  assert.equal(await page.locator('#storage-models option[value^="smb-"]').count(),2);
  assert.deepEqual(errors,[]);
  console.log('Model placement, pinned saved recipes, QEngine GPUs, H3 video tasks and download location changes passed.');
 }finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
