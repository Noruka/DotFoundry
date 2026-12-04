// Remiendo sobre el script de Z.Blazor.Diagrams 3.0.4.1 (se carga justo después de él).
// Sus observadores de tamaño llaman a .NET («OnResize») sin recoger el error de la llamada. Si el nodo o el lienzo
// se quitan justo después de aparecer (se cierra la capa con el diagrama nada más abrirla) o ya están fuera del DOM,
// la referencia .NET está liberada cuando llega el aviso y el navegador enseña un error de promesa sin manejar
// («There is no tracked object with id …»). Aquí se descartan los avisos de elementos ya quitados y de tamaño 0 (el
// servidor los ignora de todos modos) y se recoge el rechazo de la llamada, que no tiene consecuencias.
(function () {
    const diagrams = window.ZBlazorDiagrams;
    if (!diagrams || !diagrams.ro || !diagrams.mo) return;
    const ignore = () => { };

    diagrams.ro.disconnect();
    diagrams.ro = new ResizeObserver(entries => {
        for (const entry of entries) {
            if (!entry.target.isConnected) continue;
            const rect = entry.target.getBoundingClientRect();
            if (rect.width === 0 && rect.height === 0) continue;
            const attribute = Array.from(entry.target.attributes).find(a => a.name.startsWith('_bl'));
            const tracked = attribute && diagrams.tracked[attribute.name.substring(4)];
            if (tracked) tracked.ref.invokeMethodAsync('OnResize', rect).catch(ignore);
        }
    });

    diagrams.mo.disconnect();
    diagrams.mo = new MutationObserver(() => {
        for (const id in diagrams.canvases) {
            const canvas = diagrams.canvases[id];
            if (!canvas.elem.isConnected) continue;
            const last = canvas.lastBounds;
            const bounds = canvas.elem.getBoundingClientRect();
            if (last.left !== bounds.left || last.top !== bounds.top || last.width !== bounds.width || last.height !== bounds.height) {
                canvas.lastBounds = bounds;
                canvas.ref.invokeMethodAsync('OnResize', bounds).catch(ignore);
            }
        }
    });
    diagrams.mo.observe(document.body, { childList: true, subtree: true });
})();
