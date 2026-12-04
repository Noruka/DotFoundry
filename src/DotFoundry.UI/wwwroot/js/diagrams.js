// Patch over the Z.Blazor.Diagrams 3.0.4.1 script (loaded right after it).
// Its resize observers call .NET ("OnResize") without catching the call's error. If the node or the canvas is
// removed right after appearing (the dialog with the diagram closes as soon as it opens) or is already out of the
// DOM, the .NET reference is already released when the notification arrives and the browser reports an unhandled
// promise rejection ("There is no tracked object with id …"). Here, notifications for removed or zero-size elements
// are dropped (the server ignores them anyway) and the call's rejection, which is harmless, is caught.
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
