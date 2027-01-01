const {chromium} = require('../../.build/browser/node_modules/playwright');
const {spawn} = require('child_process');
const {once} = require('events');
const fs = require('fs'), path = require('path'), assert = require('assert/strict');

async function fixture(child) {
    let output = '';
    return new Promise((resolve, reject) => {
        const timer = setTimeout(() => reject(Error('Updates fixture timed out. ' + output)), 120000);
        child.on('error', reject);
        child.on('exit', code => {
            clearTimeout(timer);
            reject(Error('Updates fixture exited (' + code + '). ' + output));
        });
        child.stderr.on('data', chunk => output += chunk);
        child.stdout.on('data', chunk => {
            output += chunk;
            const match = output.match(/^http:\/\/127\.0\.0\.1:\d+(?=\r?\n)/m);
            if (match) { clearTimeout(timer); resolve(match[0]); }
        });
    });
}

(async () => {
    const out = path.resolve('.build/evidence/updates');
    fs.mkdirSync(out, {recursive:true});
    const child = spawn(process.env.XUR_DOTNET || 'dotnet',
        ['run','--project','tests/Xur.Unit.Tests','-c','Release','--','--updates-fixture'],
        {detached:true, stdio:['ignore','pipe','pipe']});
    let browser;
    try {
        const base = await fixture(child);
        browser = await chromium.launch({headless:true});
        const page = await browser.newPage();
        page.setDefaultTimeout(7500);
        const errors = [], reads = [], posts = [];
        let navigations = 0;
        page.on('pageerror', e => errors.push(e.message));
        page.on('request', r => {
            const {origin, pathname} = new URL(r.url());
            if (origin !== base) errors.push('Nonlocal request ' + origin);
            if (r.isNavigationRequest()) navigations++;
            if (r.method() === 'GET' && /^\/(api\/(page-state\/updates|updates|application-updates|update-all)|updates\/notice)$/.test(pathname))
                reads.push(pathname);
            if (r.method() === 'POST' && pathname.startsWith('/api/')) {
                if (!r.headers().requestverificationtoken) errors.push('Missing CSRF token for ' + pathname);
                posts.push([pathname,r.postDataJSON()]);
            }
        });
        const state = async name => assert.equal((await page.request.post(base + '/fixture/' + name)).status(), 200);
        const button = (name, root = page) => root.getByRole('button',{name,exact:true});
        const visible = text => page.getByText(text,{exact:true}).first().waitFor({state:'visible'});
        const os = page.locator('#os-update');
        const schedule = page.locator('#update-schedule');
        const rows = page.locator('.tool-update-row');
        const last = () => posts.at(-1);
        await page.goto(base + '/updates');
        await page.locator('.updates[data-live=true]').waitFor();
        await page.evaluate(() => document.fonts.ready);
        // A raw write cannot bypass the same anti-forgery check the UI uses.
        assert.equal((await page.request.post(base + '/api/updates',{data:{action:'stage'}})).status(),400);
        await visible('OS update failed');
        assert.match(await os.innerText(),/No update was queued/);
        assert.equal(await button('Reboot to finish').count(),0);
        const toolCount = await rows.count();
        assert.equal(toolCount,22);
        assert.equal(await rows.locator('form, button, a').count(),0);
        assert.equal(await rows.locator('strong').count(),toolCount);
        for (const name of ['QEngine','audio.cpp · CPU','audio.cpp · NVIDIA','audio.cpp · Vulkan',
            'vLLM · AMD','vLLM · AMD gfx1103','vLLM · Intel','vLLM-Omni · AMD','vLLM-Omni · Intel'])
            assert.equal(await page.getByText(name,{exact:true}).count(),1);
        for (const width of [1440,1024,768,390,360,320]) {
            await page.setViewportSize({width,height:width>800?1000:844});
            assert(!(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth+1)),width+' layout overflows');
            assert(await os.locator('.update-versions strong').evaluateAll(nodes =>
                nodes.length===2 && nodes.every(n => n.offsetHeight<=parseFloat(getComputedStyle(n).lineHeight)+1)),
                width+' splits a version across lines');
            if (width===1440 || width===390)
                await page.screenshot({path:path.join(out,'updates-'+width+'.png'),fullPage:true});
        }
        await page.setViewportSize({width:1440,height:1000});
        await rows.first().locator('summary').click();
        await rows.first().locator('p').waitFor();
        const filter = page.getByRole('searchbox',{name:'Filter tools'});
        await filter.fill('qengine');
        await page.locator('.tool-update-row:only-of-type').waitFor();
        assert.match(await rows.innerText(),/QEngine/);
        await filter.fill('');
        await rows.nth(21).waitFor();
        await button('Edit schedule').click();
        const time = schedule.locator('[name=time]'), minutes = schedule.locator('[name=warningMinutes]');
        assert.equal(await time.inputValue(),'03:00');
        assert.equal(await schedule.locator('[name=days]:checked').inputValue(),'6');
        assert.equal(await minutes.inputValue(),'15');
        await page.getByRole('checkbox',{name:'Sunday'}).uncheck();
        await button('Save schedule').click();
        await visible('Choose at least one day.');
        await page.getByRole('checkbox',{name:'Friday'}).check();
        await time.fill('22:30');
        await minutes.fill('30');
        await minutes.press('Tab');
        await state('available');
        await button('Update Xur').waitFor();
        assert.equal(await time.inputValue(),'22:30','Live updates must preserve an unsaved draft');
        await state('offline');
        await visible('Live status is unavailable. Reconnecting…');
        assert(await button('Save schedule').isDisabled());
        await state('online');
        await page.getByText('Live status is unavailable. Reconnecting…').waitFor({state:'hidden'});
        assert.equal(await time.inputValue(),'22:30','Keep edits when the live feed recovers');
        await state('reject');
        await button('Save schedule').click();
        await visible('The schedule could not be saved.');
        assert.equal(await minutes.inputValue(),'30');
        await button('Save schedule').click();
        await visible('Schedule saved.');
        assert.deepEqual(last()[1].schedule,{time:'22:30',days:[4],warningMinutes:30});
        await visible('Friday at 22:30');
        await page.getByRole('switch').click();
        await visible('Paused');
        assert.equal(last()[1].action,'disable');
        await page.getByRole('switch').click();
        await visible('On');
        await state('notice');
        await button('Skip this window').click();
        await page.locator('#update-window-notice').waitFor({state:'hidden'});
        assert.deepEqual(last(),['/api/updates',{action:'skip',windowId:'123'}]);

        await os.getByText('Update log',{exact:true}).click();
        await button('Retry staging').click();
        await os.getByRole('progressbar').waitFor();
        assert.equal(last()[1].action,'stage');
        assert(await button('Update all').isDisabled());
        await state('progress');
        await os.locator('pre').filter({hasText:'Deploying image'}).waitFor();
        await state('ready');
        await visible('Next boot');
        await visible('Ready for the next reboot');
        await button('Reboot to finish').click();
        await button('Reboot now').waitFor();
        await button('Cancel',os).click();
        await button('Reboot to finish').waitFor();
        assert(!posts.some(([url]) => url.includes('/power/')));
        await button('Reboot to finish').click();
        await button('Reboot now').click();
        await visible('Power is blocked during a deployment.');
        assert.equal(last()[0],'/api/power/reboot');
        await button('Refresh status').click();
        await state('downloaded');
        await visible('Downloaded');
        assert.equal(await button('Reboot to finish').count(),0);
        await state('local');
        await visible('Local changes are queued for the next boot. The OS image is unchanged.');
        assert.equal(await os.getByText('45.20261228',{exact:true}).count(),2);
        await button('Reboot to finish').waitFor();
        await state('low-boot');
        await visible('Low boot space');
        assert.match(await os.innerText(),/104 MiB free.*Check space before restarting/);
        assert.match(await os.innerText(),/Local changes are queued/);
        assert.doesNotMatch(await os.innerText(),/Ready for the next reboot/);
        await button('Reboot to finish').waitFor();
        await os.screenshot({path:path.join(out,'updates-low-boot.png')});
        await state('rebuilt');
        await visible('Ready for the next reboot');
        assert.doesNotMatch(await os.innerText(),/Low boot space/);
        assert.equal(await os.getByText('45.20261228',{exact:true}).count(),2,'A version label can cover different images');
        assert.doesNotMatch(await os.innerText(),/Local changes are queued/);
        await state('missing');
        await visible('44.20261012.0');
        assert(await button('Check for updates',os).isDisabled());
        assert.equal(await button('Stage update').count(),0);
        await state('layered');
        await visible('44.20261012.1');
        await visible('Bazzite with local packages');
        await button('Stage update').waitFor();
        await os.getByText('Image and rollback',{exact:true}).click();
        await button('Roll back OS').click();
        await button('Queue rollback').click();
        await visible('Rollback queued');
        assert.doesNotMatch(await os.innerText(),/Local changes are queued/);
        assert.equal(last()[1].action,'rollback');
        await page.setViewportSize({width:360,height:844});
        assert(await os.locator('.update-versions strong').evaluateAll(nodes =>
            nodes.every(n => n.offsetHeight <= parseFloat(getComputedStyle(n).lineHeight)+1)),'Keep both long version numbers together');
        await page.setViewportSize({width:1440,height:1000});
        await state('reset');
        await button('Retry staging').waitFor();
        await button('Check for updates',os).click();
        await os.getByRole('progressbar').waitFor();
        assert.equal(last()[1].action,'check');
        await state('reset');
        await state('available');
        await button('Retry staging').waitFor();
        await button('Update Xur').click();
        await page.getByRole('progressbar',{name:'Updating Xur'}).waitFor();
        assert.equal(last()[0],'/api/application-updates');
        assert.equal(last()[1].action,'update');
        await state('reset');
        await button('Update all').click();
        await page.getByRole('progressbar',{name:'Updating all components'}).waitFor();
        assert.equal(last()[0],'/api/update-all');
        assert.deepEqual(reads,[],'Live views must not poll from the browser');
        assert.equal(navigations,1,'The page must stay mounted');
        assert.deepEqual(errors,[]);
        console.log(JSON.stringify({suite:'UpdatesUi',result:'Passed',render:'Blazor Server',toolCount,posts:posts.length,navigations}));
    } finally {
        await browser?.close();
        if (child.pid && child.exitCode===null && child.signalCode===null) {
            const closed=once(child,'exit');
            process.kill(-child.pid,'SIGINT');
            await closed;
        }
    }
})().catch(e => { console.error(e); process.exitCode=1; });
