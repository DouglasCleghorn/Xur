// Render the manager's real Razor pages, with synthetic guest data only.
const {chromium} = require('../../.build/browser/node_modules/playwright');
const assert = require('node:assert/strict');
const fs = require('node:fs');

async function check(browser, width, height) {
    const touch = width < 700;
    const context = await browser.newContext({viewport:{width,height}, hasTouch:touch, isMobile:touch});
    const page = await context.newPage(), errors = [], requests = [];
    page.setDefaultTimeout(5000);
    page.on('pageerror', e => errors.push(e.message));
    const jpeg = await page.evaluate(() => {
        const c = document.createElement('canvas');
        c.width = 80; c.height = 50;
        const ctx = c.getContext('2d');
        ctx.fillStyle = '#295080';
        ctx.fillRect(0, 0, c.width, c.height);
        return c.toDataURL('image/jpeg').split(',')[1];
    });
    let names = {99:'Main desktop',101:'Compile',102:'Agent <demo>',103:'Dashboard checks'};
    let missing, status = 200, active = 0, peak = 0;
    const version = '0123456789abcdef01234567';
    await context.route('**/*', async route => {
        const req = route.request(), url = new URL(req.url()), path = url.pathname;
        if (url.hostname !== 'screens.test') { errors.push(req.url()); return route.abort(); }
        if (path === '/api/t3os/status')
            return route.fulfill({json:{installed:'1.0.0',enabled:true,running:true,missing:[],
                openCode:{status:{state:'Succeeded'},models:[{name:'Code <local>',contextTokens:32768},{name:'Build · lab'}]}}});
        if (path === '/api/t3os/screens') {
            if (req.method() !== 'POST' || req.headers().requestverificationtoken !== 'fixture-only')
                errors.push('missing protected POST');
            const query = req.postDataJSON();
            requests.push(query);
            peak = Math.max(peak, ++active);
            try {
                if (status !== 200) return await route.fulfill({status,json:{error:'Guest stopped.'}});
                const json = Object.entries(names).map(([key,name]) => {
                    const visible = Object.hasOwn(query.visible, key) && +key !== missing;
                    return {display:+key, name, version:visible ? version : null,
                        image:visible && query.visible[key] !== version ? jpeg : null};
                });
                return await route.fulfill({json});
            } finally { active--; }
        }
        const file = path === '/t3os' || path === '/t3os/screens'
            ? '.build/fast/control-panel/' + path.slice(1).replace('/', '-') + '.html'
            : 'src/Xur.Control/wwwroot' + path;
        if (!fs.existsSync(file)) { errors.push(path); return route.abort(); }
        return route.fulfill({path:file,headers:{'Content-Security-Policy':
            "default-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; form-action 'self'; base-uri 'self'"}});
    });
    try {
        await page.goto('https://screens.test/t3os');
        const models = page.locator('#t3os-models summary');
        await models.focus();
        await page.keyboard.press('Enter');
        await page.getByText('Build · lab', {exact:true}).waitFor();
        assert.match(await page.locator('#t3os-model-list').textContent(), /Code <local>/);
        assert.equal(await page.locator('#t3os-provider').getAttribute('href'),
            'http://screens.test:3774/settings/providers?instanceId=xur_opencode');
        assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
        await page.keyboard.press('Tab');
        assert(await page.getByRole('button',{name:'Refresh models'}).evaluate(b => document.activeElement === b));
        await page.getByRole('link',{name:'View screens'}).click();
        const wall = page.locator('#t3os-screens'), pause = wall.locator('#screens-pause');
        const tile = id => wall.locator('.tile').filter({hasText:':' + id});
        const narrow = async () => assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
        await wall.locator('.tile.live').nth(touch ? 1 : 3).waitFor();
        assert.equal(await tile(102).locator('.who').textContent(), names[102]);
        assert.equal(await tile(99).locator('canvas').evaluate(c => c.width), 80);
        assert.deepEqual(requests[0], {visible:{99:null}, focus:null});
        await narrow();
        if (touch) {
            assert(!Object.hasOwn(requests.at(-1).visible, '103'));
            await tile(101).tap();
        } else {
            await wall.locator('#screens-focus').focus();
            await page.keyboard.press('Tab');
            await page.keyboard.press('Tab');
            assert(await tile(101).evaluate(b => document.activeElement === b));
            await page.keyboard.press('Enter');
        }
        await tile(101).and(wall.locator('.big')).waitFor();
        await page.waitForRequest(r => r.url().endsWith('/api/t3os/screens') && r.postDataJSON().focus === 101);
        assert(requests.some(q => q.visible[99] === version));
        await narrow();
        await page.keyboard.press('ArrowRight');
        await tile(102).and(wall.locator('.big.live')).waitFor();
        await page.keyboard.press('Escape');
        assert.equal(await wall.locator('.big').count(), 0);
        assert(await tile(102).evaluate(b => document.activeElement === b));

        await pause.click();
        assert.equal(await pause.innerText(), 'Resume previews');
        const stopped = requests.length;
        await page.waitForTimeout(600);
        assert.equal(requests.length, stopped);
        await pause.click();
        await wall.locator('#screens-focus').click();
        await tile(102).and(wall.locator('.big.live')).waitFor();
        // A focused screen closes. Keep keyboard navigation and the rest of the wall working.
        delete names[102];
        missing = 101;
        await tile(99).and(wall.locator('.big.live')).waitFor();
        await tile(101).getByText('Preview unavailable').waitFor();
        assert.equal(await tile(102).count(), 0);
        names[102] = 'New screen';
        missing = null;
        await tile(102).and(wall.locator('.live')).waitFor();
        assert.deepEqual(await wall.locator('.id').allTextContents(), [':99',':101',':102',':103']);
        await wall.locator('#screens-grid').click();
        if (!touch) {
            // A very tall viewport exercises rotation beyond a single batch.
            for (let id = 104; id <= 140; id++) names[id] = 'Agent ' + (id - 100);
            await tile(140).waitFor();
            await page.setViewportSize({width, height:3600});
            await wall.locator('.tile.live').nth(15).waitFor();
            assert.equal(Math.max(...requests.map(q => Object.keys(q.visible).length)), 12);
            await page.setViewportSize({width,height});
            await tile(140).scrollIntoViewIfNeeded();
            await tile(140).and(wall.locator('.live')).waitFor();
            assert(!Object.hasOwn(requests.at(-1).visible, '99'));
            await tile(140).click();
            await page.waitForRequest(r => r.url().endsWith('/api/t3os/screens') && r.postDataJSON().focus === 140);
            // A single desktop can use the full resolution, too.
            names = {99:'Main desktop'};
            await page.waitForRequest(r => r.url().endsWith('/api/t3os/screens') && r.postDataJSON().focus === 99);
            await wall.locator('#screens-grid').click();
            await page.waitForRequest(r => r.url().endsWith('/api/t3os/screens') && r.postDataJSON().focus === 99);
        }
        status = 409;
        await wall.getByText('Guest stopped.').waitFor();
        assert.equal(await wall.locator('canvas').count(), 0);
        status = 200;
        await wall.locator('.tile.live').first().waitFor();
        status = 401;
        await wall.getByText('Refresh this page to sign in again.').waitFor();
        assert.equal(await wall.locator('canvas').count(), 0);
        assert.equal(peak,1);
        assert.deepEqual(errors,[]);
        console.log('t3os screen previews passed at ' + width + 'px');
    } finally { await context.close(); }
}

(async () => {
    const browser = await chromium.launch();
    try { for (const [w,h] of [[1440,900],[390,844],[320,720]]) await check(browser,w,h); }
    finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
