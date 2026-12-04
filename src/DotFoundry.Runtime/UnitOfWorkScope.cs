using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using DotFoundry.Data;

namespace DotFoundry.Runtime;

/// <summary>
/// Una transacción por acción de usuario: el <c>PageHost</c> abre un ámbito alrededor de cada
/// manejador de evento de Blazor (en OData será un middleware y en Hangfire un filtro de job, los tres con esta clase).
/// Al abrir, <c>BeginTransaction</c>; dentro se puede llamar a <c>SaveChanges</c> las veces que haga falta; al cerrar sin
/// excepción, <see cref="CompleteAsync"/> hace el <c>SaveChanges</c> final y confirma; si algo falla, <see cref="DisposeAsync"/>
/// revierte y la excepción sigue hasta la UI. <see cref="CommitAsync"/> confirma lo hecho y abre otra transacción.
/// Cada ámbito tiene su propio <see cref="PlatformDbContext"/> de la factoría, nunca uno por circuito.
/// </summary>
public sealed class UnitOfWorkScope : IAsyncDisposable, ITransactionOwner
{
    private IDbContextTransaction? _transaction;
    private bool _completed;

    private UnitOfWorkScope(PlatformDbContext context)
    {
        Context = context;
        // El código de las extensiones confirma a mitad por el contexto (IDataContext.CommitAsync, 03/12/2026).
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

    /// <summary>Guarda y confirma lo hecho hasta ahora y abre otra transacción para lo que sigue.</summary>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await Context.SaveChangesAsync(cancellationToken);
        await _transaction!.CommitAsync(cancellationToken);
        await _transaction.DisposeAsync();
        _transaction = await Context.Database.BeginTransactionAsync(cancellationToken);
    }

    /// <summary>Cierre normal de la acción: <c>SaveChanges</c> final y commit. Después, cerrar el ámbito no revierte nada.</summary>
    public async Task CompleteAsync(CancellationToken cancellationToken = default)
    {
        await Context.SaveChangesAsync(cancellationToken);
        await _transaction!.CommitAsync(cancellationToken);
        _completed = true;
    }

    /// <summary>Ejecuta una acción dentro de un ámbito: si termina, se confirma; si lanza, se revierte y la excepción sigue.</summary>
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
                catch (InvalidOperationException) { /* la conexión ya cerró la transacción */ }
            }
            await _transaction.DisposeAsync();
        }
        await Context.DisposeAsync();
    }
}
