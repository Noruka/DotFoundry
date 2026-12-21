using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Runtime;

/// <summary>System tools over entities: field validation with the table rules (and <c>TestField</c> on <see cref="TableEntity"/>).</summary>
public static class EntityTools
{
    /// <summary>A new entity for the card, with the defaults C# gives (initializers or constructor).</summary>
    public static TableEntity New(TableMetadata table) => (TableEntity)Activator.CreateInstance(table.ClrType)!;

    /// <summary>
    /// Assigns the value and runs that field's table rules and <c>OnChange</c> reactions (<see cref="IValidations{TEntity}"/>).
    /// If a rule fails or a reaction throws, the row gets its previous values back and the exception reaches the UI to be
    /// shown next to the field. No data access: rules that read data need <see cref="ValidateAsync"/> with a context.
    /// </summary>
    public static void Validate(TableEntity entity, FieldMetadata field, object? value)
        => SyncOverAsync.Run(() => ValidateAsync(entity, field, value, null));

    /// <summary>
    /// <see cref="Validate"/> with the <see cref="IDataContext"/> the rules and reactions receive; null gives a context that
    /// fails if they try to query.
    /// </summary>
    public static async Task ValidateAsync(TableEntity entity, FieldMetadata field, object? value, IDataContext? data, CancellationToken cancellationToken = default)
    {
        var validations = ValidationsFor(field);
        var snapshot = Snapshot(entity, field);
        field.SetValue(entity, value);
        try
        {
            var failures = await FieldValidationRunner.CheckAsync(validations, entity, data ?? NoData.Instance, null, null, cancellationToken);
            ThrowOnField(field, failures);
            await FieldValidationRunner.ReactAsync(validations, entity, data ?? NoData.Instance, null, null, cancellationToken);
        }
        catch
        {
            Restore(entity, snapshot);
            throw;
        }
    }

    /// <summary>The row that holds the field: the row itself or, if a table extension adds it, its companion row.</summary>
    public static TableEntity Owner(TableEntity entity, FieldMetadata field)
        => field.IsExtensionField ? entity.Extension(field.Owner.ClrType) : entity;

    /// <summary>The table rules and reactions a change of the field runs (its own, those depending on it and those of table extensions).</summary>
    public static List<FieldValidation> ValidationsFor(FieldMetadata field)
        => [.. (field.Owner.Extends ?? field.Owner).Validations.Where(v => v.RunsOn(field))];

    /// <summary>The stored values of the row (and its table extensions) before a field change, to undo it.</summary>
    public static IReadOnlyList<(FieldMetadata Field, object? Value)> Snapshot(TableEntity entity, FieldMetadata field)
    {
        var table = field.Owner.Extends ?? field.Owner;
        if (table.Validations.Count == 0) return [(field, field.GetValue(entity))];
        return [.. table.AllFields.Where(f => f.IsStored && !f.IsSystem).Select(f => (f, f.GetValue(entity)))];
    }

    /// <summary>Puts back the values of <see cref="Snapshot"/>.</summary>
    public static void Restore(TableEntity entity, IReadOnlyList<(FieldMetadata Field, object? Value)> snapshot)
    {
        foreach (var (field, value) in snapshot)
            if (!Equals(field.GetValue(entity), value)) field.SetValue(entity, value);
    }

    /// <summary>
    /// Throws the errors of a field change as one <see cref="FieldValidationException"/> on the changed field, with every
    /// message; warnings stay in the list.
    /// </summary>
    public static void ThrowOnField(FieldMetadata field, List<ValidationFailure> failures)
    {
        var errors = failures.Where(f => f.Severity == Severity.Error).ToList();
        if (errors.Count == 0) return;
        throw new FieldValidationException(new UserError(string.Join(" ", errors.Select(e => e.Message).Distinct())) { Record = errors[0].Record, Field = field.Key });
    }

    /// <summary>Data access for a validation without a unit of work: any use is a clear error.</summary>
    private sealed class NoData : IDataContext
    {
        public static readonly NoData Instance = new();

        private static InvalidOperationException Error() => new("This validation runs without data access; call EntityTools.ValidateAsync with an IDataContext.");

        public IQueryable<TEntity> Query<TEntity>() where TEntity : TableEntity => throw Error();
        public Task<TEntity> GetAsync<TEntity>(params object?[] key) where TEntity : TableEntity => throw Error();
        public Task<TEntity?> FindAsync<TEntity>(params object?[] key) where TEntity : TableEntity => throw Error();
        public void Add<TEntity>(TEntity entity) where TEntity : TableEntity => throw Error();
        public void Remove<TEntity>(TEntity entity) where TEntity : TableEntity => throw Error();
        public Task<TSetup> SetupAsync<TSetup>() where TSetup : SetupTable, new() => throw Error();
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => throw Error();
        public Task LoadExtensionsAsync(TableEntity entity, CancellationToken cancellationToken = default) => throw Error();
        public Task<TEntity?> OriginalAsync<TEntity>(TEntity entity, CancellationToken cancellationToken = default) where TEntity : TableEntity => throw Error();
        public Task CommitAsync(CancellationToken cancellationToken = default) => throw Error();
        public void LockTable<TEntity>() where TEntity : TableEntity => throw Error();
        public Task ValidateAsync<TEntity, TValue>(TEntity entity, System.Linq.Expressions.Expression<Func<TEntity, TValue>> field, TValue value, CancellationToken cancellationToken = default) where TEntity : TableEntity => throw Error();
        public Task CalcFieldsAsync<TEntity>(TEntity entity, params System.Linq.Expressions.Expression<Func<TEntity, object?>>[] fields) where TEntity : TableEntity => throw Error();
        public Task CalcFieldsAsync<TEntity>(IReadOnlyList<TEntity> entities, params System.Linq.Expressions.Expression<Func<TEntity, object?>>[] fields) where TEntity : TableEntity => throw Error();
        public Task RenameAsync<TEntity>(TEntity entity, params object?[] newKey) where TEntity : TableEntity => throw Error();
    }
}
