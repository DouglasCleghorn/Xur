// Render fixtures first with Xur.Unit.Tests --control-panel-render .build/evidence/network-shares-render.
// This test takes no screenshots and uses only synthetic credentials and addresses.
const {chromium}=require('../../.build/browser/node_modules/playwright');
const fs=require('fs'),assert=require('assert/strict');
(async()=>{
 const browser=await chromium.launch({headless:true});
 try{
  const page=await browser.newPage(),requests=[],errors=[];
  page.setDefaultTimeout(7500);
  page.on('pageerror',error=>errors.push(error.message));
  await page.addInitScript(()=>Object.defineProperty(navigator,'clipboard',{value:{writeText:async text=>window.copied=text}}));
  const fixture=name=>fs.readFileSync((process.env.XUR_RENDER_OUTPUT||'.build/evidence/network-shares-render')+'/'+name+'.html','utf8').replace(/<script\b[^>]*>[\s\S]*?<\/script>/gi,'')+'<script src="/network-shares.js"></script>';
  let html=fixture('network-shares');
  await page.route('https://smb.test/**',route=>{
   const request=route.request(),path=new URL(request.url()).pathname;
   if(request.method()==='POST'){requests.push({path,headers:request.headers(),body:request.postDataJSON()});return route.fulfill({contentType:'application/json',body:'{}'});}
   if(path==='/storage/network')return route.fulfill({contentType:'text/html',body:html});
   const file='src/Xur.Control/wwwroot'+path;
   return route.fulfill({body:fs.existsSync(file)?fs.readFileSync(file):'',contentType:path.endsWith('.js')?'application/javascript':path.endsWith('.css')?'text/css':'application/octet-stream'});
  });
  const models=page.locator('.share-row').filter({hasText:'NAS models'});
  const datasets=page.locator('.share-row').filter({hasText:'NAS datasets'});
  let colors;
  for(const width of [1440,1199,1080,1024,768,600,411,320,390]){
   await page.setViewportSize({width,height:900});await page.goto('https://smb.test/storage/network');
   await page.getByRole('heading',{name:'Connected shares'}).waitFor();
   const space=models.locator('.share-space');
   assert.match(await space.innerText(),/5 TiB used of 8 TiB.*3 TiB free.*62.5% used/s);
   assert.deepEqual(await space.getByRole('meter',{name:'Used space on NAS models'}).evaluate(m=>[m.value,m.max]),[5*2**40,8*2**40]);
   assert.equal(await datasets.locator('meter').count(),0);
   assert.equal(await datasets.locator('.share-space').innerText(),'Connect to see usage');
   const icons=await page.locator('.share-name svg').evaluateAll(nodes=>nodes.map(node=>getComputedStyle(node).color));
   assert.equal(new Set(icons).size,3,'Distinct fixture shares use distinct icon colors');
   colors??=icons;
   assert.deepEqual(icons,colors,'Colors persist across reloads and screen sizes');
   assert(await space.locator('meter').evaluate(m=>getComputedStyle(m).getPropertyValue('--drive')!=='' && m.clientWidth>0));
   assert.equal(await page.locator('.error').filter({hasText:'Not mounted'}).count(),0,'A disconnected share is a normal state');
   assert.equal(await page.locator('input[type=password]').count(),2);
   assert.equal(await page.locator('form:has(input[type=password])').evaluateAll(forms=>forms.every(f=>f.method==='post')),true,'Password forms never fall back to a GET');
   assert(!(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth+1)),'No page overflow at '+width);
   await page.locator('[data-share-tab=hosted]').click();
   assert.match(await page.locator('.hosted-grid .share-space').innerText(),/465 GiB used of 500 GiB.*30 GiB free.*93% used/s);
   assert(await page.locator('.hosted-grid .drive-low meter').isVisible());
   assert(!(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth+1)),'No hosted overflow at '+width);
   await page.locator('[data-share-tab=connections]').click();
  }
  await datasets.getByRole('button',{name:'Test access',exact:true}).click();
  await page.getByText('SMB login and filesystem access verified.',{exact:true}).waitFor();
  assert.equal(requests.at(-1).body.action,'test');
  await datasets.getByText('Folders and settings').click();
  await datasets.getByRole('button',{name:'Remove connection'}).click();
  await page.getByRole('dialog').getByRole('button',{name:'Cancel'}).click();
  assert.equal(requests.length,1,'Cancel leaves the saved connection in place');
  await page.locator('[data-share-tab=hosted]').click();
  assert.equal(new URL(page.url()).searchParams.get('view'),'hosted');
  await page.getByRole('button',{name:'Copy address for datasets'}).click();
  assert.equal(await page.evaluate(()=>window.copied),'smb://192.0.2.10/datasets');
  await page.locator('.share-row:visible summary').click();
  const access=page.locator('.smb-access-form');
  await access.getByRole('button',{name:'Remove share'}).click();
  await page.keyboard.press('Escape');
  assert.equal(requests.length,1,'Escape cancels removal of a hosted folder');
  await access.locator('[name=allowedClients]').fill('192.0.2.20\n198.51.100.0/24');
  await Promise.all([page.waitForNavigation(),access.getByRole('button',{name:'Save allowed systems'}).click()]);
  await page.waitForFunction(()=>!document.querySelector('#network-shares').hasAttribute('aria-busy'));
  assert.deepEqual(requests.find(r=>r.path.endsWith('/hosted/access')).body.allowedClients,['192.0.2.20','198.51.100.0/24']);
  assert(await page.locator('#hosting-heading').isVisible());
  await page.locator('[data-share-tab=connections]').click();
  await page.getByRole('button',{name:'Add connection'}).click();
  const form=page.locator('#smb-connection-form');
  for(const [name,value] of Object.entries({name:'Test NAS',server:'nas.test',share:'data',username:'fixture-user',password:'synthetic-password',domain:'LAB'}))await form.locator('[name='+name+']').fill(value);
  await form.getByRole('button',{name:'Save connection'}).click();
  await page.waitForFunction(()=>document.querySelector('#smb-connection-form [name=password]').value==='');
  const saved=requests.find(r=>r.path==='/api/storage/network/connections');
  assert.equal(saved.body.password,'synthetic-password');assert.equal(saved.body.uid,1000);assert.equal(saved.body.readOnly,true);assert.equal(saved.body.encrypt,true);
  assert(saved.headers.requestverificationtoken,'Mutations include CSRF token');
  assert(!page.url().includes('synthetic-password'));
  assert.equal(await models.getByText(/enable symbolic links/).count(),0);
  html=fixture('network-shares-unavailable');
  await page.goto('about:blank');
  await page.goto('https://smb.test/storage/network#smb-'+'b'.repeat(32));
  assert(await models.evaluate(row=>row.matches(':target')));
  assert(await models.getByText(/enable symbolic links.*Disconnect.*Connect/).isVisible());
  assert.equal(await datasets.getByText(/enable symbolic links/).count(),0);
  assert.equal(await models.locator('.share-space').innerText(),'Usage unavailable');
  assert.equal(await models.locator('meter').count(),0);
  assert(await models.getByRole('button',{name:'Disconnect',exact:true}).isEnabled());
  assert.equal(await datasets.locator('.share-space').innerText(),'Connect to see usage');
  await page.locator('[data-share-tab=hosted]').click();
  assert.equal(await page.locator('.hosted-grid .share-space').innerText(),'Usage unavailable');
  assert.deepEqual(errors,[]);
  console.log(JSON.stringify({suite:'NetworkSharesUi',result:'Passed',desktopAndMobile:true,csrf:true,passwordPostOnly:true,testFeedback:true,allowedSystems:true}));
 }finally{await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1;});
