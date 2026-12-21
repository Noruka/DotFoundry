using System.Collections.Concurrent;

namespace DotFoundry.Tests.Support;

/// <summary>
/// Runs code on one thread that processes its continuations one by one, like a Blazor circuit: blocking that thread on
/// a task whose continuation was posted back to it never completes.
/// </summary>
public sealed class SingleThreadSynchronizationContext : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

    public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    /// <summary>Runs <paramref name="action"/> on a new thread with this context; fails with a timeout if it does not finish.</summary>
    public static Task RunAsync(Func<Task> action, TimeSpan timeout)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var context = new SingleThreadSynchronizationContext();
            SetSynchronizationContext(context);
            Task task;
            try
            {
                task = action();
            }
            catch (Exception e)
            {
                task = Task.FromException(e);
            }
            task.ContinueWith(_ => context._queue.CompleteAdding(), TaskScheduler.Default);
            foreach (var (callback, state) in context._queue.GetConsumingEnumerable()) callback(state);
            if (task.Exception is { } error) done.SetException(error.InnerExceptions);
            else if (task.IsCanceled) done.SetCanceled();
            else done.SetResult();
        }) { IsBackground = true, Name = "single-thread-sync-context" };
        thread.Start();
        return done.Task.WaitAsync(timeout);
    }
}
