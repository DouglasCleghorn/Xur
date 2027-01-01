// Exercise the restored Moonlight Web client with a local, synthetic WebSocket peer.
const {chromium} = require('../../.build/browser/node_modules/playwright');
const assert = require('node:assert/strict');
const fs = require('node:fs');

async function sample(page) {
    // A keyframe made by the browser keeps the fixture independent of host codecs and personal screens.
    return Buffer.from(await page.evaluate(async () => {
        const canvas = document.createElement('canvas');
        canvas.width = 1280; canvas.height = 720;
        const context = canvas.getContext('2d');
        context.fillStyle = '#295080'; context.fillRect(0, 0, 1280, 720);
        const frame = new VideoFrame(canvas, {timestamp: 0});
        let bytes;
        const encoder = new VideoEncoder({
            output(chunk) { bytes = new Uint8Array(chunk.byteLength); chunk.copyTo(bytes); },
            error(e) { throw e; }
        });
        encoder.configure({codec:'avc1.42E01F', width:1280, height:720, bitrate:1000000, framerate:30, avc:{format:'annexb'}});
        encoder.encode(frame, {keyFrame:true});
        await encoder.flush();
        encoder.close(); frame.close();
        return Array.from(bytes);
    }));
}

async function check(browser, width, height) {
    const touch = width < 700;
    const context = await browser.newContext({viewport:{width,height}, hasTouch:touch, isMobile:touch, reducedMotion:'reduce'});
    const errors = [], requests = [], offers = [], sockets = [];
    const root = '/workstations/w1/desktop', fixture = '.build/fast/control-panel/';
    let frames = 0, keyFrame;
    context.on('page', p => p.on('pageerror', e => errors.push(e.message)));
    await context.route('**/*', async r => {
        const req = r.request(), url = new URL(req.url()), u = url.pathname;
        if (url.hostname !== 'stations.test') { errors.push(req.url()); return r.abort(); }
        if (u === root + '/prepare') {
            requests.push([req.method(), req.headers().requestverificationtoken]);
            return r.fulfill({json:{name:'Studio <screen>',hostId:314,appId:74,ticket:'session'+requests.length}});
        }
        if (u.endsWith('/api/authenticate')) return r.fulfill({status:204});
        if (u.endsWith('/api/role')) return r.fulfill({json:{role:{
            default_settings:{mouseMode:'follow',enterFullscreenOnStreamStart:false},
            permissions:{allow_transport_webrtc:false,allow_transport_websockets:true}
        }}});
        if (u.endsWith('/screenshot')) return r.fulfill({status:409,json:{error:'No screenshot'}});
        const vendor = u.startsWith('/vendor/moonlight-web/');
        const file = u === root ? fixture+'moonlight-web.html' : u === '/workstations' ? fixture+'workstations-populated.html'
            : vendor ? 'src/Xur.Control/.build/libman'+u.slice(7) : 'src/Xur.Control/wwwroot'+u;
        if (!fs.existsSync(file)) { errors.push(u); return r.abort(); }
        const headers = {};
        if (u === root || vendor) {
            headers['Cross-Origin-Embedder-Policy'] = 'require-corp';
            headers['Content-Security-Policy'] = "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; frame-ancestors 'none'";
        }
        if (u === root) {
            headers['Cross-Origin-Opener-Policy'] = 'same-origin';
            headers['Content-Security-Policy'] += "; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; worker-src 'self' blob:; media-src 'self' blob:; base-uri 'none'; form-action 'none'";
        }
        return r.fulfill({path:file,headers});
    });
    const timers = [];
    await context.routeWebSocket('**/*', ws => {
        sockets.push(ws.url());
        ws.onMessage(message => {
            if (typeof message !== 'string') { frames++; return; }
            const data = JSON.parse(message);
            if (data.Request) {
                offers.push(data.Request);
                ws.send(JSON.stringify({Response:{video_codec:1,app_name:'Desktop',audio_channel_count:2,audio_sample_rate:48000,
                    audio_coupled_streams:1,audio_samples_per_frame:960,audio_mapping:[0,1]}}));
                let time = 0;
                const timer = setInterval(() => {
                    const header = Buffer.alloc(6);
                    header[0] = 1; header[1] = 1; header.writeUInt32BE(time += 80000, 2);
                    ws.send(Buffer.concat([header,keyFrame]));
                    ws.send(Buffer.from([2, 0xf8, 0xff, 0xfe]));
                },80);
                timers.push(timer);
                ws.onClose(() => clearInterval(timer));
            }
            if (data.Stats) ws.send(JSON.stringify({Stats:{Pong:data.Stats.Ping}}));
        });
    });
    try {
        const parent = await context.newPage();
        await parent.goto('https://stations.test/workstations');
        keyFrame = await sample(parent);
        const open = parent.getByRole('link',{name:/Open desktop/});
        assert.equal(await open.count(),1);
        await parent.locator('.station-create summary').first().focus();
        await parent.keyboard.press('Tab');
        assert(await open.evaluate(x=>document.activeElement===x));
        const opened = context.waitForEvent('page',{timeout:5000});
        if (touch) await open.tap(); else await parent.keyboard.press('Enter');
        const p = await opened;
        p.setDefaultTimeout(7000);
        const connected = () => p.waitForFunction(() => document.querySelector('video')?.videoWidth === 1280 &&
            document.getElementById('modal-overlay').classList.contains('modal-disabled'));
        await connected();
        assert.deepEqual(requests,[['POST','fixture-only']]);
        assert.equal(sockets[0],'wss://stations.test'+root+'/session1/api/host/stream/web_socket');
        assert.deepEqual([offers[0].host_id,offers[0].app_id,offers[0].bitrate],[314,74,10000]);
        await p.waitForFunction(() => document.elementFromPoint(innerWidth * 0.6, innerHeight * 0.46)?.classList.contains("video-stream"));
        const previous = frames;
        if (touch) await p.touchscreen.tap(Math.floor(width*.6),Math.floor(height*.46));
        else { await p.mouse.click(width/2,height/2); await p.keyboard.press('x'); }
        for(let attempt=0; attempt<20 && frames===previous; attempt++) await p.waitForTimeout(50);
        assert(frames > previous, 'Input reached the stream');
        const menu = p.locator('#sidebar-button');
        if (touch) await menu.tap(); else await p.keyboard.press('Control+Alt+m');
        await p.waitForSelector('.sidebar-show');
        assert.equal(await p.locator('#sidebar-parent h1').textContent(),'Studio <screen>');
        const box = await p.locator('#sidebar-parent').boundingBox();
        assert(box.x>=-1 && box.y>=-1 && box.x+box.width<=width+1 && box.y+box.height<=height+1);
        const action = name => p.getByRole('button',{name,exact:true});
        if (!touch) {
            await p.keyboard.press('Tab');
            assert(await action('Fullscreen').evaluate(x=>document.activeElement===x));
            await action('Fullscreen').click();
            await p.waitForFunction(()=>!!document.fullscreenElement);
            await p.evaluate(()=>document.exitFullscreen());
        }
        await action('Mute').click();
        assert.equal(await p.locator('audio').evaluate(a=>a.volume),0);
        await action('Unmute').click();
        assert.equal(await p.locator('audio').evaluate(a=>a.volume),1);
        await p.keyboard.press('Escape');
        assert.equal(await menu.getAttribute('aria-expanded'),'false');
        await menu.click();
        await p.locator('#kbps').selectOption('20000');
        await action('Reconnect to apply bitrate').click();
        await p.waitForURL(/bitrate=20000/);
        await connected();
        assert.equal(offers[1].bitrate,20000);
        assert.equal(requests.length,2);
        await menu.click();
        const closed = p.waitForEvent('close');
        await action('Disconnect').click().catch(e=>{if(!p.isClosed()) throw e;});
        await closed;
        assert(await open.evaluate(x=>document.activeElement===x));
        assert.deepEqual(errors,[]);
        console.log('Moonlight Web passed at '+width+'px');
    } finally {
        timers.forEach(clearInterval);
        await context.close();
    }
}
(async()=>{
    const browser = await chromium.launch();
    try { for (const [w,h] of [[1440,900],[390,844],[320,720]]) await check(browser,w,h); }
    finally { await browser.close(); }
})().catch(e=>{console.error(e);process.exitCode=1});
