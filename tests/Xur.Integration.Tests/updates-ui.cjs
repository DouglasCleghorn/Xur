const {chromium}=require('../../.build/browser/node_modules/playwright');
const {execFileSync}=require('child_process'),fs=require('fs'),path=require('path'),assert=require('assert/strict');
(async()=>{
 const out=path.resolve('.build/fast');fs.mkdirSync(out,{recursive:true});
 execFileSync(process.env.XUR_DOTNET||'dotnet',['run','--project','tests/Xur.Unit.Tests','-c','Release','--','--updates-render',path.join(out,'updates.html')],{stdio:'pipe'});
 const browser=await chromium.launch({headless:true});
 try{
  const page=await browser.newPage();
  const queries=[],posts=[],progress=[],full=[];
  await page.route('http://updates.test/**',route=>{
   const url=new URL(route.request().url());
   if(url.pathname==='/updates/notice'){
    queries.push(url.searchParams.get('shown'));
    return route.fulfill({status:204});
   }
   if(url.pathname==='/api/updates' && route.request().method()==='POST'){
    posts.push(route.request().postDataJSON());
    return route.fulfill({status:202});
   }
   if(url.pathname==='/api/page-state/updates'){
    progress.push(url.pathname);
    return route.fulfill({json:{current:'current',busy:false,osBusy:false}});
   }
   if(url.pathname==='/api/updates'||url.pathname==='/api/application-updates'){
    full.push(url.pathname);return route.fulfill({status:500});
   }
   if(url.pathname.endsWith('.js'))return route.fulfill({body:fs.readFileSync('src/Xur.Control/wwwroot'+url.pathname),contentType:'application/javascript'});
   const file=url.pathname==='/setup.css'?'src/Xur.Control/wwwroot/setup.css':(url.pathname.startsWith('/fonts/')||url.pathname.startsWith('/icons/'))?'src/Xur.Control/wwwroot'+url.pathname:path.join(out,'updates.html');
   return route.fulfill({body:fs.readFileSync(file),contentType:url.pathname.endsWith('.css')?'text/css':url.pathname.endsWith('.ttf')?'font/ttf':url.pathname.endsWith('.svg')?'image/svg+xml':'text/html'});
  });
  await page.addInitScript({path:'src/Xur.Control/wwwroot/live.js'});
  await page.clock.install();
  await page.goto('http://updates.test/');
  assert.equal(queries.length,0,'The first notice comes from static Razor rendering');
  await page.evaluate(()=>window.xurLive.push('updates',{current:'current',busy:false,osBusy:false}));
  await page.clock.fastForward(31000);
  assert.deepEqual(progress,[],'The page receives progress over the circuit');
  assert.deepEqual(queries,[],'The notice has no browser refresh loop');
  assert.deepEqual(full,[],'Progress must not fetch complete update payloads');
  const toolCount=await page.locator('.tool-update-row').count();
  assert.equal(toolCount,22);
  assert.equal(await page.locator('.tool-update-row form, .tool-update-row button, .tool-update-row a').count(),0);
  assert.equal(await page.locator('.tool-update-row strong').count(),toolCount);
  for(const name of ['QEngine','audio.cpp · CPU','audio.cpp · NVIDIA','audio.cpp · Vulkan','vLLM · AMD','vLLM · AMD gfx1103','vLLM · Intel','vLLM-Omni · AMD','vLLM-Omni · Intel'])
   assert.equal(await page.getByText(name,{exact:true}).count(),1);
  assert.equal(await page.getByRole('button',{name:'Update Xur',exact:true}).count(),1);
  assert.equal(await page.locator('#os-update').getByRole('button',{name:'Update',exact:true}).count(),1);
  assert.equal(await page.locator('input[name="time"]').inputValue(),'03:00');
  assert.equal(await page.locator('input[name="days"]:checked').count(),1);
  assert.equal(await page.locator('input[name="days"]:checked').inputValue(),'6');
  assert.equal(await page.locator('input[name="warningMinutes"]').inputValue(),'15');
  await page.getByRole('button',{name:'Skip this window',exact:true}).waitFor({state:'visible'});
  for(const [label,width,height] of [['desktop',1440,1000],['mobile',390,844]]){
   await page.setViewportSize({width,height});await page.locator('.tool-update-row summary').first().click();
   assert(!(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth+1)),label+' layout overflows');
   await page.screenshot({path:path.join(out,'updates-'+label+'.png'),fullPage:true});
   await page.locator('.tool-update-row summary').first().click();
  }
  await page.getByRole('button',{name:'Skip this window',exact:true}).click();
  await page.locator('#update-window-notice').waitFor({state:'hidden'});
  assert.deepEqual(posts,[{action:'skip',windowId:'123'}]);
  assert(queries.every(id=>id==='123'));
  console.log(JSON.stringify({suite:'UpdatesUi',result:'Passed',render:'Real Razor component with test inventory',toolCount,versionsOnlyForBundledTools:true,desktopAndMobile:true}));
 }finally{await browser.close();}
})().catch(e=>{console.error(e.message);process.exitCode=1;});
