using System.ComponentModel.DataAnnotations;
using DotFoundry.Data;
using DotFoundry.Pages;
using DotFoundry.Tables;
using Microsoft.EntityFrameworkCore;

namespace DotFoundry.Runtime.Platform;

/// <summary>
/// A person who has entered the environment. The row is created the first time they open it, whoever they are
/// (a member of the organization or platform staff), so the environment's Users page lists everyone who works in it.
/// It grants nothing: access and permissions still come from membership and roles.
/// </summary>
[Table("environment_user", DataPerCompany = false), Caption("Environment User"), NoChangeLog]
public class EnvironmentUser : TableEntity
{
    [Key]
    [Field("user_id"), Caption("User")]
    public Guid UserId { get; set; }

    [Field("first_entered_at"), Caption("First entered")]
    public DateTimeOffset FirstEnteredAt { get; set; }
}

/// <summary>Records who enters the environment and lists them for the Users page.</summary>
public sealed class EnvironmentUsers(IDbContextFactory<PlatformDbContext> factory, TimeProvider time)
{
    /// <summary>Creates the user's row if it does not exist yet. Two sessions entering at once create one row.</summary>
    public async Task RegisterAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty) return;
        await using (var context = await factory.CreateDbContextAsync(cancellationToken))
        {
            if (await context.Set<EnvironmentUser>().AsNoTracking().AnyAsync(u => u.UserId == userId, cancellationToken))
                return;
        }
        try
        {
            await UnitOfWorkScope.RunAsync(factory, context =>
            {
                context.Add(new EnvironmentUser { UserId = userId, FirstEnteredAt = time.GetUtcNow() });
                return Task.CompletedTask;
            }, cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another session inserted it in between: the row exists, which is all that matters.
        }
    }

    /// <summary>The ids of everyone who has entered the environment.</summary>
    public async Task<IReadOnlySet<Guid>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return (await context.Set<EnvironmentUser>().AsNoTracking().Select(u => u.UserId).ToListAsync(cancellationToken)).ToHashSet();
    }

    /// <summary>Removes the user's row (they are taken out of the environment's Users page).</summary>
    public Task ForgetAsync(Guid userId, CancellationToken cancellationToken = default)
        => UnitOfWorkScope.RunAsync(factory, async context =>
            context.RemoveRange(await context.Set<EnvironmentUser>().Where(u => u.UserId == userId).ToListAsync(cancellationToken)),
            cancellationToken);
}
