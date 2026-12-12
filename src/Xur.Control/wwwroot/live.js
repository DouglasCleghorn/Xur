(() => {
    const listeners = new Map(), latest = new Map();
    let panel, queued = false, reloadPending = false;
    function deliver(topic, listener, frame) {
        Promise.resolve().then(() => {
            if (listeners.get(topic)?.has(listener)) return listener(...frame);
        }).catch(console.error);
    }
    function sync() {
        if (!panel || queued) return;
        queued = true;
        queueMicrotask(() => {
            queued = false;
            const topics = document.hidden ? [] : ['notice', ...listeners.keys()];
            panel.invokeMethodAsync('Subscribe', topics).catch(() => { /* Circuit reconnect resumes subscriptions. */ });
        });
    }
    window.xurLive = {
        attach(reference) { latest.clear(); panel = reference; sync(); },
        reloadWhenIdle(blocked = () => false) {
            // The server only sends changed snapshots. Remember a completed
            // operation even if a user is editing when its last frame arrives.
            if (reloadPending) return;
            reloadPending = true;
            const ready = () => !blocked() && !document.activeElement?.matches('input,textarea,select');
            if (ready()) { location.reload(); return; }
            const events = new AbortController();
            const check = () => {
                if (events.signal.aborted || !ready()) return;
                changes.disconnect();
                events.abort();
                location.reload();
            };
            const changes = new MutationObserver(check);
            changes.observe(document.body, {subtree:true, attributeFilter:['data-moving','data-editing','open','aria-pressed','hidden']});
            for (const type of ['focusout','input','click'])
                document.addEventListener(type, () => requestAnimationFrame(check), {signal:events.signal});
        },
        watch(topic, receive) {
            if (!listeners.has(topic)) listeners.set(topic, new Set());
            const group = listeners.get(topic);
            const listener = (...args) => receive(...args);
            group.add(listener);
            if (latest.has(topic)) deliver(topic, listener, latest.get(topic));
            sync();
            return () => {
                if (group.delete(listener) && !group.size) {
                    listeners.delete(topic);
                    latest.delete(topic);
                    sync();
                }
            };
        },
        push(topic, data, failed, delta) {
            const group = listeners.get(topic);
            if (!group) return;
            const frame = [data, failed, delta];
            if (delta) latest.delete(topic);
            else latest.set(topic, frame);
            for (const listener of group) deliver(topic, listener, frame);
        },
        localTime() {
            const notice = document.querySelector('#update-window-notice');
            if (!notice) return;
            const time = notice.querySelector('time');
            if (time && notice.dataset.skipped !== notice.querySelector('form').elements.windowId.value)
                notice.hidden = false;
            if (time) time.textContent = new Date(time.dateTime).toLocaleString() + ' (your local time)';
        }
    };
    document.addEventListener('visibilitychange', () => {
        if (document.hidden) latest.clear();
        sync();
    });
    document.addEventListener('DOMContentLoaded', () => {
        if (!document.querySelector('[data-xur-live]')) return;
        const token = document.querySelector('meta[name=xur-csrf]').content;
        const banner = document.getElementById('components-reconnect-modal');
        // For planned restarts Blazor sends the browser a protected checkpoint.
        // Wait for the new process, then resume without replacing the page.
        async function recover(paused) {
            try {
                const response = await fetch('/_blazor/initializers', {cache:'no-store', signal:AbortSignal.timeout(5000)});
                if (response.status === 401 || response.status === 403) return location.replace('/login');
                if (response.ok) {
                    if (paused) {
                        try { if (await Blazor.resumeCircuit()) return; }
                        catch {
                            // The process might have stopped again during the
                            // handshake. Recheck availability before reloading.
                            setTimeout(() => recover(false), 1000);
                            return;
                        }
                    }
                    banner.textContent = 'Xur is back. This page will refresh when you finish editing.';
                    window.xurLive.reloadWhenIdle();
                    return;
                }
            } catch { /* The manager may still be restarting. */ }
            setTimeout(() => recover(paused), 5000);
        }
        banner.addEventListener('components-reconnect-state-changed', ({detail:{state}}) => {
            banner.hidden = state === 'hide';
            if (state === 'paused') setTimeout(() => recover(true), 1000);
            else if (['failed','rejected','resume-failed'].includes(state)) recover(false);
        });
        Blazor.start({circuit: {reconnectionOptions:{maxRetries:3, retryIntervalMilliseconds:1000},
            configureSignalR: builder => builder.withUrl('/_blazor', {
            headers: {RequestVerificationToken: token}
        })}}).catch(() => {
            // A permanent startup error must not cause an automatic reload loop.
            banner.hidden = false;
            banner.textContent = 'Live updates could not start. Refresh this page to reconnect.';
        });
    });
})();
