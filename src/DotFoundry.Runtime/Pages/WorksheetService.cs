using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Data;
using DotFoundry.Data.Querying;
using DotFoundry.Extensions;
using DotFoundry.Security;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Pages;

/// <summary>
/// El último lote que un usuario abrió en cada diario de cada empresa (03/12/2026): el diario abre por él cuando la
/// dirección no lleva lote. Sin fila, el primero.
/// </summary>
[Table("worksheet_state"), Caption("Worksheet State"), NoChangeLog]
public class WorksheetState : TableEntity
{
    [Key, Field("user_id"), Caption("User")]
    public Guid UserId { get; set; }

    /// <summary>El nombre de la página (el de su tipo).</summary>
    [Key, MaxLength(300), Field("page"), Caption("Page")]
    public string Page { get; set; } = string.Empty;

    [MaxLength(100), Field("batch"), Caption("Batch")]
    public string Batch { get; set; } = string.Empty;
}

/// <summary>
/// Lo propio de un diario (<see cref="WorksheetPage{TLine}"/>, 03/12/2026): sus lotes (y crear el de por defecto), los
/// filtros fijos del lote abierto y del usuario, los valores de una línea nueva y el último lote de cada usuario. Las
/// líneas se leen y se escriben con <see cref="TableService"/> como en cualquier lista.
/// </summary>
public sealed class WorksheetService(TableService tables, IDbContextFactory<PlatformDbContext> factory, ICurrentUser user)
{
    /// <summary>La declaración del diario de <paramref name="page"/>.</summary>
    public static WorksheetLayout Layout(PageMetadata page)
        => page.Layout.Worksheet ?? throw new InvalidOperationException($"'{page.ClrType.Name}' is not a worksheet.");

    /// <summary>El campo del lote en la línea, o null si el diario no tiene lotes.</summary>
    public static FieldMetadata? BatchField(PageMetadata page)
        => Layout(page).BatchField is { } property ? page.Table.Field(property) : null;

    /// <summary>
    /// Los lotes que se pueden elegir, por su clave. Con <c>createDefault</c> y la tabla de lotes vacía, crea antes ese lote
    /// (si quien abre puede insertar en ella; si no, la lista sale vacía).
    /// </summary>
    public async Task<IReadOnlyList<string>> BatchesAsync(PageMetadata page, MetadataModel model, CancellationToken cancellationToken = default)
    {
        if (BatchField(page)?.Relation is not { } relation) return [];
        var table = relation.Table;
        var key = table.BusinessKey.Single();
        var query = new ListQuery { Sort = [new ListSort(key.Key)], Take = 500 };
        var rows = (await tables.ListAsync(table, query, count: false, cancellationToken)).Items;
        if (rows.Count == 0 && Layout(page).CreateDefault is { Length: > 0 } fallback && tables.Can(table, TablePermission.Insert))
        {
            var batch = EntityTools.New(table);
            key.SetValue(batch, fallback);
            await tables.SaveAsync(table, batch, null, cancellationToken);
            return [fallback];
        }
        return [.. rows.Select(r => Convert.ToString(key.GetValue(r), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)];
    }

    /// <summary>Los filtros fijos de las líneas del lote <paramref name="batch"/> (y, con <c>PerUser</c>, del usuario).</summary>
    public static IReadOnlyList<ListFilter> Filters(PageMetadata page, string? batch)
    {
        var filters = new List<ListFilter>();
        if (BatchField(page) is { } field && batch is not null)
            filters.Add(new ListFilter(field.Key, ListOperator.Equals, batch));
        if (Layout(page).UserField is { } userProperty)
            filters.Add(ListFilter.Of(page.Table.Field(userProperty).Key, "%me"));
        return filters;
    }

    /// <summary>Una línea nueva: el lote, el código de quien la crea (con <c>PerUser</c>) y los valores de <c>NewLine</c>.</summary>
    public void Prepare(PageMetadata page, TableEntity line, string? batch)
    {
        var layout = Layout(page);
        if (BatchField(page) is { } field && batch is not null)
            field.SetValue(line, batch);
        if (layout.UserField is { } userProperty)
            page.Table.Field(userProperty).SetValue(line, user.UserCode ?? string.Empty);
        layout.NewLine?.Invoke(line);
    }

    /// <summary>El último lote que el usuario abrió en este diario y esta empresa, o null.</summary>
    public async Task<string?> LastBatchAsync(PageMetadata page, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await context.Set<WorksheetState>().AsNoTracking()
            .Where(s => s.UserId == user.UserId && s.Page == page.Name)
            .Select(s => s.Batch)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Recuerda el lote abierto para la próxima vez.</summary>
    public Task RememberAsync(PageMetadata page, string batch, CancellationToken cancellationToken = default)
        => UnitOfWorkScope.RunAsync(factory, async context =>
        {
            var row = await context.Set<WorksheetState>().FirstOrDefaultAsync(s => s.UserId == user.UserId && s.Page == page.Name, cancellationToken);
            if (row is null)
                context.Add(new WorksheetState { UserId = user.UserId, Page = page.Name, Batch = batch });
            else if (row.Batch != batch)
                row.Batch = batch;
        }, cancellationToken);
}
