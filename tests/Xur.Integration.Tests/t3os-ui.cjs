const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');

const markup = fs.readFileSync('src/Xur.Control/Components/Pages/T3Os.razor', 'utf8');
const fields = new Map();
function element(id) {
    if (!fields.has(id)) fields.set(id, {
        dataset: {}, hidden: false, disabled: false, value: '', textContent: '',
        addEventListener(name, fn) { this[name] = fn; },
        replaceChildren(...children) { this.children = children; },
        focus() { document.activeElement = this; },
        toggleAttribute(attr, enabled) { this[attr] = enabled; },
        removeAttribute(attr) { delete this[attr]; }
    });
    return fields.get(id);
}
const document = {
    activeElement: null,
    createElement(tag) { return {tag}; },
    getElementById(id) { return markup.includes('id="' + id + '"') ? element(id) : null; }
};
const page = element('t3os');
const field = id => element('t3os-' + id);
const actions = [...markup.matchAll(/data-action="(\w+)"/g)].map(match => match[1]);
page.dataset.port = '3774';
field('tunnel').dataset.port = '2223';
field('url').select = () => { field('url').selected = true; };
field('link').contains = node => ['url', 'hide', 'open', 'copy'].some(id => field(id) === node);
field('copy').textContent = 'Copy link';
field('copy-tunnel').textContent = 'Copy command';
const dialog = field('confirm');
dialog.showModal = () => { dialog.open = true; };
field('accept').classList = {toggle(name, enabled) { this[name] = enabled; }};
function dismiss(value) {
    assert(dialog.open);
    if (value) dialog.returnValue = value;
    dialog.open = false;
    dialog.close();
}
page.querySelector = selector => selector === '[data-action="pair"]' ? element('pair') : {value: 'test-csrf'};
page.querySelectorAll = () => actions.map(action => {
    const button = element(action);
    button.dataset.action = action;
    button.textContent = action[0].toUpperCase() + action.slice(1);
    return button;
});
const window = {addEventListener(event, handler) { this[event] = handler; }};
let status = {missing: [], enabled: false, running: false, updateAvailable: false};
let timer, expiry, clipboard, resetCopy;
const requests = [];
window.xurFetch = async (path, options) => {
    const action = path.slice('/api/t3os/'.length);
    assert.equal(path, '/api/t3os/' + action);
    if (action === 'status') return {ok: true, json: async () => status};
    assert.equal(options.method, 'POST');
    assert.equal(options.headers.RequestVerificationToken, 'test-csrf');
    requests.push(action);
    if (action === 'pair') return {ok: true, json: async () => ({
        credential: 'test+#', expiresAt: new Date(Date.now() + 300000).toISOString()
    })};
    if (action === 'refresh' || action === 'reconnect') {
        assert.equal(options.body, '{}');
        status.openCode.status = {state: 'Succeeded'};
        return {ok: true, json: async () => status.openCode};
    }
    if (action === 'check') status = {...status, latest: '2.0.0', updateAvailable: true};
    else status = {...status, operation: action + ' in progress'};
    return {ok: true, json: async () => status};
};
const context = {
    window, document, location: new URL('https://host.test:8443/t3os'), URL,
    navigator: {clipboard: {async writeText(text) { clipboard = text; }}},
    clearTimeout() {},
    setTimeout(callback, delay) {
        if (delay > 60000) expiry = callback;
        else if (delay === 2000) resetCopy = callback;
        else timer = callback;
    }
};
(async () => {
    vm.runInNewContext(fs.readFileSync('src/Xur.Control/wwwroot/t3os.js', 'utf8'), context);
    await new Promise(resolve => setImmediate(resolve));
    assert(!element('install').hidden && element('pair').hidden);
    assert(!field('setup').hidden && field('desktop').hidden && field('direct').hidden);
    assert.equal(field('state').textContent, 'Not installed');
    assert(field('models').hidden && element('refresh').hidden && element('reconnect').hidden);
    assert(field('screens-link').hidden);
    assert(field('versions').hidden);
    await element('install').click();
    assert(element('install').disabled && !field('operation').hidden);
    assert.equal(field('step').textContent, status.operation);
    status = {installed: '1.0.0', latest: '1.0.0', enabled: true, running: true, updateAvailable: false, missing: []};
    await timer();
    assert(field('setup').hidden && !field('desktop').hidden && !field('direct').hidden);
    assert(!field('match').hidden && field('next').hidden && field('operation').hidden);
    assert.equal(field('state').textContent, 'Running');
    assert(!field('screens-link').hidden);
    assert(element('install').hidden && !element('pair').hidden);
    await element('pair').click();
    assert.equal(field('url').value, 'http://host.test:3774/pair#token=test%2B%23');
    assert.equal(field('open').href, field('url').value);
    assert.equal(field('direct').href, 'http://host.test:3774/');
    assert.equal(document.activeElement, field('url'));
    assert(field('url').selected);
    await field('copy').click();
    assert.equal(clipboard, field('url').value);
    assert.equal(field('copy').textContent, 'Copied');
    resetCopy();
    assert.equal(field('copy').textContent, 'Copy link');
    assert(field('tunnel').textContent.includes('-p 2223 ubuntu@host.test'));
    await field('copy-tunnel').click();
    assert.equal(clipboard, field('tunnel').textContent);
    await element('check').click();
    assert(!element('update').hidden && !field('link').hidden);
    assert(!field('track').hidden && field('next')['data-upgrade'] && field('match').hidden);
    assert.equal(element('update').textContent, 'Update to 2.0.0');
    status.openCode = {status: {state: 'Succeeded'}, models: []};
    await timer();
    assert(!field('models').hidden && field('provider').hidden && element('reconnect').hidden);
    assert.match(field('model-status').textContent, /Load a profile/);
    status.openCode.models = [{name: 'Qwen <local>', contextTokens: 32768}, {name: 'Code · lab'}];
    await element('refresh').click();
    assert.equal(field('model-count').textContent, '2 running models');
    assert.equal(field('model-list').children[0].textContent, 'Qwen <local> · ' + (32768).toLocaleString() + ' tokens');
    assert.equal(field('model-list').children[1].textContent, 'Code · lab');
    assert.equal(field('provider').href, 'http://host.test:3774/settings/providers?instanceId=xur_opencode');
    assert(!field('provider').hidden && !field('link').hidden);
    status.openCode.status = {state: 'Missing', message: 'OpenCode is missing in t3os.'};
    await timer();
    assert(!field('model-install').hidden && field('provider').hidden && field('model-list').hidden);
    status.openCode.status = {state: 'Revoked', message: 'Key revoked.'};
    await timer();
    assert(!element('reconnect').hidden && field('provider').hidden && field('model-install').hidden);
    await element('reconnect').click();
    assert(element('reconnect').hidden && !field('provider').hidden && !field('link').hidden);
    expiry();
    assert(field('link').hidden && !field('url').value && !field('open').href);
    assert.equal(document.activeElement, element('pair'));

    let pending = element('update').click();
    assert.equal(field('confirm-title').textContent, 'Update t3os to 2.0.0?');
    assert.equal(field('accept').textContent, 'Update to 2.0.0');
    dismiss(); // Escape leaves the dialog's default return value in place.
    await pending;
    assert.equal(document.activeElement, element('update'));
    pending = element('update').click();
    status.latest = '2.1.0';
    await timer();
    dismiss('continue');
    await pending;
    assert.deepEqual(requests, ['install', 'pair', 'check', 'refresh', 'reconnect']);
    pending = element('update').click();
    assert.equal(field('confirm-title').textContent, 'Update t3os to 2.1.0?');
    dismiss('continue');
    await pending;
    assert.equal(requests.at(-1), 'update');
    assert(element('update').disabled && element('stop').disabled);
    status = {...status, operation: null, error: 'Failed to boot the new release.'};
    await timer();
    assert.equal(field('error').textContent, status.error);
    assert(!element('update').disabled && field('installed').textContent === '1.0.0');
    await element('pair').click();
    field('hide').focus();
    field('hide').click();
    assert(field('link').hidden && !field('url').value && !field('open').href);
    assert.equal(document.activeElement, element('pair'));
    pending = element('restart').click();
    assert.equal(field('confirm-title').textContent, 'Restart t3os?');
    dismiss('cancel');
    await pending;
    assert.equal(requests.at(-1), 'pair');
    pending = element('stop').click();
    assert(field('accept').classList.danger);
    dismiss('continue');
    await pending;
    assert.equal(requests.at(-1), 'stop');
    status = {...status, operation: null, enabled: false, running: false, error: null};
    await timer();
    assert(!element('start').hidden && element('pair').hidden && field('direct').hidden);
    assert.equal(field('state').textContent, 'Stopped');
    assert(field('models').hidden && element('refresh').hidden && field('provider').hidden);
    assert(field('screens-link').hidden);
    pending = element('update').click();
    assert.match(field('confirm-body').textContent, /stay stopped/);
    assert(!field('accept').classList.danger);
    status.enabled = status.running = true;
    await timer();
    dismiss('continue');
    await pending;
    assert.equal(requests.at(-1), 'stop', 'A changed guest state needs a fresh decision');
    console.log('t3os UI passed setup, pairing, OpenCode, clipboard, expiry, confirmation, recovery and power checks.');
})().catch(error => { console.error(error); process.exitCode = 1; });
