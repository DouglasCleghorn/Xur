(() => {
    const panel = document.getElementById('application-update');
    const os = document.getElementById('os-update');
    const all = document.currentScript.dataset.all;
    let disconnected = false, busy = panel?.dataset.busy === 'true', osBusy = os?.dataset.busy === 'true';
    async function refresh() {
        try {
            if (document.hidden) return;
            const response = await (window.xurFetch ?? window.fetch)('/api/page-state/updates');
            if (!response.ok) return;
            const state = await response.json();
            const appChanged = state.busy != null && (!panel || state.current !== panel.dataset.current ||
                !state.busy && (busy || (state.operation?.id || '') !== (panel.dataset.operation || '')));
            const osChanged = state.osBusy != null && (!os ||
                !state.osBusy && (osBusy || (state.osOperation || '') !== (os.dataset.operation || '')));
            if (disconnected || appChanged || osChanged || (all && state.version && state.version !== all)) {
                if (!document.activeElement?.matches('input,textarea,select')) location.reload();
                return;
            }
            busy ||= state.busy;
            osBusy ||= state.osBusy;
            const progress = panel?.querySelector('[role="status"]');
            if (progress && state.operation) progress.textContent = state.operation.stage + ' · ' + state.operation.message;
        } catch { disconnected = true; }
        finally { setTimeout(refresh, busy || osBusy || all || disconnected ? 3000 : 15000); }
    }
    setTimeout(refresh, 3000);
})();
