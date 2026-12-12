(() => {
    // Blazor owns the live region. Keep mutations on the existing CSRF-protected API.
    window.xurLive?.localTime();
    document.addEventListener('submit', async event => {
        const form = event.target;
        const notice = form.closest('#update-window-notice');
        if (!notice) return;
        event.preventDefault();
        const button = form.querySelector('button');
        if (button.disabled) return;
        const windowId = form.elements.windowId.value;
        button.disabled = true;
        try {
            const response = await (window.xurFetch ?? window.fetch)('/api/updates', {
                method: 'POST', headers: {'Content-Type':'application/json'},
                body: JSON.stringify({action:'skip', windowId})
            });
            if (!response.ok) {
                const result = await response.json().catch(() => ({}));
                throw Error(result.error || 'Could not skip this window. Refresh and retry.');
            }
            if (windowId === form.elements.windowId.value) {
                notice.dataset.skipped = windowId;
                notice.hidden = true;
            }
        } catch (e) {
            if (windowId === form.elements.windowId.value)
                notice.querySelector('[data-update-window-error]').textContent = e.message;
        } finally { button.disabled = false; }
    });
})();
