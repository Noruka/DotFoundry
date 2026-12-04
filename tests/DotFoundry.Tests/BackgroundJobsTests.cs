using Hangfire.Common;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Platform;
using DotFoundry.Runtime.Storage;

namespace DotFoundry.Tests;

/// <summary>
/// Background jobs: platform jobs are listed on the platform page, not the environment page; extension jobs only on
/// the page of their environment.
/// </summary>
public class BackgroundJobsTests
{
    [Fact]
    public void Extension_jobs_belong_to_their_environment_and_company()
    {
        var job = Job.FromExpression<ExtensionJobRunner>(r => r.RunAsync("sandbox", "fabrikam.vehicles:Reminder", "Main", null, CancellationToken.None));
        Assert.Equal((false, "sandbox", "Main"), HangfireJobs.Classify(job));
        Assert.Equal("fabrikam.vehicles:Reminder", HangfireJobs.Describe(job, platform: false));

        // A job queue entry belongs to the environment.
        var entry = Job.FromExpression<ExtensionJobRunner>(r => r.RunEntryAsync("production", Guid.Empty, CancellationToken.None));
        Assert.Equal((false, "production", (string?)null), HangfireJobs.Classify(entry));
    }

    [Fact]
    public void Environment_validation_and_storage_jobs_belong_to_the_platform()
    {
        Assert.Equal((true, "acme-sandbox", (string?)null),
            HangfireJobs.Classify(Job.FromExpression<EnvironmentJobs>(j => j.CopyAsync("production", "acme-sandbox", CancellationToken.None))));
        Assert.Equal((true, "acme-test", (string?)null),
            HangfireJobs.Classify(Job.FromExpression<EnvironmentJobs>(j => j.CreateAsync("acme-test", "Main", CancellationToken.None))));
        Assert.Equal((true, "acme-test", (string?)null),
            HangfireJobs.Classify(Job.FromExpression<EnvironmentJobs>(j => j.DeleteAsync("acme-test", CancellationToken.None))));
        Assert.Equal((true, "production", (string?)null),
            HangfireJobs.Classify(Job.FromExpression<ExtensionValidationJob>(j => j.ValidateAsync("production", Guid.Empty, CancellationToken.None))));

        var cleanup = Job.FromExpression<StorageCleanup>(c => c.RunAsync(CancellationToken.None));
        Assert.Equal((true, (string?)null, (string?)null), HangfireJobs.Classify(cleanup));
        Assert.Equal("StorageCleanup.RunAsync", HangfireJobs.Describe(cleanup, platform: true));
        Assert.Equal((true, (string?)null, (string?)null), HangfireJobs.Classify(null));
    }
}
