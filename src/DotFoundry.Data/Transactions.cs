using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data;

/// <summary>Quien abrió la transacción de un contexto y puede confirmarla a mitad (la unidad de trabajo).</summary>
public interface ITransactionOwner
{
    /// <summary>Guarda, confirma y abre otra transacción en el mismo contexto.</summary>
    Task CommitAsync(CancellationToken cancellationToken = default);
}

/// <summary>La validación de un campo desde el código (<see cref="IDataContext.ValidateAsync"/>), que implementa el runtime.</summary>
public interface IFieldValidation
{
    Task ValidateAsync(PlatformDbContext context, TableEntity entity, FieldMetadata field, object? value, CancellationToken cancellationToken);
}

/// <summary>El cálculo de los campos computed de memoria desde el código (<see cref="IDataContext.CalcFieldsAsync{TEntity}(IReadOnlyList{TEntity}, System.Linq.Expressions.Expression{Func{TEntity, object}}[])"/>), que implementa el runtime.</summary>
public interface IComputedFieldsEvaluator
{
    Task EvaluateAsync(PlatformDbContext context, TableMetadata table, IReadOnlyList<TableEntity> rows, IReadOnlyList<FieldMetadata> fields, CancellationToken cancellationToken);
}
