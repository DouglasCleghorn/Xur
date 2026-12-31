// Blazor owns the controls and their state. Send writes through the same
// session, CSRF, maintenance and invalidation checks as ordinary browser forms.
window.xurUpdateAction = async (path, payload) => {
    const response = await window.xurFetch(path, {
        method: 'POST',
        headers: {'Content-Type': 'application/json'},
        body: JSON.stringify(payload)
    });
    if (response.ok) return null;
    if (response.status === 401) return 'Your session expired. Sign in again.';
    const result = await response.json().catch(() => null);
    return result?.error || 'The server could not accept this change. Refresh the status and try again.';
};
