(() => {
    const notice = document.getElementById('update-window-notice');
    if (!notice) return;
    const request = window.xurFetch ?? window.fetch;
    let timer, refreshing = false, submitting = false;
    function bind() {
        const form = notice.querySelector('form');
        const time = notice.querySelector('time');
        if (time) time.textContent = new Date(time.dateTime).toLocaleString() + ' (your local time)';
        form.addEventListener('submit', async event => {
            event.preventDefault();
            if (submitting) return;
            submitting = true;
            const button = form.querySelector('button');
            const message = notice.querySelector('[data-update-window-message]');
            button.disabled = true;
            try {
                const response = await request('/api/updates', {
                    method: 'POST', headers: {'Content-Type':'application/json'},
                    body: JSON.stringify({action:'skip', windowId:form.elements.windowId.value})
                });
                if (response.ok) {
                    notice.hidden = true;
                    form.elements.windowId.value = '';
                } else {
                    const result = await response.json().catch(() => ({}));
                    message.textContent = result.error || 'Could not skip this window. Refresh and retry.';
                }
            } catch { message.textContent = 'Connection interrupted. Refresh status before retrying.'; }
            finally { submitting = false; button.disabled = false; schedule(); }
        });
    }
    function schedule() {
        clearTimeout(timer);
        if (!document.hidden) timer = setTimeout(refresh, notice.hidden && notice.dataset.ready === 'true' ? 30000 : 5000);
    }
    async function refresh() {
        if (document.hidden || refreshing || submitting) return;
        refreshing = true;
        const shown = () => notice.querySelector('form').elements.windowId.value;
        const previous = shown();
        try {
            const response = await request('/updates/notice?shown=' + encodeURIComponent(previous), {cache:'no-store'});
            if (!response.ok) return;
            if (response.status === 204) { notice.dataset.ready = 'true'; return; }
            const html = await response.text();
            // A skip can finish while this older fragment is in flight.
            if (submitting || previous !== shown()) return;
            const next = new DOMParser().parseFromString(html, 'text/html').getElementById('update-window-notice');
            if (!next) return;
            // Keep the live region mounted when announcing a new window.
            notice.hidden = next.hidden;
            notice.dataset.ready = next.dataset.ready;
            notice.replaceChildren(...next.childNodes);
            bind();
        } catch { /* Keep the last rendered notice during an outage. */ }
        finally { refreshing = false; schedule(); }
    }
    bind();
    schedule();
    document.addEventListener('visibilitychange', () => {
        clearTimeout(timer);
        if (!document.hidden) refresh();
    });
})();
