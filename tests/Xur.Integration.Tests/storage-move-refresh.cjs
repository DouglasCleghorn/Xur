const {chromium}=require('../../.build/browser/node_modules/playwright');
const fs=require('fs'),assert=require('assert/strict');
(async()=>{
 const browser=await chromium.launch({headless:true});
 try{
  for(const scenario of ['success','copy-failure','t3-enabled']){
   const page=await browser.newPage();let visits=0,job=null,finishUsage,finishUnload;
   const events=[],usage=new Promise(resolve=>finishUsage=resolve),unload=new Promise(resolve=>finishUnload=resolve);
   await page.route('https://storage.test/**',async route=>{
    const path=new URL(route.request().url()).pathname;
    const json=value=>route.fulfill({json:value});
    if(path.endsWith('.js'))return route.fulfill({body:fs.readFileSync('src/Xur.Control/wwwroot'+path),contentType:'application/javascript'});
    if(path==='/storage'){
     visits++;return route.fulfill({contentType:'text/html',body:`<section id="data-storage"><form data-group="default"><input name="__RequestVerificationToken" value="fixture"><select name="destination"><option value="a111-b222">Data drive</option></select><button>Move</button></form><p id="storage-move-status"></p></section><script src="/storage-locations.js"></script><script src="/storage-usage.js" data-scanning="true"></script>`});
    }
    if(path==='/api/storage/usage'){await usage;return json({scanning:false});}
    if(route.request().method()==='POST'){
     events.push(path);
     assert.equal(route.request().headers().requestverificationtoken,'fixture');
     const request={group:'default',destination:'a111-b222'};
     if(path==='/api/storage/moves/preview'){
      assert.deepEqual(route.request().postDataJSON(),request);
      if(scenario==='t3-enabled')return route.fulfill({status:409,json:{error:'Disable T3 Code before moving storage.'}});
      return json({request,digest:'review'});
     }
     if(path==='/api/storage/moves'){
      assert.deepEqual(route.request().postDataJSON(),{request,digest:'review'});
      return json({id:'move',busy:true,stage:'Unloading'});
     }
    }
    if(path==='/api/storage/moves'){
     await unload;
     job={id:'move',busy:false,stage:scenario==='copy-failure'?'Failed':'Complete',
          message:scenario==='copy-failure'?'Fixture copy failure. Reloaded Research.':'Storage verified. Reloaded Research.'};
     return json(job);
    }
    if(path==='/api/storage/locations')return json({busy:false,job});
    throw Error('Unexpected request: '+path);
   });
   await page.goto('https://storage.test/storage');
   await page.getByRole('button',{name:'Move',exact:true}).click();
   if(scenario==='t3-enabled'){
    await page.getByText(/Disable T3 Code before moving storage/).waitFor();
    assert.deepEqual(events,['/api/storage/moves/preview'],'A persisted T3 service must block the move before unloading any profile');
    finishUsage();finishUnload();await page.close();continue;
   }
   await page.waitForFunction(()=>document.querySelector('#data-storage').dataset.moving==='true');
   const completed=page.waitForResponse('https://storage.test/api/storage/usage');finishUsage();await completed;
   await page.waitForTimeout(100);assert.equal(visits,1,'An in-flight usage response must not reload during unload');
   finishUnload();
   if(scenario==='copy-failure'){
    await page.getByText(/Fixture copy failure/).waitFor();
    assert.equal(await page.locator('#data-storage').getAttribute('data-moving'),'false');
    assert(await page.getByRole('button',{name:'Move',exact:true}).isEnabled());
    assert.match(await page.locator('#storage-move-status').innerText(),/Reloaded Research/);
   }else{
    await page.waitForEvent('request',{predicate:r=>r.url()==='https://storage.test/storage'&&r.isNavigationRequest()});
    assert.deepEqual(events,['/api/storage/moves/preview','/api/storage/moves']);
   }
   await page.close();
  }
  // No second identical snapshot will arrive after the disclosure closes.
  for(const topic of ['storage','trim']){
   const page=await browser.newPage();
   await page.route('https://storage.test/**',route=>{
    const path=new URL(route.request().url()).pathname;
    if(path.endsWith('.js'))return route.fulfill({body:fs.readFileSync('src/Xur.Control/wwwroot'+path),contentType:'application/javascript'});
    return route.fulfill({contentType:'text/html',body:`<section id="data-storage" data-editing="true"><details open><summary>Review</summary></details></section>
     <script src="/live.js"></script><script src="/${topic==='storage'?'storage-usage':'trim-status'}.js" data-scanning="true"></script>`});
   });
   await page.goto('https://storage.test/storage');
   await page.evaluate(topic=>window.xurLive.push(topic,{scanning:false,busy:false}),topic);
   await page.evaluate(()=>{document.querySelector('details').open=false;});
   await page.waitForTimeout(100);
   assert.equal(await page.locator('#data-storage').getAttribute('data-editing'),'true');
   const navigation=page.waitForEvent('framenavigated',{timeout:3000});
   await page.evaluate(()=>{document.getElementById('data-storage').dataset.editing='false';});
   await navigation;
   await page.close();
  }
  console.log(JSON.stringify({suite:'StorageMoveRefresh',result:'Passed',inFlightUsage:true,profileReload:true,failureRecovery:true,deferredRefresh:true}));
 }finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
