(() => {
    const page = document.getElementById('t3os-screens');
    if (!page) return;
    const get = selector => page.querySelector(selector);
    const wall = get('.wall'), pause = get('#screens-pause');
    const grid = get('#screens-grid'), focus = get('#screens-focus');
    const info = get('.info'), hint = get('.hint'), clock = get('.clock'), notice = get('.notice');
    const token = get('[name=__RequestVerificationToken]').value;
    const limit = Number(page.dataset.limit);
    const tiles = new Map();
    let selected = 99, focused = false, paused = false, hidden = document.hidden;
    let timer, pending, offset = 0, samples = [];

    function layout(show, display = selected, move = false) {
        focused = show && tiles.has(display);
        selected = display;
        wall.classList.toggle('focus', focused);
        grid.setAttribute('aria-pressed', String(!focused));
        focus.setAttribute('aria-pressed', String(focused));
        focus.disabled = !tiles.size;
        for (const tile of tiles.values()) {
            const big = focused && tile.display === selected;
            tile.button.classList.toggle('big', big);
            tile.button.setAttribute('aria-label', (big ? 'Return to grid from ' : 'Enlarge ') +
                tile.name + ', display ' + tile.display);
            tile.button.querySelector('path').setAttribute('d', big
                ? 'M3 9h6V3m6 0v6h6m0 6h-6v6m-6 0v-6H3'
                : 'M3 9V3h6m6 0h6v6m0 6v6h-6m-6 0H3v-6');
        }
        hint.textContent = !tiles.size ? '' : focused ? '← → Switch screens · Esc Grid' : 'Select a screen to enlarge';
        if (move) {
            const target = tiles.get(display)?.button ?? grid;
            target.focus({preventScroll: true});
            target.scrollIntoView({block: 'nearest'});
        }
    }

    grid.onclick = () => layout(false);
    focus.onclick = () => layout(true);
    document.addEventListener('keydown', event => {
        if (!focused || event.altKey || event.ctrlKey || event.metaKey) return;
        if (event.key === 'Escape') {
            event.preventDefault();
            layout(false, selected, true);
        } else if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
            event.preventDefault();
            const ids = [...tiles.keys()];
            const step = event.key === 'ArrowLeft' ? -1 : 1;
            layout(true, ids[(ids.indexOf(selected) + step + ids.length) % ids.length], true);
        }
    });

    function clear(tile, message) {
        if (tile.version) tile.canvas.width = tile.canvas.height = 1;
        tile.version = null;
        tile.placeholder.textContent = message;
        tile.placeholder.hidden = false;
        tile.button.classList.remove('live');
        tile.button.classList.toggle('unavailable', message === 'Preview unavailable');
    }

    function reconcile(screens) {
        const ids = screens.map(screen => screen.display);
        let changed = false, restore = false;
        for (const [id, tile] of tiles) {
            if (ids.includes(id)) continue;
            restore ||= document.activeElement === tile.button;
            tile.button.remove();
            tiles.delete(id);
            changed = true;
        }
        for (const {display, name} of screens) {
            let tile = tiles.get(display);
            if (!tile) {
                const button = get('template').content.firstElementChild.cloneNode(true);
                button.querySelector('.id').textContent = ':' + display;
                button.onclick = () => layout(!(focused && selected === display), display, true);
                tile = {display, button, canvas: button.querySelector('canvas'),
                    placeholder: button.querySelector('.placeholder'), version: null};
                tiles.set(display, tile);
                wall.insertBefore(button, wall.children[ids.indexOf(display)] ?? null);
            }
            if (tile.name !== name) {
                tile.name = name;
                tile.button.querySelector('.who').textContent = name;
                clear(tile, 'Connecting…');
                changed = true;
            }
        }
        if (changed) {
            // Keep keyboard order in sync when a lower-numbered display is reused.
            for (const id of ids) {
                const tile = tiles.get(id);
                tiles.delete(id);
                tiles.set(id, tile);
            }
            wall.style.setProperty('--thumbnails', Math.max(1, tiles.size - 1));
            if (!tiles.has(selected)) selected = 99;
            layout(focused, selected, restore);
        }
        const count = screens.length - 1;
        const summary = '1 main desktop · ' + count + (count === 1 ? ' agent' : ' agents');
        if (info.textContent !== summary) info.textContent = summary;
    }

    function selection() {
        if (!tiles.size) return {visible: {99: null}, focus: null};
        const shown = [];
        for (const tile of tiles.values()) {
            const rect = tile.button.getBoundingClientRect();
            if (rect.bottom > 0 && rect.top < innerHeight) shown.push(tile);
            else if (tile.version) clear(tile, 'Connecting…');
        }
        const visible = {};
        const active = (focused || tiles.size === 1) && shown.find(tile => tile.display === selected);
        if (active) visible[selected] = active.version;
        // Very large viewports can fit more thumbnails than one bounded batch.
        const rest = shown.filter(tile => tile !== active);
        const count = Math.min(rest.length, limit - (active ? 1 : 0));
        for (let i = 0; i < count; i++) {
            const tile = rest[(offset + i) % rest.length];
            visible[tile.display] = tile.version;
        }
        offset = rest.length ? (offset + count) % rest.length : 0;
        return {visible, focus: active ? selected : null};
    }

    async function paint(screen, request) {
        const tile = tiles.get(screen.display);
        if (!screen.version) return clear(tile, 'Preview unavailable');
        if (tile.version === screen.version) return;
        if (!screen.image) return clear(tile, 'Connecting…');
        let image;
        try {
            const bytes = Uint8Array.fromBase64 ? Uint8Array.fromBase64(screen.image) :
                Uint8Array.from(atob(screen.image), char => char.charCodeAt(0));
            image = await createImageBitmap(new Blob([bytes], {type: 'image/jpeg'}));
            if (pending !== request) return;
            const canvas = tile.canvas;
            if (canvas.width !== image.width) canvas.width = image.width;
            if (canvas.height !== image.height) canvas.height = image.height;
            canvas.getContext('2d', {alpha: false}).drawImage(image, 0, 0);
            tile.version = screen.version;
            tile.placeholder.hidden = true;
            tile.button.classList.remove('unavailable');
            tile.button.classList.add('live');
        } catch {
            if (pending === request) clear(tile, 'Preview unavailable');
        } finally { image?.close(); }
    }

    function reset() {
        wall.replaceChildren();
        tiles.clear();
        samples = [];
        layout(false, 99);
        info.textContent = 'Connecting to t3os…';
        clock.textContent = '';
    }

    async function poll() {
        if (paused || hidden || pending) return;
        const request = pending = new AbortController();
        const timeout = setTimeout(() => request.abort(), 7000);
        const start = performance.now(), query = selection();
        let delay = 250;
        try {
            const response = await (window.xurFetch ?? window.fetch)('/api/t3os/screens', {
                method: 'POST', cache: 'no-store', credentials: 'same-origin', redirect: 'error',
                headers: {'Content-Type': 'application/json', RequestVerificationToken: token},
                body: JSON.stringify(query), signal: request.signal
            });
            const data = await response.json().catch(() => null);
            if (pending !== request) return;
            if (!response.ok || !Array.isArray(data) || data[0]?.display !== 99) {
                reset();
                const signIn = [400, 401, 403].includes(response.status);
                notice.textContent = signIn ? 'Refresh this page to sign in again.' :
                    data?.error || 'Could not load screens. Retrying…';
                notice.hidden = false;
                delay = signIn ? 0 : 2500;
                return;
            }
            notice.hidden = true;
            reconcile(data);
            await Promise.all(data.filter(screen => Object.hasOwn(query.visible, screen.display))
                .map(screen => paint(screen, request)));
            if (pending !== request) return;
            samples = samples.filter(t => start - t < 4000);
            samples.push(start);
            const elapsed = start - samples[0];
            const rate = elapsed >= 950 ? Math.round((samples.length - 1) * 1000 / elapsed) : 0;
            clock.textContent = new Date().toLocaleTimeString() + (rate ? ' · ' + rate + ' fps' : '');
        } catch {
            if (pending !== request) return;
            reset();
            notice.textContent = 'Lost contact with t3os. Retrying…';
            notice.hidden = false;
            delay = 2500;
        } finally {
            clearTimeout(timeout);
            if (pending === request) {
                pending = null;
                if (delay) timer = setTimeout(poll, Math.max(0, delay - (performance.now() - start)));
            }
        }
    }

    function refresh() {
        clearTimeout(timer);
        pending?.abort();
        pending = null;
        samples = [];
        if (hidden) {
            for (const tile of tiles.values()) clear(tile, paused ? 'Paused' : 'Connecting…');
        }
        clock.textContent = paused ? 'Paused' : '';
        if (!paused && !hidden) poll();
    }

    pause.onclick = () => {
        paused = !paused;
        page.classList.toggle('paused', paused);
        pause.querySelector('span').textContent = (paused ? 'Resume' : 'Pause') + ' previews';
        pause.querySelector('path').setAttribute('d', paused ? 'M6 4l13 8-13 8Z' : 'M8 5v14M16 5v14');
        refresh();
    };
    document.addEventListener('visibilitychange', () => { hidden = document.hidden; refresh(); });
    window.addEventListener('pagehide', () => { hidden = true; refresh(); });
    window.addEventListener('pageshow', event => { if (event.persisted) { hidden = document.hidden; refresh(); } });
    poll();
})();
