using DotFoundry.Runtime.Hosting;

namespace DotFoundry.Tests;

/// <summary>The base of the background services: a pass on waking, and no failure of a pass ends the service.</summary>
public class WakeableServiceTests
{
    [Theory]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(TaskCanceledException))]
    public async Task A_failed_pass_is_logged_and_the_next_one_runs(Type failure)
    {
        using var service = new Service(startsRightAway: true, pass => pass == 1 ? (Exception)Activator.CreateInstance(failure)! : null);
        await service.StartAsync(TestContext.Current.CancellationToken);
        await service.PassAsync(1);
        service.Wake();
        await service.PassAsync(2);

        Assert.False(service.ExecuteTask!.IsCompleted);
        Assert.IsType(failure, Assert.Single(service.Failures));
        await service.StopAsync(TestContext.Current.CancellationToken);
        Assert.True(service.ExecuteTask.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task The_first_pass_waits_unless_the_service_starts_right_away()
    {
        using var service = new Service(startsRightAway: false, _ => null);
        await service.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, service.Passes);
        service.Wake();
        service.Wake();
        await service.PassAsync(1);
        await service.StopAsync(TestContext.Current.CancellationToken);
        Assert.Empty(service.Failures);
    }

    private sealed class Service(bool startsRightAway, Func<int, Exception?> fail) : WakeableService
    {
        private readonly TaskCompletionSource[] _done = [new(), new(), new()];

        public int Passes { get; private set; }
        public List<Exception> Failures { get; } = [];

        protected override TimeSpan Interval => TimeSpan.FromHours(1);
        protected override bool StartsRightAway => startsRightAway;

        public Task PassAsync(int number) => _done[number - 1].Task.WaitAsync(TimeSpan.FromSeconds(30));

        protected override async Task RunPassAsync(CancellationToken cancellationToken)
        {
            await Task.Yield();
            var pass = ++Passes;
            if (pass <= _done.Length) _done[pass - 1].TrySetResult();
            if (fail(pass) is { } failure) throw failure;
        }

        protected override void LogFailure(Exception exception) => Failures.Add(exception);
    }
}
