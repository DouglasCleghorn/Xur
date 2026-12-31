const {chromium}=require(process.env.XUR_BROWSER_MODULE||'../../.build/browser/node_modules/playwright');
const fs=require('node:fs'),assert=require('node:assert/strict');

(async()=>{
 const browser=await chromium.launch({headless:true});
 const output='.build/evidence/seats',fixtures=process.env.XUR_UI_FIXTURES||'.build/fast/control-panel';
 fs.mkdirSync(output,{recursive:true});
 try{
  for(const width of [1440,900,390,320]){
   const page=await browser.newPage({viewport:{width,height:900},hasTouch:width<500});
   page.setDefaultTimeout(4500);
   const errors=[];
   let posted,submitted,rejectProfile=true;
   page.on('pageerror',error=>errors.push(error.message));
   await page.route('**/*',async route=>{
    const request=route.request(),url=new URL(request.url()),path=url.pathname;
    if(url.origin!=='https://stations.test'){errors.push('External request');return route.abort();}
    if(path==='/seats/save'){
     const fields=await new Response(request.postDataBuffer(),{headers:{'content-type':request.headers()['content-type']}}).formData();
     posted=fields;
     if(fields.get('name')==='Office')return route.fulfill({status:409,json:{error:'This seat name is already in use.'}});
     return route.fulfill({json:{id:fields.get('id')||'den',revision:Number(fields.get('revision'))+1,
      name:fields.get('name'),gpu:fields.get('gpu'),usb:fields.getAll('usb'),controllers:fields.getAll('controller')}});
    }
    if(path==='/profiles/save'){
     submitted=new URLSearchParams(request.postData());
     if(rejectProfile)return route.fulfill({status:409,json:{error:'This seat changed. Reload the profile to review its hardware.'}});
     return route.fulfill({status:204});
    }
    if(path==='/profiles')return route.fulfill({contentType:'text/html',body:'Saved'});
    if(path.startsWith('/api/'))return route.fulfill({json:{topology:{links:[]}}});
    const file=/\.(css|js|ttf|svg|png)$/.test(path)?'src/Xur.Control/wwwroot'+path:fixtures+path+'.html';
    return fs.existsSync(file)?route.fulfill({path:file}):route.fulfill({status:404});
   });
   const open=name=>page.goto('https://stations.test/'+name);
   const click=locator=>width<500?locator.tap():locator.click();
   async function review(name){
    await page.evaluate(()=>document.fonts.ready);
    assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),name+' fits at '+width);
    await page.screenshot({path:output+'/'+name+'-'+width+'.png',fullPage:true});
   }
   await open('seats-new');
   await review('new');
   await page.getByLabel('Seat name').fill('Den');
   await page.getByLabel('Display GPU').selectOption('0000:02:00.0');
   await page.getByRole('checkbox',{name:/Keyboard/}).check();
   await click(page.getByRole('button',{name:'Create seat'}));
   await page.waitForURL('**/seats?saved=den');
   assert.equal(posted.get('revision'),'0');
   assert.equal(posted.get('usb'),'usb:'+'b'.repeat(64));
   posted=undefined;
   await open('seats');
   if(width<500){
    const menu=page.locator('.mobile-nav-more');
    await click(menu.locator('summary'));
    assert(await menu.getByRole('link',{name:'Seats'}).isVisible());
    await click(menu.locator('summary'));
   }
   const living=page.locator('#tv');
   assert.match(await living.innerText(),/Loaded with Steam Link client/);
   assert.equal(await living.locator('.seat-profile-links a').count(),2);
   assert.equal(await living.getByRole('link',{name:'Edit Living room'}).getAttribute('href'),'/seats?edit=tv');
   await review('list');
   await open('seats-edit');
   const gpu=page.getByLabel('Display GPU'),error=page.locator('.seat-error');
   assert.equal(await page.locator('.seat-delete').count(),0);
   await review('edit');
   await gpu.selectOption('0000:02:00.0');
   assert.match(await error.innerText(),/Guest desktop.*Gaming and office/);
   await click(page.getByRole('button',{name:'Save changes'}));
   assert.equal(posted,undefined);
   await gpu.selectOption('0000:01:00.0');
   const keyboard=page.getByRole('checkbox',{name:/Keyboard/});
   await keyboard.check();
   assert.match(await error.innerText(),/Gaming and office/);
   await review('conflict');
   await keyboard.uncheck();
   assert(await error.isHidden());
   const name=page.getByLabel('Seat name');
   await name.fill('Office');
   await click(page.getByRole('button',{name:'Save changes'}));
   await error.getByText(/already in use/).waitFor();
   assert.equal(await name.inputValue(),'Office');
   assert(await page.locator('.station-controller').first().isChecked());
   await name.fill('Lounge');
   await click(page.getByRole('button',{name:'Save changes'}));
   await page.waitForURL('**/seats?saved=tv');
   assert.equal(posted.get('revision'),'3');
   assert.equal(posted.get('__RequestVerificationToken'),'fixture-only');

   await open('profile-seats-view');
   await page.getByText(/Living room/).first().waitFor();
   await open('workstation-seats');
   await page.getByRole('link',{name:'Gaming and office · Living room'}).waitFor();
   await page.getByRole('link',{name:'Gaming and office · Office'}).waitFor();
   assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
   const rows=page.locator('.workload-editor'),first=rows.first(),picker=first.locator('.seat-picker');
   const data=()=>page.locator('#profile-form').evaluate(form=>Object.fromEntries(new FormData(form)));
   await open('profile-seats-empty');
   assert.equal(await picker.inputValue(),'');
   await picker.selectOption('tv');
   assert.equal((await data()).recipe,'gaming-workstation');
   assert.equal((await data())['seat-0'],'tv');
   assert.equal((await data()).stationUser,'temporary');
   await open('profile-seats');
   assert.equal(await picker.inputValue(),'tv');
   assert.equal((await data())['seat-revision-0'],'3');
   assert.equal((await data())['primary-0'],'true');
   for(const field of ['usb-0','controller-0','gpus-0'])assert.equal((await data())[field],undefined);
   assert.match(await first.locator('.seat-summary').innerText(),/Xbox controller.*fixture-pad-a.*Desk hub/);
   await review('attached');
   await click(page.locator('#add-workload'));
   const next=rows.nth(1),other=next.locator('.seat-picker');
   assert.equal(await other.inputValue(),'');
   assert(await other.locator('option[value=tv]').evaluate(option=>option.disabled));
   if(!await next.locator('.station-devices').evaluate(details=>details.open))await click(next.locator('.station-devices summary'));
   const sharedPad=next.locator('.station-controller').first();
   await sharedPad.check();
   assert.match(await next.locator('.seat-issue').innerText(),/controller.*Living room/);
   await click(page.getByRole('button',{name:'Save profile'}));
   assert.equal(submitted,undefined);
   await sharedPad.uncheck();
   assert(await next.locator('.seat-issue').isHidden());
   await other.selectOption('desk');
   assert.equal((await data())['seat-1'],'desk');
   assert.equal((await data())['seat-revision-1'],'1');
   assert.equal((await data())['primary-1'],undefined);
   await next.locator('.catalog-engine').selectOption('Moonlight',{force:true});
   assert.equal(await other.inputValue(),'desk');
   await next.locator('.catalog-engine').selectOption('llama.cpp',{force:true});
   assert(await other.isHidden());
   assert.equal((await data())['seat-1'],undefined);
   await click(next.locator('.remove-workload'));
   await picker.selectOption('');
   assert.equal((await data())['gpus-0'],'0000:01:00.0');
   assert((await data())['controller-0'].startsWith('controller:'));
   if(!await first.locator('.station-devices').evaluate(details=>details.open))
    await click(first.locator('.station-devices summary'));
   const secondPad=first.locator('.station-controller').nth(1);
   await secondPad.check();
   await picker.selectOption('desk');
   await picker.selectOption('');
   assert(await secondPad.isChecked());
   const save=first.locator('.save-seat'),dialog=page.locator('#save-seat-dialog');
   await save.press('Enter');
   await page.keyboard.press('Escape');
   assert(await dialog.isHidden());
   assert(await save.evaluate(button=>button===document.activeElement));
   await click(save);
   const input=dialog.getByLabel('Seat name');
   await input.fill('Office');
   await input.press('Enter');
   await dialog.getByText(/already in use/).waitFor();
   await review('dialog');
   await input.fill('Den');
   await click(dialog.getByRole('button',{name:'Create seat'}));
   await dialog.waitFor({state:'hidden'});
   assert.equal(posted.getAll('controller').length,2);
   assert.equal(posted.get('gpu'),'0000:01:00.0');
   assert.equal(posted.get('__RequestVerificationToken'),'fixture-only');
   assert.equal(await picker.inputValue(),'den');
   await click(page.locator('#add-workload'));
   assert(await other.locator('option[value=den]').evaluate(option=>option.disabled));
   await other.selectOption('desk');
   await click(first.locator('.remove-workload'));
   assert.equal((await data())['seat-0'],'desk');
   assert.equal((await data())['seat-revision-0'],'1');
   await click(page.getByRole('button',{name:'Save profile'}));
   await page.getByText(/This seat changed/).waitFor();
   assert.equal(await picker.inputValue(),'desk');
   rejectProfile=false;
   await click(page.getByRole('button',{name:'Save profile'}));
   await page.waitForURL('**/profiles');
   assert.equal(submitted.get('seat-0'),'desk');
   assert.equal(submitted.get('seat-1'),null);
   assert.deepEqual(errors,[]);
   await page.close();
   console.log('Seat editor, hardware conflicts, attachments, keyboard and draft preservation passed at '+width+' px.');
  }
 }finally{await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1;});
