(() => {
    const panel = document.getElementById('application-update');
    const os = document.getElementById('os-update');
    const all = document.currentScript.dataset.all;
    let disconnected = false, busy = panel?.dataset.busy === 'true', osBusy = os?.dataset.busy === 'true';
    window.xurLive?.watch('updates', (state, failed) => {
        if (failed) { disconnected = true; return; }
        const appChanged = state.busy != null && (!panel || state.current !== panel.dataset.current ||
            !state.busy && (busy || (state.operation?.id || '') !== (panel.dataset.operation || '')));
        const osChanged = state.osBusy != null && (!os ||
            !state.osBusy && (osBusy || (state.osOperation || '') !== (os.dataset.operation || '')));
        if (disconnected || appChanged || osChanged || (all && state.version && state.version !== all)) {
            window.xurLive.reloadWhenIdle();
            return;
        }
        busy ||= state.busy;
        osBusy ||= state.osBusy;
        const progress = panel?.querySelector('[role="status"]');
        if (progress && state.operation) progress.textContent = state.operation.stage + ' · ' + state.operation.message;
    });
})();
