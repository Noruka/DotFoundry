using BlazorBlueprint.Primitives.Services;
using Microsoft.JSInterop;

namespace DotFoundry.UI.Services;

/// <summary>
/// The keyboard shortcuts of page actions (<c>[PageAction(ShortcutKey = …)]</c>) in a circuit. Each page that shows its
/// actions takes a layer (<see cref="Push"/>); a key runs the action of the topmost layer only, so a modal card opened over
/// a page takes the keys while it is open and the page gets them back when it closes. Each key is registered once with
/// Blueprint's keyboard service, which handles it also while typing in a field; the field is left first, so that its value
/// reaches the page before the action runs, as with a click.
/// </summary>
public sealed class ActionShortcuts(IKeyboardShortcutService keyboard, IJSRuntime js) : IDisposable
{
    private readonly List<Layer> _layers = [];
    private readonly Dictionary<string, IDisposable> _registered = new(StringComparer.Ordinal);

    /// <summary>A page's layer, on top of the others; disposing it removes it.</summary>
    public Layer Push()
    {
        var layer = new Layer(this);
        _layers.Add(layer);
        return layer;
    }

    /// <summary>A page's shortcuts: shortcut (canonical form) → what runs it.</summary>
    public sealed class Layer(ActionShortcuts owner) : IDisposable
    {
        internal IReadOnlyDictionary<string, Func<Task>> Keys { get; private set; } = new Dictionary<string, Func<Task>>();

        /// <summary>Replaces the layer's shortcuts (the page's actions changed or were filtered by permission).</summary>
        public Task SetAsync(IReadOnlyDictionary<string, Func<Task>> keys)
        {
            Keys = keys;
            return owner.SyncAsync();
        }

        public void Dispose()
        {
            owner._layers.Remove(this);
            _ = owner.SyncAsync();
        }
    }

    private async Task SyncAsync()
    {
        var wanted = _layers.SelectMany(l => l.Keys.Keys).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in _registered.Keys.Where(k => !wanted.Contains(k)).ToList())
        {
            _registered[stale].Dispose();
            _registered.Remove(stale);
        }
        foreach (var key in wanted.Where(k => !_registered.ContainsKey(k)).ToList())
        {
            try
            {
                _registered[key] = await keyboard.RegisterAsync(key, () => RunAsync(key), allowInEditable: true, id: $"page-action:{key}");
            }
            catch (Exception ex) when (ex is ObjectDisposedException or JSDisconnectedException or TaskCanceledException)
            {
                // The circuit is closing: nothing to listen to.
                return;
            }
        }
    }

    private async Task RunAsync(string key)
    {
        if (_layers.Count == 0 || !_layers[^1].Keys.TryGetValue(key, out var run)) return;
        try
        {
            await js.InvokeVoidAsync("dotfoundryLeaveField");
        }
        catch (Exception ex) when (ex is JSDisconnectedException or TaskCanceledException)
        {
            return;
        }
        await run();
    }

    public void Dispose()
    {
        foreach (var registration in _registered.Values) registration.Dispose();
        _registered.Clear();
        _layers.Clear();
    }
}
