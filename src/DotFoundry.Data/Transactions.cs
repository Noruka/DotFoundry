using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data;

/// <summary>Whoever opened a context's transaction and can commit it midway (the unit of work).</summary>
public interface ITransactionOwner
{
    /// <summary>Saves, commits and opens another transaction on the same context.</summary>
    Task CommitAsync(CancellationToken cancellationToken = default);
}

/// <summary>Field validation from code (<see cref="IDataContext.ValidateAsync"/>), implemented by the runtime.</summary>
public interface IFieldValidation
{
    Task ValidateAsync(PlatformDbContext context, TableEntity entity, FieldMetadata field, object? value, CancellationToken cancellationToken);
}

/// <summary>Calculation of in-memory computed fields from code (<see cref="IDataContext.CalcFieldsAsync{TEntity}(IReadOnlyList{TEntity}, System.Linq.Expressions.Expression{Func{TEntity, object}}[])"/>), implemented by the runtime.</summary>
public interface IComputedFieldsEvaluator
{
    Task EvaluateAsync(PlatformDbContext context, TableMetadata table, IReadOnlyList<TableEntity> rows, IReadOnlyList<FieldMetadata> fields, CancellationToken cancellationToken);
}

/// <summary>How protected work (<see cref="IDataContext.TryRunAsync"/>) treats unexpected exceptions; implemented by the runtime.</summary>
public interface IProtectedErrors
{
    /// <summary>Whether the failure must propagate after being undone (a transient database failure).</summary>
    bool IsTransient(Exception exception);

    /// <summary>The exception as the business error to return, logged with an id if it was unexpected.</summary>
    PlatformException Translate(Exception exception);
}
