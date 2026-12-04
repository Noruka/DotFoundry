using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using DotFoundry.Data;

namespace DotFoundry.Runtime;

/// <summary>
/// One transaction per user action: the <c>PageHost</c> opens a scope around each Blazor event handler (the API and
/// Hangfire jobs use this class too). Opening calls <c>BeginTransaction</c>; inside, <c>SaveChanges</c> can be called as
/// often as needed; closing without an exception, <see cref="CompleteAsync"/> does the final <c>SaveChanges</c> and
/// commits; if something fails, <see cref="DisposeAsync"/> rolls back and the exception propagates to the UI.
/// <see cref="CommitAsync"/> commits the work so far and opens another transaction.
/// Each scope has its own <see cref="PlatformDbContext"/> from the factory, never one per circuit.
/// </summary>
public sealed class UnitOfWorkScope : IAsyncDisposable, ITransactionOwner
{
    private IDbContextTransaction? _transaction;
    private bool _completed;

    private UnitOfWorkScope(PlatformDbContext context)
    {
        Context = context;
        // Extension code commits halfway through the context (IDataContext.CommitAsync).
        context.TransactionOwner = this;
    }

    public PlatformDbContext Context { get; }

    public static async Task<UnitOfWorkScope> BeginAsync(IDbContextFactory<PlatformDbContext> factory, CancellationToken cancellationToken = default)
    {
        var context = await factory.CreateDbContextAsync(cancellationToken);
        try
        {
            var scope = new UnitOfWorkScope(context);
            scope._transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            return scope;
        }
        catch
        {
            await context.DisposeAsync();
            throw;
        }
    }

    /// <summary>Saves and commits the work so far and opens another transaction for what follows.</summary>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await Context.SaveChangesAsync(cancellationToken);
        await _transaction!.CommitAsync(cancellationToken);
        await _transaction.DisposeAsync();
        _transaction = await Context.Database.BeginTransactionAsync(cancellationToken);
    }

    /// <summary>Normal end of the action: final <c>SaveChanges</c> and commit. Closing the scope afterwards rolls nothing back.</summary>
    public async Task CompleteAsync(CancellationToken cancellationToken = default)
    {
        await Context.SaveChangesAsync(cancellationToken);
        await _transaction!.CommitAsync(cancellationToken);
        _completed = true;
    }

    /// <summary>Runs an action inside a scope: if it finishes, it commits; if it throws, it rolls back and the exception propagates.</summary>
    public static async Task RunAsync(IDbContextFactory<PlatformDbContext> factory, Func<PlatformDbContext, Task> action, CancellationToken cancellationToken = default)
    {
        await using var scope = await BeginAsync(factory, cancellationToken);
        await action(scope.Context);
        await scope.CompleteAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            if (!_completed)
            {
                try { await _transaction.RollbackAsync(); }
                catch (InvalidOperationException) { /* the connection already closed the transaction */ }
            }
            await _transaction.DisposeAsync();
        }
        await Context.DisposeAsync();
    }
}
