const assert = require('assert/strict'), path = require('path'), fs = require('fs');

// Exercise the native player with a locally recorded, synthetic MP4 test pattern.
async function clip(page) {
    return Buffer.from(await page.evaluate(async () => {
        const canvas = document.createElement('canvas');
        canvas.width = 336; canvas.height = 192;
        const context = canvas.getContext('2d'), stream = canvas.captureStream(12);
        const recorder = new MediaRecorder(stream, {mimeType:'video/mp4;codecs=vp9'});
        const chunks = [];
        recorder.ondataavailable = e => chunks.push(e.data);
        const done = new Promise(resolve => recorder.onstop = resolve);
        recorder.start();
        for (let i = 0; i < 5; i++) {
            const bars = ['#3e6385','#4a8dae','#87d9d6','#ffeac2','#e39383','#954c74','#312755'];
            bars.forEach((color, j) => {context.fillStyle = color; context.fillRect(j * 48, 0, 48, 192);});
            context.fillStyle = '#132336';
            context.fillRect(0, 152, 336, 40);
            context.fillStyle = '#eaf5ff';
            context.fillRect(8 + i * 40, 168, 32, 8);
            await new Promise(resolve => setTimeout(resolve, 100));
        }
        recorder.stop();
        await done;
        stream.getTracks().forEach(track => track.stop());
        return Array.from(new Uint8Array(await new Blob(chunks).arrayBuffer()));
    }));
}

module.exports = async function videoLab(page, fixtures) {
    const out = path.resolve('.build/evidence/video-lab');
    fs.mkdirSync(out,{recursive:true});
    const base = '/api/model-lab/videos', now = new Date().toISOString(), media = await clip(page);
    const model = {workloadId:'h3', instanceId:'h3-active', name:'MiniMax H3', gpuCount:4, variant:'fl2va', revision:'a'.repeat(40)};
    const refs = {...model,workloadId:'43',instanceId:'references',variant:'ref2va'};
    const settings = {prompt:'Colour bars moving gently across a studio monitor.',negativePrompt:'blur',task:'t2va',
        inputs:[],duration:5,steps:50,seed:42,canvas:{width:672,height:384,size:'672x384'}};
    const saved = {id:'b'.repeat(32),state:'Completed',created:now,started:now,finished:now,target:model,settings};
    const data = {version:1,queue:[],history:[saved],more:false};
    const image = {name:'frame.png',mimeType:'image/png',buffer:fs.readFileSync('src/Xur.Control/wwwroot/icons/xur-icon-64.png')};
    const audio = {name:'track.wav',mimeType:'audio/wav',buffer:Buffer.from('fixture')};
    let models = [refs,model], submitted;
    await page.route('**/api/model-lab/videos**', async route => {
        const request=route.request(), url=new URL(request.url()), method=request.method();
        const json = value => route.fulfill({json:value});
        if (method!=='GET') assert.equal(request.headers().requestverificationtoken,'fixture-only');
        if (url.pathname===base+'/targets') return json(models);
        if (url.pathname===base && method==='GET') return json(data);
        if (url.pathname===base && method==='POST') {
            submitted = await new Response(request.postDataBuffer(),{headers:{'content-type':request.headers()['content-type']}}).formData();
            const job={...saved,id:'c'.repeat(32),state:'Rendering',settings:{...settings,prompt:submitted.get('prompt')}};
            data.queue=[job];data.version++;
            return json(job);
        }
        if (url.pathname.endsWith('/cancel')) {
            data.queue=[];data.version++;
            return route.fulfill({status:202});
        }
        if (method==='DELETE') {
            assert.equal(url.pathname,base+'/'+saved.id);
            data.history=[];data.version++;
            return route.fulfill({status:204});
        }
        if (url.pathname.endsWith('/content')) return route.fulfill({body:media,contentType:'video/mp4'});
        throw Error('Unexpected video request ' + url.pathname);
    });
    const id = name => page.locator('#video-'+name);
    const checkWidth = async () => assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth+1),
        'video overflow at '+page.viewportSize().width+'px on '+page.url());
    await page.route('http://lab.test/profiles', route => route.fulfill({path:path.join(fixtures,'profiles-h3.html')}));
    await page.goto('http://lab.test/profiles');
    const link = page.getByRole('link',{name:'Generate video'});
    assert.equal(await link.getAttribute('href'),'/model-lab?workload=h3#video');
    await page.locator('.runtime-row summary').click();
    for(const width of [320,390,700,701,760,940,941,1440]){
        await page.setViewportSize({width,height:900});
        await checkWidth();
    }
    await link.click();
    await page.getByText('MiniMax H3 · FL2VA · 4 GPUs',{exact:true}).waitFor();
    assert(await page.locator('#lab-text-controls').isHidden());
    assert.equal(await id('target').inputValue(),'h3');
    await page.waitForFunction(() => document.querySelector('#video-player').readyState >= 2);
    await id('player').evaluate(async player => { player.muted=true; await player.play(); });
    await page.waitForFunction(() => document.querySelector('#video-player').currentTime > 0);
    await id('player').evaluate(player => player.pause());
    assert.equal(await id('download').getAttribute('href'),base+'/'+saved.id+'/content?download=true');
    await id('reuse').click();
    assert.equal(await id('prompt').inputValue(),settings.prompt);
    assert.equal(await id('seed').inputValue(),'42');
    await id('shuffle').click();
    assert.match(await id('seed').inputValue(),/^\d+$/);
    await id('last').setInputFiles(image);
    for(const [label,width,height] of [['desktop',1440,1000],['mobile',390,844],['compact',320,640]]){
        await page.setViewportSize({width,height});
        await checkWidth();
        await page.screenshot({path:path.join(out,label+'.png'),fullPage:true});
    }
    await id('prompt').fill('Waves <img src=x onerror=alert(1)>');
    await id('guided').check();
    await page.getByLabel('Soundscape',{exact:true}).fill('Water');
    await page.getByLabel('Background music',{exact:true}).fill('None');
    await checkWidth();
    await id('generate').click();
    await id('queue').getByText(/Rendering/).waitFor();
    assert.equal(submitted.get('workloadId'),'h3');
    assert.equal(submitted.get('instanceId'),'h3-active');
    assert.equal(submitted.get('size'),'672x384');
    assert.equal(submitted.get('last').name,image.name);
    assert.equal(submitted.get('guided'),'true');
    assert.equal(submitted.get('soundscape'),'Water');
    assert(!submitted.has('subjects'));
    assert(!submitted.has('first'));
    assert.equal(await id('queue').locator('img').count(),0);
    await id('queue').getByRole('button',{name:'Cancel'}).click();
    await page.getByText('Empty',{exact:true}).waitFor();
    await id('target').selectOption('43');
    await id('ref-guide').waitFor();
    for(const width of [701,1010,1011,390]){
        await page.setViewportSize({width,height:900});
        await checkWidth();
    }
    await id('guided').uncheck();
    assert(await id('frames').isHidden());
    assert(await id('inputs').isHidden());
    await id('references').setInputFiles(audio);
    await id('generate').click();
    await id('status').getByText(/Attach an image/).waitFor();
    await id('references').setInputFiles(image);
    await checkWidth();
    await id('generate').click();
    await id('queue').getByText(/Rendering/).waitFor();
    assert.deepEqual(submitted.getAll('references').map(f=>f.name),['track.wav','frame.png']);
    assert.equal(submitted.get('instanceId'),'references');
    data.history.unshift({...data.queue[0],state:'Failed',error:'Synthetic render failed.'});
    data.queue=[];data.version++;
    await page.evaluate(version=>xurLive.push('video-jobs',version,false),data.version);
    await page.getByText('Synthetic render failed.',{exact:true}).waitFor();
    assert.equal(await id('history').locator('img').count(),0);
    await page.locator('#lab-chat-tab').click();
    await page.locator('#lab-chat').waitFor();
    assert(await page.locator('#lab-video').isHidden());
    models=[];
    await page.locator('#lab-video-tab').click();
    await page.getByText(/Load a MiniMax H3 workload/).waitFor();
    assert(await id('generate').isDisabled());
    await id('history').getByText(settings.prompt).click();
    await id('player').waitFor();
    await id('delete').click();
    await id('keep').click();
    assert.equal(data.history.length,2);
    await id('delete').click();
    await id('confirm').click();
    await page.getByText('No videos yet.',{exact:true}).waitFor();
};
