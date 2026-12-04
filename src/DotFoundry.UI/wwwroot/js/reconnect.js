// Buttons of the reconnect notice (Shell/ReconnectNotice.razor). They live here and not in onclick attributes because the Content
// Security Policy only allows scripts from the application's own files.
document.addEventListener('click', event => {
    const button = event.target instanceof Element ? event.target.closest('[data-reconnect]') : null;
    if (!button) return;
    if (button.dataset.reconnect === 'retry' && window.Blazor) window.Blazor.reconnect();
    else location.reload();
});
