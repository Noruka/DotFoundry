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
/// The last batch each user opened in each worksheet of each company: the worksheet opens on it when the address has no
/// batch. Without a row, the first one.
/// </summary>
[Table("worksheet_state"), Caption("Worksheet State"), NoChangeLog]
public class WorksheetState : TableEntity
{
    [Key, Field("user_id"), Caption("User")]
    public Guid UserId { get; set; }

    /// <summary>The page name (its type name).</summary>
    [Key, MaxLength(300), Field("page"), Caption("Page")]
    public string Page { get; set; } = string.Empty;

    [MaxLength(100), Field("batch"), Caption("Batch")]
    public string Batch { get; set; } = string.Empty;
}

/// <summary>
/// Worksheet-specific logic (<see cref="WorksheetPage{TLine}"/>): its batches (and creating the default one), the fixed
/// filters for the open batch and the user, the values of a new line and each user's last batch. Lines are read and
/// written through <see cref="TableService"/> as in any list.
/// </summary>
public sealed class WorksheetService(TableService tables, IDbContextFactory<PlatformDbContext> factory, ICurrentUser user)
{
    /// <summary>The worksheet declaration of <paramref name="page"/>.</summary>
    public static WorksheetLayout Layout(PageMetadata page)
        => page.Layout.Worksheet ?? throw new InvalidOperationException($"'{page.ClrType.Name}' is not a worksheet.");

    /// <summary>The batch field on the line, or null if the worksheet has no batches.</summary>
    public static FieldMetadata? BatchField(PageMetadata page)
        => Layout(page).BatchField is { } property ? page.Table.Field(property) : null;

    /// <summary>
    /// The selectable batches, by key. With <c>createDefault</c> and an empty batch table, creates that batch first (if the
    /// user can insert into it; otherwise the list is empty).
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

    /// <summary>The fixed filters for the lines of batch <paramref name="batch"/> (and, with <c>PerUser</c>, of the user).</summary>
    public static IReadOnlyList<ListFilter> Filters(PageMetadata page, string? batch)
    {
        var filters = new List<ListFilter>();
        if (BatchField(page) is { } field && batch is not null)
            filters.Add(new ListFilter(field.Key, ListOperator.Equals, batch));
        if (Layout(page).UserField is { } userProperty)
            filters.Add(ListFilter.Of(page.Table.Field(userProperty).Key, "%me"));
        return filters;
    }

    /// <summary>A new line: the batch, the creator's user code (with <c>PerUser</c>) and the <c>NewLine</c> values.</summary>
    public void Prepare(PageMetadata page, TableEntity line, string? batch)
    {
        var layout = Layout(page);
        if (BatchField(page) is { } field && batch is not null)
            field.SetValue(line, batch);
        if (layout.UserField is { } userProperty)
            page.Table.Field(userProperty).SetValue(line, user.UserCode ?? string.Empty);
        layout.NewLine?.Invoke(line);
    }

    /// <summary>The last batch the user opened in this worksheet and company, or null.</summary>
    public async Task<string?> LastBatchAsync(PageMetadata page, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await context.Set<WorksheetState>().AsNoTracking()
            .Where(s => s.UserId == user.UserId && s.Page == page.Name)
            .Select(s => s.Batch)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Remembers the open batch for next time.</summary>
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
