const { chromium } = require(process.env.XUR_BROWSER_MODULE || '../../.build/browser/node_modules/playwright');
const fs = require('node:fs'), assert = require('node:assert/strict');

(async () => {
 const browser = await chromium.launch({headless:true});
 const output = '.build/evidence/moonlight';
 fs.mkdirSync(output,{recursive:true});
 try {
  const page=await browser.newPage(), errors=[];
  page.setDefaultTimeout(4500);
  page.on('pageerror',error=>errors.push(error.message));
  const remote='b'.repeat(32), local='a'.repeat(32);
  let offline=false, directoryReads=0;
  let submitted;
  await page.route('https://stations.test/**',route=>{
   const path=new URL(route.request().url()).pathname;
   if(path==='/profiles/save'){
    submitted=new URLSearchParams(route.request().postData());
    return route.fulfill({status:200,contentType:'text/html',body:'Saved'});
   }
   if(path==='/api/cluster')directoryReads++;
   if(path==='/api/cluster')return route.fulfill({json:{local,servers:[
    {id:local,name:'Local',desktops:[{id:'1',name:'Self',state:'Ready'}]},
    {id:remote,name:'Studio',desktops:offline?[]:[{id:'4',name:'Gaming',state:'Ready'},{id:'6',name:'Edit suite',state:'Starting'}]}
   ]}});
   if(path==='/cluster/invite'){
    assert.equal(route.request().method(),'POST');
    assert.equal(route.request().headers().requestverificationtoken,'fixture-only');
    return route.fulfill({json:{invitation:'fixture-only'}});
   }
   if(path.startsWith('/api/'))return route.fulfill({json:{}});
   const asset=/\.(css|js|ttf|svg)$/.test(path);
   const filename=asset?'src/Xur.Control/wwwroot'+path:(process.env.XUR_UI_FIXTURES||'.build/fast/control-panel')+path+'.html';
   return fs.existsSync(filename)?route.fulfill({path:filename}):route.fulfill({status:404});
  });
  const edit=page.locator('.workload-editor').first(), destination=edit.locator('.moonlight-target');
  const data=()=>page.locator('#profile-form').evaluate(form=>Object.fromEntries(new FormData(form)));
  async function standalone(){
   for(const name of ['stationId','stationName','stationUser'])assert.equal((await data())[name],undefined);
   for(const selector of ['.station-identity-choice','.station-user-choice','.station-new-name','.recipe-choice'])assert(await edit.locator(selector).isHidden());
   assert(await edit.getByRole('combobox',{name:'Display GPU'}).isVisible());
   assert(await page.locator('#data-storage').isHidden());
   const devices=edit.locator('.station-devices summary');
   await devices.focus();
   await devices.press('Enter');
   assert(await edit.getByRole('checkbox',{name:'Primary client'}).isChecked());
   await edit.locator('.station-controller').first().check();
   assert((await data())['controller-0'].startsWith('controller:'));
   await edit.locator('.station-controller').first().uncheck();
   await devices.click();
   assert.equal((await data())['primary-0'],'true');
   assert.equal((await data())['gpus-0'],'0000:01:00.0');
  }
  async function review(name,width){
   assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),name+' fits at '+width);
   await page.screenshot({path:output+'/'+name+'-'+width+'.png',fullPage:true});
  }
  for(const width of [1440,390]){
   await page.setViewportSize({width,height:900});
   await page.goto('https://stations.test/cluster-setup');
   const address=page.getByRole('combobox',{name:'Coordinator address'});
   await address.selectOption('100.95.4.12');
   await review('setup',width);
   const createCluster=page.getByRole('button',{name:'Create cluster'});
   assert.equal(await createCluster.evaluate(b=>new FormData(b.form).get('address')),'100.95.4.12');
   const invitation=page.getByLabel('One-time invitation');
   assert.equal(await invitation.getAttribute('type'),'password');
   await invitation.fill('fixture-only');
   assert.equal(await page.getByRole('button',{name:'Join cluster'}).evaluate(b=>new FormData(b.form).get('action')),'join');
   await page.goto('https://stations.test/cluster');
   const create=page.getByRole('button',{name:'New client profile for Gaming on Studio'});
   assert.equal(await create.evaluate(button=>new FormData(button.form).get('desktop')),'4');
   assert.equal(await page.locator('form[action="/profiles/create"]').count(),1);
   await review('cluster',width);
   await page.getByRole('button',{name:'Create invitation'}).click();
   await page.getByRole('button',{name:'Copy invitation'}).waitFor();
   assert.equal(await page.locator('.cluster-code input').inputValue(),'fixture-only');
   await page.goto('https://stations.test/profile-edit-moonlight-new');
   await edit.getByText(/1 cluster desktop is ready/).waitFor();
   assert.equal((await data()).recipe,'moonlight-client');
   assert.equal((await data())['moonlight-target-0'],remote+'/4');
   await standalone();
   await page.goto('https://stations.test/profile-view-moonlight');
   await page.getByRole('link',{name:'Studio / Gaming'}).waitFor();
   await page.getByText(/1920 × 1080 at 60 FPS/).waitFor();
   assert(!await page.getByText('Default user').count());
   await page.goto('https://stations.test/workstations-moonlight');
   assert.equal(await page.locator('[data-station="seat"]').count(),0,'A receiving client never appears as a workstation');
   assert.equal(await page.locator('a[data-cluster-desktop]').count(),0);
   await page.goto('https://stations.test/profile-edit-moonlight');
   await edit.getByText(/1 cluster desktop is ready/).waitFor();
   assert.equal(await destination.inputValue(),remote+'/4');
   assert.equal((await data()).recipe,'moonlight-client');
   await standalone();
   assert.equal(await destination.locator('option').count(),4);
   assert(await destination.locator('option').last().evaluate(option=>option.disabled));
   assert(await edit.locator('.client-display-warning').isHidden());
   await review('client',width);
   offline=true;
   await edit.getByRole('button',{name:'Refresh servers'}).click();
   await edit.getByText(/Its selection is preserved/).waitFor();
   assert.equal((await data())['moonlight-target-0'],remote+'/4');
   offline=false;
   await destination.selectOption('external');
   await edit.locator('[data-moonlight=host]').fill('gaming-pc.local');
   await edit.locator('[data-moonlight=port]').fill('48089');
   await edit.locator('[data-moonlight=app]').fill('Steam Big Picture');
   await edit.locator('[data-moonlight=bitrate]').fill('35000');
   assert.equal((await data())['moonlight-app-0'],'Steam Big Picture');
   assert(await edit.locator('.moonlight-status').isHidden());
   await review('external',width);
   await destination.selectOption('picker');
   assert.equal((await data())['moonlight-host-0'],undefined);
   assert.equal((await data())['moonlight-fps-0'],undefined);
   await page.goto('https://stations.test/profile-edit-empty');
   await edit.getByRole('combobox',{name:'Workload type'}).click();
   await page.getByRole('option',{name:'Moonlight client',exact:true}).click();
   await edit.locator('.client-display-warning').waitFor();
   await edit.getByText(/1 cluster desktop is ready/).waitFor();
   await destination.selectOption(remote+'/4');
   assert.equal((await data()).recipe,'moonlight-client');
   await standalone();
   await page.getByRole('button',{name:'Save profile'}).click();
   await page.waitForURL('**/profiles/save');
   assert.equal(submitted.get('recipe'),'moonlight-client');
   assert.equal(submitted.get('moonlight-target-0'),remote+'/4');
   assert(!submitted.has('stationUser')&&!submitted.has('stationId'));
   await page.goto('https://stations.test/profile-edit-moonlight');
   await edit.getByText(/1 cluster desktop is ready/).waitFor();
   await page.locator('#add-workload').click();
   assert.equal((await data()).stationUser,'temporary');
   assert.deepEqual(await page.locator('#profile-form').evaluate(f=>new FormData(f).getAll('recipe')),['moonlight-client','gaming-workstation']);
   const next=page.locator('.workload-editor').last();
   await next.getByRole('combobox',{name:'Workload type'}).click();
   await page.getByRole('option',{name:'Moonlight client',exact:true}).click();
   assert.equal((await data())['moonlight-target-1'],'picker');
   await edit.locator('.remove-workload').click();
   assert.equal((await data())['moonlight-target-0'],'picker');
   await edit.getByRole('combobox',{name:'Workload type'}).click();
   await page.getByRole('option',{name:'Workstation',exact:true}).click();
   assert.equal((await data()).recipe,'gaming-workstation');
   assert(await edit.locator('.station-user-choice').isVisible());
   assert.equal((await data()).stationUser,'temporary');
   assert.equal((await data())['moonlight-target-0'],undefined);
   const beforeSteam=directoryReads;
   await page.goto('https://stations.test/profile-edit-empty');
   await edit.getByRole('combobox',{name:'Workload type'}).click();
   await page.getByRole('option',{name:'Steam Link client',exact:true}).click();
   const reconnect=edit.getByRole('checkbox',{name:/Connect automatically/});
   assert.equal((await data()).recipe,'steam-link-client');
   assert(await edit.locator('.client-display-warning').isVisible());
   assert(await edit.locator('.moonlight-settings').isHidden());
   assert(!await reconnect.isChecked());
   await standalone();
   await reconnect.check();
   await page.getByRole('button',{name:'Save profile'}).click();
   await page.waitForURL('**/profiles/save');
   assert.equal(submitted.get('recipe'),'steam-link-client');
   assert.equal(submitted.get('steam-link-auto-0'),'true');
   assert(![...submitted.keys()].some(k=>k.startsWith('moonlight-')||k.startsWith('station')));
   await page.goto('https://stations.test/workstations-steam-link');
   assert.equal(await page.locator('[data-station="seat"]').count(),0);
   await page.goto('https://stations.test/profile-view-steam-link');
   await page.getByText(/Connect automatically in Steam Link/).waitFor();
   await page.goto('https://stations.test/profile-edit-steam-link');
   assert(await reconnect.isChecked());
   assert(await edit.locator('.client-display-warning').isHidden());
   await standalone();
   await review('steam-link',width);
   assert.equal(directoryReads,beforeSteam,'Steam Link works independently of the Moonlight cluster');
   await page.locator('#add-workload').click();
   await next.getByRole('combobox',{name:'Workload type'}).click();
   await page.getByRole('option',{name:'Steam Link client',exact:true}).click();
   const fresh=next.getByRole('checkbox',{name:/Connect automatically/});
   assert(!await fresh.isChecked());
   await fresh.check();
   assert.equal((await data())['steam-link-auto-1'],'true');
   await edit.locator('.remove-workload').click();
   assert.equal((await data())['steam-link-auto-0'],'true');
   await edit.getByRole('combobox',{name:'Workload type'}).click();
   await page.getByRole('option',{name:'Moonlight client',exact:true}).click();
   assert.equal((await data())['steam-link-auto-0'],undefined);
   assert.equal((await data())['moonlight-target-0'],'picker');
   await edit.getByText(/1 cluster desktop is ready/).waitFor();
  }
  assert.deepEqual(errors,[]);
  console.log('Steam Link, Moonlight, cluster invitations and target controls passed at 1440 and 390px.');
 }finally{await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1;});
