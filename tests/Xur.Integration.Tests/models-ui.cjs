const {chromium}=require('../../.build/browser/node_modules/playwright');
const fs=require('fs'),path=require('path'),assert=require('assert/strict');
(async()=>{
 const output=path.resolve(process.env.XUR_RENDER_OUTPUT||'.build/evidence/model-ui');
 const html=fs.readFileSync(path.join(output,'models.html'),'utf8');
 const browser=await chromium.launch({headless:true});
 try{
  const page=await browser.newPage(),errors=[],requests=[];
  page.setDefaultTimeout(5000);
  const weights=['/mnt/archive/weights/part <one>.safetensors','/mnt/archive/weights/'+('long-name-'.repeat(12))+'two.safetensors'];
  let fail=false,pause;
  page.on('pageerror',e=>errors.push(e.message));
  await page.route('http://models.test/**',async route=>{
   const url=new URL(route.request().url());
   if(url.pathname==='/models/delete/preview'||url.pathname==='/models/import/preview'){
    assert.equal(route.request().method(),'POST');
    assert.equal(route.request().headers().requestverificationtoken,'fixture-only');
    const {path,deletePath}=Object.fromEntries(new URLSearchParams(route.request().postData()));
    if(fail)return route.fulfill({status:409,json:{error:'The model files changed.'}});
    if(pause)await pause;
    if(url.pathname==='/models/import/preview'){
     const source=path.split('/snapshots/')[0],destination='/var/lib/xur/models/imported-weights';
     return route.fulfill({json:{path,source,destination,digest:'move-'+path,entries:weights.map(path=>({
      path,kind:'file',bytes:123,destination:destination+'/'+path.split('/').pop()
     }))}});
    }
    const entries=path!==deletePath?[{path:deletePath,kind:'folder'},{path:path+'/model.safetensors',kind:'link'},
     {path:deletePath+'/blobs/weights',kind:'file',bytes:999}]:
     (path.endsWith('gguf')?[path]:weights).map(path=>({path,kind:'file',bytes:123}));
    return route.fulfill({json:{path,deletePath,entries,digest:'review-'+path}});
   }
   if(route.request().method()==='POST'){
    requests.push({path:url.pathname,form:new URLSearchParams(route.request().postData())});
    return route.fulfill({body:'<!doctype html><p>Fixture deletion received.</p>',contentType:'text/html'});
   }
   if(url.pathname==='/models')return route.fulfill({body:html,contentType:'text/html'});
   const file=path.resolve('src/Xur.Control/wwwroot'+url.pathname);
   if(!fs.existsSync(file))return route.fulfill({status:404});
   return route.fulfill({path:file,contentType:url.pathname.endsWith('.js')?'application/javascript':url.pathname.endsWith('.css')?'text/css':undefined});
  });
  for(const [width,height] of [[1440,1000],[390,844]]){
   await page.setViewportSize({width,height});await page.goto('http://models.test/models');
   const gguf=page.getByRole('button',{name:'Delete model GGUF fixture <safe>',exact:true});
   const hf=page.getByRole('button',{name:'Delete model owner/fixture',exact:true});
   const external=page.getByRole('button',{name:'Delete model External fixture',exact:true});
   assert(await external.isEnabled());
   assert(await page.getByRole('button',{name:'Delete model Unmounted fixture'}).isDisabled());
   await page.locator('#model-filter').fill('owner/fixture');
   assert(!(await gguf.isVisible())&&await hf.isVisible());
   await page.locator('#model-filter').fill('');await gguf.click();
   const dialog=page.getByRole('dialog');assert(await dialog.isVisible());
   assert.equal(await dialog.locator('h2').textContent(),'Delete GGUF fixture <safe>?');
   assert.equal(await dialog.locator('h2 safe').count(),0);
   assert(!(await page.locator('#delete-model-repository').isVisible()));
   assert.equal(await dialog.locator('[name=path]').inputValue(),'/var/lib/xur/models/fixture.gguf');
   await dialog.getByRole('button',{name:'Cancel',exact:true}).click();assert(!(await dialog.isVisible()));assert.equal(requests.length,0);
   await hf.click();assert(await page.locator('#delete-model-repository').isVisible());
   const target=await dialog.locator('[name=deletePath]').inputValue();assert(target.endsWith('/models--owner--fixture'));
   assert.equal(await dialog.locator('[name=confirm]').inputValue(),'true');
   assert(!(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth+1)),'Models page fits viewport: '+JSON.stringify(await page.evaluate(()=>[...document.querySelectorAll('main *')].filter(el=>el.getBoundingClientRect().right>innerWidth+1).map(el=>({tag:el.tagName,class:el.className,width:el.getBoundingClientRect().width})))));
   assert(await dialog.evaluate(el=>el.getBoundingClientRect().right<=innerWidth),'Confirmation fits viewport');
   await page.keyboard.press('Escape');assert(!(await dialog.isVisible()));
   const confirm=dialog.getByRole('button',{name:'Delete model',exact:true}),entries=dialog.locator('#delete-model-entries');
   fail=true;await external.click();
   await dialog.getByText('The model files changed.').waitFor();
   assert(await confirm.isDisabled());
   await page.keyboard.press('Escape');fail=false;
   let release;
   pause=new Promise(resolve=>release=resolve);
   const pending=page.waitForRequest('**/models/delete/preview');
   await external.click();await pending;assert(await confirm.isDisabled());
   await dialog.getByRole('button',{name:'Cancel'}).click();
   pause=null;
   await page.getByRole('button',{name:'Delete model External weights'}).click();
   await entries.waitFor();
   release();
   assert.deepEqual(await entries.locator('code').allTextContents(),weights);
   assert.equal(await entries.locator('one').count(),0);
   assert.equal(await dialog.locator('[name=reviewDigest]').inputValue(),'review-/mnt/archive/weights');
   assert(await confirm.isEnabled()&&!(await dialog.locator('#delete-model-managed').isVisible()));
   assert(await dialog.evaluate(el=>el.scrollWidth<=el.clientWidth+1)&&await entries.evaluate(el=>el.scrollWidth<=el.clientWidth+1),'Every path wraps inside the dialog');
   await page.keyboard.press('Escape');
   await page.getByRole('button',{name:'Delete model External repository'}).click();
   await entries.waitFor();
   assert(await dialog.locator('#delete-model-repository').isVisible());
   assert.deepEqual(await entries.locator('small').allTextContents(),['Folder','Symbolic link','999 bytes']);
   await page.keyboard.press('Escape');
   await external.click();await entries.waitFor();
   assert.deepEqual(await entries.locator('code').allTextContents(),['/mnt/archive/external.gguf']);
   await page.keyboard.press('Escape');
   const move=page.getByRole('button',{name:'Move External weights to Xur',exact:true});
   const approve=dialog.getByRole('button',{name:'Move to Xur',exact:true});
   assert.equal(await page.getByRole('button',{name:'Move Unmounted fixture to Xur'}).count(),0);
   fail=true;await move.click();
   await dialog.getByText('The model files changed.').waitFor();
   assert(await approve.isDisabled());
   await page.keyboard.press('Escape');fail=false;
   await move.click();await entries.waitFor();
   assert(await approve.isEnabled()&&await dialog.getByText(/remove the originals/).isVisible());
   assert.equal(await dialog.locator('form').getAttribute('action'),'/models/import');
   assert.deepEqual(await entries.locator('code:not(.model-destination)').allTextContents(),weights);
   assert.deepEqual(await entries.locator('.model-destination').allTextContents(),weights.map(p=>'To /var/lib/xur/models/imported-weights/'+p.split('/').pop()));
   assert(await dialog.evaluate(el=>el.scrollWidth<=el.clientWidth+1)&&await entries.evaluate(el=>el.scrollWidth<=el.clientWidth+1),'Both paths wrap on narrow screens');
   await dialog.getByRole('button',{name:'Cancel'}).click();
   await page.getByRole('button',{name:'Move External repository to Xur'}).click();
   await entries.waitFor();
   assert(await dialog.getByText(/moves the entire cached Hugging Face repository/).isVisible());
   await page.keyboard.press('Escape');
   assert.equal(requests.length,0);
  }
  await page.getByRole('button',{name:'Delete model owner/fixture',exact:true}).click();
  await Promise.all([page.waitForURL('**/models/delete'),page.getByRole('dialog').getByRole('button',{name:'Delete model',exact:true}).click()]);
  assert.equal(requests.length,1);assert.equal(requests[0].path,'/models/delete');
  assert.equal(requests[0].form.get('confirm'),'true');assert.equal(requests[0].form.get('__RequestVerificationToken'),'fixture-only');
  assert(requests[0].form.get('deletePath').endsWith('/models--owner--fixture'));
  assert(requests[0].form.get('path').endsWith('/snapshots/revision'));
  assert.equal(requests[0].form.get('reviewDigest'),'');
  await page.goto('http://models.test/models');
  await page.getByRole('button',{name:'Delete model External weights'}).click();
  await Promise.all([page.waitForURL('**/models/delete'),page.getByRole('dialog').getByRole('button',{name:'Delete model',exact:true}).click()]);
  assert.equal(requests.length,2);
  assert.deepEqual(Object.fromEntries(requests[1].form),{__RequestVerificationToken:'fixture-only',path:'/mnt/archive/weights',
   deletePath:'/mnt/archive/weights',confirm:'true',reviewDigest:'review-/mnt/archive/weights'});
  await page.goto('http://models.test/models');
  await page.getByRole('button',{name:'Move External weights to Xur'}).click();
  await Promise.all([page.waitForURL('**/models/import'),page.getByRole('dialog').getByRole('button',{name:'Move to Xur',exact:true}).click()]);
  assert.equal(requests.length,3);
  assert.equal(requests[2].path,'/models/import');
  assert.deepEqual(Object.fromEntries(requests[2].form),{__RequestVerificationToken:'fixture-only',path:'/mnt/archive/weights',
   destination:'/var/lib/xur/models/imported-weights',confirm:'true',reviewDigest:'move-/mnt/archive/weights'});
  assert.deepEqual(errors,[]);
  console.log(JSON.stringify({suite:'ModelsUi',result:'Passed',desktopAndMobile:true,confirmationAndCancel:true,repositoryWarning:true,csrfAndConfirmedTarget:true,externalReview:true,moveToXur:true}));
 }finally{await browser.close();}
})().catch(error=>{console.error(error.stack||error);process.exitCode=1;});
