// Botones del aviso de reconexión (App.razor). Van aquí y no en atributos onclick porque la política de seguridad de
// contenido (03/12/2026, auditoría S-09) solo deja ejecutar scripts de archivos de la propia aplicación.
document.addEventListener('click', event => {
    const button = event.target instanceof Element ? event.target.closest('[data-reconnect]') : null;
    if (!button) return;
    if (button.dataset.reconnect === 'retry' && window.Blazor) window.Blazor.reconnect();
    else location.reload();
});
