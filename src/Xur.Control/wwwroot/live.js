(() => {
    const listeners = new Map();
    let panel, queued = false;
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
        reloadWhenIdle() {
            if (document.activeElement?.matches('input,textarea,select'))
                document.activeElement.addEventListener('blur', () => requestAnimationFrame(() => this.reloadWhenIdle()), {once:true});
            else location.reload();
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
