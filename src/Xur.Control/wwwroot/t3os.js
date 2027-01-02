(() => {
    const page = document.getElementById('t3os');
    if (!page) return;
    const field = id => document.getElementById('t3os-' + id);
    const pairButton = page.querySelector('[data-action="pair"]');
    const buttons = [...page.querySelectorAll('button[data-action]')];
    const token = page.querySelector('[name=__RequestVerificationToken]').value;
    let timer, expiry, sending = false, sequence = 0;
    const tunnel = field('tunnel');
    tunnel.textContent = 'ssh -N -L 5999:127.0.0.1:5999 -p ' + tunnel.dataset.port + ' ubuntu@' + location.hostname;
    const server = new URL('/', location.origin);
    server.protocol = 'http:';
    server.port = page.dataset.port;
    field('direct').href = server.href;
    field('provider').href = new URL('/settings/providers?instanceId=xur_opencode', server).href;

    async function request(action) {
        const response = await (window.xurFetch ?? window.fetch)('/api/t3os/' + action, action === 'status'
            ? {cache: 'no-store'}
            : {method: 'POST', headers: {'RequestVerificationToken': token, 'Content-Type': 'application/json'}, body: '{}'});
        const data = await response.json();
        if (!response.ok) throw Error(data.error || 't3os is unavailable.');
        return data;
    }

    function message(id, text) {
        const node = field(id);
        // Avoid announcing the same live-region text on every status poll.
        if (node.textContent !== (text || '')) node.textContent = text || '';
        node.hidden = !text;
    }

    function forget() {
        clearTimeout(expiry);
        const focus = field('link').contains(document.activeElement);
        field('url').value = '';
        field('open').removeAttribute('href');
        field('link').hidden = true;
        if (focus) pairButton.focus();
    }

    function pair(data) {
        forget();
        const expires = new Date(data.expiresAt);
        const url = new URL('/pair', server);
        url.hash = 'token=' + encodeURIComponent(data.credential);
        field('open').href = field('url').value = url.href;
        field('expiry').textContent = 'Expires at ' + expires.toLocaleTimeString([], {hour: 'numeric', minute: '2-digit'});
        field('copy').textContent = 'Copy link';
        field('link').hidden = false;
        field('url').focus();
        field('url').select();
        expiry = setTimeout(forget, Math.max(0, expires - Date.now()));
    }

    function renderModels(connected, data) {
        const state = data?.status?.state;
        const models = data?.models ?? [];
        const ready = connected && state === 'Succeeded';
        const count = models.length;
        const names = {Revoked: 'Key revoked', Failed: 'Sync failed', Missing: 'Setup needed'};
        field('models').hidden = !connected;
        message('model-count', ready ? (count === 1 ? '1 running model' : count + ' running models')
            : names[state] ?? 'Checking models…');
        message('model-status', !ready ? (state === 'Stopped' ? 'Checking models…' : data?.status?.message)
            : count ? 'Choose OpenCode · Xur in T3 Code. This list updates automatically as models start and stop.'
            : 'Load a profile with a language model or use a model shared by a linked server.');
        field('model-install').hidden = state !== 'Missing';
        field('provider').hidden = !ready || !count;
        const list = field('model-list');
        list.hidden = !ready || !count;
        list.replaceChildren(...(ready ? models : []).map(model => {
            const item = document.createElement('li');
            item.textContent = model.name + (model.contextTokens ? ' · ' + model.contextTokens.toLocaleString() + ' tokens' : '');
            return item;
        }));
    }

    function render(s) {
        const installed = Boolean(s.installed);
        const connected = s.running && s.enabled;
        const state = connected ? 'Running' : s.enabled ? (s.error ? 'Unavailable' : 'Starting')
            : installed ? 'Stopped' : 'Not installed';
        page.dataset.state = s.operation ? 'busy' : state.toLowerCase();
        message('state', s.operation ? 'Working' : state);
        field('operation').hidden = !s.operation;
        message('step', s.operation);
        field('access').hidden = field('updates').hidden = false;
        field('system').textContent = !installed ? 'Set up your agent computer' : 'Connect to T3 Code';
        field('intro').textContent = !installed
            ? 'Each agent gets an Ubuntu desktop with T3 Code, Codex, Claude Code, OpenCode and Chrome. Your projects and sign-ins stay in t3os.'
            : connected ? 'Use a one-time link to pair a phone or computer. It expires in five minutes.'
            : s.operation || s.enabled ? 'You can pair a device when T3 Code is ready.'
            : 'Start t3os to open T3 Code or pair a device. Your projects and sign-ins are saved.';
        field('direct').hidden = !connected;
        field('screens-link').hidden = !connected || !!s.operation;
        field('setup').hidden = installed;
        field('desktop').hidden = !installed;
        field('ssh-note').hidden = connected;
        renderModels(connected, s.openCode);
        message('boot', installed && (s.enabled ? 'Starts automatically with Xur' : 'Automatic startup is off'));
        message('error', s.error);
        message('warning', s.missing.length &&
            'Some tools need attention. Check /var/log/xur-t3os-install.log in t3os for ' + s.missing.join(', ') + '.');

        const matched = installed && s.latest === s.installed;
        field('versions').hidden = !installed && !s.latest;
        field('current').hidden = !installed;
        field('installed').textContent = s.installed || '';
        field('track').hidden = !s.updateAvailable;
        field('next').hidden = matched || !s.latest;
        field('next').toggleAttribute('data-upgrade', s.updateAvailable);
        field('latest').textContent = s.latest || '';
        field('latest-label').textContent = s.updateAvailable ? 'Available' : 'Latest release';
        field('match').hidden = !matched;
        field('checked').textContent = s.checked ? 'Last checked ' + new Date(s.checked).toLocaleString(undefined,
            {month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit'}) : 'No checks yet';
        field('update-info').textContent = s.updateAvailable
            ? 'Updating stops t3os while Xur tests a second copy on the system drive.'
            : installed ? 'You can update t3os separately from Xur.'
            : 'Install the latest release from GitHub. Future t3os updates are separate from Xur.';

        const visible = {check: true, install: !installed, update: s.updateAvailable, start: installed && !s.enabled,
            stop: s.enabled, restart: s.enabled, pair: connected, refresh: connected,
            reconnect: connected && s.openCode?.status?.state === 'Revoked' && s.openCode.models.length > 0};
        for (const button of buttons) {
            button.hidden = !visible[button.dataset.action];
            button.disabled = sending || !!s.operation;
            if (button.dataset.action === 'update') button.textContent = 'Update to ' + s.latest;
        }
        if (!connected) forget();
    }

    async function refresh() {
        const current = ++sequence;
        clearTimeout(timer);
        let delay = 15000;
        try {
            const status = await request('status');
            if (current !== sequence) return;
            render(status);
            if (status.operation) delay = 2500;
        } catch (e) {
            if (current !== sequence) return;
            message('error', 'Could not refresh t3os status. Retrying…');
            field('screens-link').hidden = true;
            buttons.forEach(button => button.disabled = true);
        }
        timer = setTimeout(refresh, delay);
    }

    async function approve(button) {
        const dialog = field('confirm');
        const action = button.dataset.action;
        const label = button.textContent.trim();
        const version = field('latest').textContent;
        const state = page.dataset.state;
        field('confirm-title').textContent = action === 'update' ? 'Update t3os to ' + version + '?' : label + ' t3os?';
        field('confirm-body').textContent = ({
            restart: 'Restarting closes agent sessions and desktop apps. Save your work before continuing.',
            stop: 'Stopping closes agent sessions and desktop apps. Automatic startup stays off until you start t3os again.',
            update: (state === 'stopped' ? 't3os will stay stopped. ' : 'This closes agent sessions and desktop apps. ') +
                'Xur tests a second copy before switching. If the test fails, it keeps the installed version.'
        })[action];
        field('accept').textContent = label;
        field('accept').classList.toggle('danger', action === 'stop');
        dialog.returnValue = 'cancel';
        dialog.showModal();
        await new Promise(resolve => dialog.addEventListener('close', resolve, {once: true}));
        button.focus();
        // Polling can change the release or start a stopped guest while the dialog is open.
        return dialog.returnValue === 'continue' && !button.disabled && !button.hidden &&
            (action !== 'update' || (version === field('latest').textContent && state === page.dataset.state));
    }

    for (const button of buttons) button.addEventListener('click', async () => {
        const action = button.dataset.action;
        if (sending || (['update', 'stop', 'restart'].includes(action) && !await approve(button))) return;
        sending = true;
        sequence++;
        clearTimeout(timer);
        buttons.forEach(b => b.disabled = true);
        let error;
        try {
            const result = await request(action);
            if (action === 'pair') pair(result);
            else if (['stop', 'restart', 'update'].includes(action)) forget();
        } catch (e) { error = e.message; }
        finally {
            sending = false;
            await refresh();
            if (error) message('error', error);
        }
    });
    field('hide').addEventListener('click', forget);

    function copy(name, source) {
        const button = field(name), target = field(source);
        const label = button.textContent;
        let reset;
        button.addEventListener('click', async () => {
            try {
                await navigator.clipboard.writeText(target.value || target.textContent);
                button.textContent = 'Copied';
                clearTimeout(reset);
                reset = setTimeout(() => button.textContent = label, 2000);
            } catch {
                if (target.select) target.select();
                else window.getSelection().selectAllChildren(target);
            }
        });
    }
    copy('copy', 'url');
    copy('copy-tunnel', 'tunnel');
    window.addEventListener('pagehide', forget);
    refresh();
})();
