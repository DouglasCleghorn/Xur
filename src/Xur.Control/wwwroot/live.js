(() => {
    const listeners = new Map();
    let panel, queued = false, reloadPending = false;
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
        attach(reference) { panel = reference; sync(); },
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
            group.add(receive);
            sync();
            return () => {
                if (group.delete(receive) && !group.size) { listeners.delete(topic); sync(); }
            };
        },
        push(topic, data, failed, delta) {
            for (const receive of [...listeners.get(topic) ?? []])
                Promise.resolve().then(() => receive(data, failed, delta)).catch(console.error);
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
    document.addEventListener('visibilitychange', sync);
    document.addEventListener('DOMContentLoaded', () => {
        if (!document.querySelector('[data-xur-live]')) return;
        const token = document.querySelector('meta[name=xur-csrf]').content;
        Blazor.start({circuit: {configureSignalR: builder => builder.withUrl('/_blazor', {
            headers: {RequestVerificationToken: token}
        })}});
    });
})();
