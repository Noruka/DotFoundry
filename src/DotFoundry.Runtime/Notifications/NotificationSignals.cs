namespace DotFoundry.Runtime.Notifications;

/// <summary>
/// Tells a user's open tabs that their inbox changed (a message was committed for them, or they read one in another tab),
/// so the bell updates without polling. In memory, for the tabs this process serves; a tab served by another process
/// catches up when it navigates.
/// </summary>
public sealed class NotificationSignals
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, List<Action>> _listeners = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The key of an environment for <see cref="Listen"/> and <see cref="Publish"/>.</summary>
    public static string KeyOf(Environments.EnvironmentRuntime environment) => $"{environment.CustomerCode}/{environment.Name}";

    /// <summary>Calls <paramref name="changed"/> (on the publisher's thread) whenever the user's inbox changes; dispose to stop.</summary>
    public IDisposable Listen(string environment, string userCode, Action changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        var key = Key(environment, userCode);
        lock (_lock)
        {
            if (!_listeners.TryGetValue(key, out var list)) _listeners[key] = list = [];
            list.Add(changed);
        }
        return new Subscription(this, key, changed);
    }

    public void Publish(string environment, string userCode)
    {
        Action[] listeners;
        lock (_lock)
        {
            if (!_listeners.TryGetValue(Key(environment, userCode), out var list)) return;
            listeners = [.. list];
        }
        foreach (var listener in listeners)
        {
            try { listener(); }
            catch (ObjectDisposedException) { }
        }
    }

    private static string Key(string environment, string userCode) => $"{environment}|{userCode}";

    private sealed class Subscription(NotificationSignals signals, string key, Action changed) : IDisposable
    {
        public void Dispose()
        {
            lock (signals._lock)
            {
                if (!signals._listeners.TryGetValue(key, out var list)) return;
                list.Remove(changed);
                if (list.Count == 0) signals._listeners.Remove(key);
            }
        }
    }
}
