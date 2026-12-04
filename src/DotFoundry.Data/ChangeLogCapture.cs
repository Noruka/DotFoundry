using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data;

/// <summary>
/// A computed change log entry, ready to write. The runtime writes it to
/// <c>dotfoundry.change_log_entry</c> with <c>COPY</c>, outside the transaction that produced it.
/// </summary>
public sealed class ChangeLogItem
{
    public Guid EntryId { get; init; } = Guid.CreateVersion7();
    public DateTimeOffset ChangedAt { get; init; }
    public Guid UserId { get; init; }
    public string UserCode { get; init; } = string.Empty;
    public ChangeLogOrigin Origin { get; init; }
    /// <summary>The row's company; empty for a table shared by all companies.</summary>
    public string Company { get; init; } = string.Empty;
    /// <summary>The table (<c>schema.table</c>); the extended row's table if the field is added by a table extension.</summary>
    public string TableName { get; init; } = string.Empty;
    public Guid RecordId { get; init; }
    /// <summary>The row key as text, comma-separated <c>Caption=value</c> pairs; filled in once the write finishes.</summary>
    public string PrimaryKey { get; set; } = string.Empty;
    public ChangeLogType Type { get; init; }
    /// <summary>
    /// The field (physical name); a table extension field is prefixed with the extension's schema
    /// (<c>fabrikam.vehicle_count</c>). Empty for an insert or a delete.
    /// </summary>
    public string FieldName { get; init; } = string.Empty;
    public string? OldValue { get; init; }
    public string? NewValue { get; init; }
    /// <summary>For a delete, the row values (field → value) as a JSON object.</summary>
    public string? Snapshot { get; init; }
    /// <summary>Groups the entries of a single save.</summary>
    public Guid TransactionId { get; init; }
}

/// <summary>The entries of a committed save, with the environment database they must be written to.</summary>
public sealed record ChangeLogBatch(string ConnectionString, IReadOnlyList<ChangeLogItem> Items);

/// <summary>
/// The process-wide change log queue (implemented by the runtime). The interceptor hands it committed entries and the
/// queue writes them in the background, on another connection and transaction: a write failure never reaches the user's save.
/// </summary>
public interface IChangeLogSink
{
    /// <summary>Whether the model has the change log table (an environment; the control plane too).</summary>
    bool IsAvailable(MetadataModel model);

    /// <summary>Hands over a committed batch. If the queue is full, waits briefly before dropping it to the application log.</summary>
    ValueTask EnqueueAsync(ChangeLogBatch batch, CancellationToken cancellationToken = default);
}

/// <summary>What the change log tracks for a context: each save's entries and the saved entries waiting for the commit.</summary>
internal sealed class ChangeLogBuffer
{
    /// <summary>Entries of the save in progress, not yet written to PostgreSQL (a new row's key is not known yet).</summary>
    public List<(ChangeLogItem Item, TableEntity? Entity, TableMetadata Table)> Staged { get; } = [];

    /// <summary>Entries already written inside the current transaction, waiting for its commit.</summary>
    public List<ChangeLogItem> Pending { get; } = [];
}

/// <summary>
/// Computes the change log entries of a save by comparing in memory what EF Core already has: the
/// original and current values of each row. It does not query or write anything. An insert adds one entry per row, a
/// modify one per changed field (old and new value), and a delete one per row with a snapshot of its fields.
/// </summary>
public static class ChangeLogCapture
{
    internal static void Capture(PlatformDbContext context, ICurrentUser user, DateTimeOffset now)
    {
        var model = context.Metadata;
        var transaction = Guid.CreateVersion7();
        var origin = OriginOf(user);
        var userCode = user.UserCode ?? string.Empty;
        var entries = context.ChangeTracker.Entries<TableEntity>().ToList();
        foreach (var entry in entries)
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            if (model.FindTable(entry.Entity.GetType()) is not { IsChangeLogged: true } table) continue;
            var target = table.Extends ?? table;

            ChangeLogItem Item(ChangeLogType type, string field = "", string? oldValue = null, string? newValue = null, string? snapshot = null) => new()
            {
                ChangedAt = now,
                UserId = user.UserId,
                UserCode = userCode,
                Origin = origin,
                Company = target.DataPerCompany ? entry.Entity.CompanyName : string.Empty,
                TableName = target.QualifiedName,
                RecordId = entry.Entity.SystemId,
                Type = type,
                FieldName = field,
                OldValue = oldValue,
                NewValue = newValue,
                Snapshot = snapshot,
                TransactionId = transaction,
            };
            // The key comes from the extended row: a companion's key is its SystemId. If it is not in the context, no key.
            var keyRow = table.IsExtension ? entries.FirstOrDefault(e => e.Entity is not TableExtension && e.Entity.SystemId == entry.Entity.SystemId)?.Entity : entry.Entity;
            void Add(ChangeLogItem item) => context.ChangeLogBuffer.Staged.Add((item, keyRow, target));

            // A table extension: its fields belong to the extended row. If that row is also inserted or deleted, that entry
            // already says so; otherwise each changed field is a modification of the extended row.
            var companionOfChangedRow = table.IsExtension && entries.Any(e => e.Entity is not TableExtension && e.Entity.SystemId == entry.Entity.SystemId
                && e.State == entry.State && entry.State is EntityState.Added or EntityState.Deleted);
            if (companionOfChangedRow) continue;

            switch (entry.State)
            {
                case EntityState.Added when !table.IsExtension:
                    Add(Item(ChangeLogType.Insertion));
                    break;
                case EntityState.Deleted when !table.IsExtension:
                    Add(Item(ChangeLogType.Deletion, snapshot: Snapshot(model, entry, table)));
                    break;
                default:
                    var passwords = ChangeLogValues.PasswordFields(model);
                    // The new companion of an existing row: its fields had the C# default values.
                    var defaults = entry.State == EntityState.Added && table.IsExtension ? Activator.CreateInstance(entry.Entity.GetType()) : null;
                    foreach (var field in table.Fields.Where(f => f.IsChangeLogged))
                    {
                        var property = entry.Property(field.Property.Name);
                        var oldValue = defaults is not null ? ChangeLogValues.Format(field, field.Property.GetValue(defaults))
                            : entry.State == EntityState.Added ? null : ChangeLogValues.Format(field, property.OriginalValue);
                        var newValue = entry.State == EntityState.Deleted ? null : ChangeLogValues.Format(field, property.CurrentValue);
                        if (string.Equals(oldValue, newValue, StringComparison.Ordinal)) continue;
                        // Compare the real value but record it masked: for a password only the fact that it changed is kept.
                        if (passwords.Contains(field.Property))
                            (oldValue, newValue) = (oldValue is null ? null : ChangeLogValues.Masked, newValue is null ? null : ChangeLogValues.Masked);
                        Add(Item(ChangeLogType.Modification, ChangeLogValues.FieldName(field), oldValue, newValue));
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// A rename: each key field that changes is a modification of the row, with the new key. It is
    /// recorded ready for the commit (a rename does not go through the EF Core save).
    /// </summary>
    internal static void CaptureRename(PlatformDbContext context, ICurrentUser user, DateTimeOffset now, TableMetadata table, TableEntity entity, IReadOnlyList<(FieldMetadata Field, object? Old)> changes)
    {
        if (context.ChangeLog is not { } sink || !sink.IsAvailable(context.Metadata) || !table.IsChangeLogged) return;
        var transaction = Guid.CreateVersion7();
        foreach (var (field, old) in changes.Where(c => c.Field.IsChangeLogged))
        {
            context.ChangeLogBuffer.Pending.Add(new ChangeLogItem
            {
                ChangedAt = now,
                UserId = user.UserId,
                UserCode = user.UserCode ?? string.Empty,
                Origin = OriginOf(user),
                Company = table.DataPerCompany ? entity.CompanyName : string.Empty,
                TableName = table.QualifiedName,
                RecordId = entity.SystemId,
                Type = ChangeLogType.Modification,
                FieldName = ChangeLogValues.FieldName(field),
                OldValue = ChangeLogValues.Format(field, old),
                NewValue = ChangeLogValues.Format(field, field.GetValue(entity)),
                TransactionId = transaction,
                PrimaryKey = PrimaryKeyText(table, entity),
            });
        }
    }

    /// <summary>Moves the just-written save entries to the commit queue: new rows' keys are known now.</summary>
    internal static void Promote(PlatformDbContext context)
    {
        var buffer = context.ChangeLogBuffer;
        foreach (var (item, entity, table) in buffer.Staged)
        {
            if (entity is not null) item.PrimaryKey = PrimaryKeyText(table, entity);
            buffer.Pending.Add(item);
        }
        buffer.Staged.Clear();
    }

    /// <summary>Hands the entries waiting for the commit to the queue.</summary>
    internal static async ValueTask FlushAsync(PlatformDbContext context, CancellationToken cancellationToken)
    {
        var buffer = context.ChangeLogBuffer;
        if (buffer.Pending.Count == 0 || context.ChangeLog is not { } sink) return;
        var items = buffer.Pending.ToList();
        buffer.Pending.Clear();
        await sink.EnqueueAsync(new ChangeLogBatch(context.Database.GetConnectionString()!, items), cancellationToken);
    }

    /// <summary>Discards the save in progress (it failed), or also the entries waiting for the commit (the transaction rolled back).</summary>
    internal static void Discard(PlatformDbContext context, bool pending)
    {
        context.ChangeLogBuffer.Staged.Clear();
        if (pending) context.ChangeLogBuffer.Pending.Clear();
    }

    /// <summary>Who is acting: an M2M client carries the <c>dotfoundry:client_id</c> claim; with no user, a system process.</summary>
    public static ChangeLogOrigin OriginOf(ICurrentUser user) =>
        user.Principal.HasClaim(c => c.Type == "dotfoundry:client_id") ? ChangeLogOrigin.ApiClient
        : user.UserId == Guid.Empty ? ChangeLogOrigin.System
        : ChangeLogOrigin.User;

    /// <summary>The row key as readable text: <c>No.=C0001</c>, multiple values comma-separated (without the company).</summary>
    public static string PrimaryKeyText(TableMetadata table, TableEntity entity) => string.Join(", ",
        table.BusinessKey.Where(f => f.Name != "company_name").Select(f => $"{f.SourceCaption}={ChangeLogValues.Format(f, f.GetValue(entity))}"));

    private static string Snapshot(MetadataModel model, EntityEntry entry, TableMetadata table)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var field in table.Fields.Where(f => f.IsChangeLogged || (f.IsKey && !f.IsSystem)))
            values[ChangeLogValues.FieldName(field)] = ChangeLogValues.Format(model, field, entry.Property(field.Property.Name).OriginalValue);
        return JsonSerializer.Serialize(values);
    }
}

/// <summary>How field names and values are stored in the change log.</summary>
public static class ChangeLogValues
{
    /// <summary>How a password appears in the log: the value is never stored.</summary>
    public const string Masked = "***";

    /// <summary>The field name in an entry: the physical one; a table extension field is prefixed with its schema.</summary>
    public static string FieldName(FieldMetadata field) => field.IsExtensionField ? $"{field.Owner.Schema}.{field.Name}" : field.Name;

    /// <summary>The entry's field in the table (including its extensions), or null if it no longer exists.</summary>
    public static FieldMetadata? FindField(TableMetadata table, string name) =>
        table.Fields.FirstOrDefault(f => FieldName(f) == name)
        ?? table.Extensions.SelectMany(e => e.Fields).FirstOrDefault(f => !f.IsSystem && FieldName(f) == name);

    /// <summary>
    /// The value as invariant text: ISO 8601 dates, decimal point, the enum member name, JSON as is,
    /// the size of a byte array, and <see cref="Masked"/> for a password field.
    /// </summary>
    public static string? Format(MetadataModel model, FieldMetadata field, object? value) =>
        value is not null && PasswordFields(model).Contains(field.Property) ? Masked : Format(field, value);

    /// <summary>The value as invariant text, without checking for passwords (row keys).</summary>
    public static string? Format(FieldMetadata field, object? value)
    {
        if (value is null) return null;
        // An enum stored as a number (a value that did not go through the property) is written the same way, by name.
        var type = Nullable.GetUnderlyingType(field.Property.PropertyType) ?? field.Property.PropertyType;
        if (type.IsEnum && value is not Enum && value is IConvertible) value = Enum.ToObject(type, value);
        return value switch
        {
            string text => text,
            bool flag => flag ? "true" : "false",
            DateTimeOffset at => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            DateTime at => at.ToString("O", CultureInfo.InvariantCulture),
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly time => time.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            JsonDocument json => json.RootElement.GetRawText(),
            byte[] bytes => $"({bytes.Length} bytes)",
            Enum member => member.ToString(),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MetadataModel, HashSet<System.Reflection.PropertyInfo>> Passwords = [];

    /// <summary>
    /// The fields some page in the model renders with the <c>Password</c> control: their value never goes to the log, only
    /// the fact that it changed. Computed once per model.
    /// </summary>
    public static HashSet<System.Reflection.PropertyInfo> PasswordFields(MetadataModel model) => Passwords.GetValue(model, m => [.. m.Pages
        .SelectMany(p => p.Layout.Columns.Concat(p.Layout.Groups.SelectMany(g => g.Fields)))
        .Where(f => f.Control == DotFoundry.Pages.FieldControl.Password)
        .Select(f => f.Property)
        // Plus [Secret] fields, whether a page renders them or not.
        .Concat(m.Tables.SelectMany(t => t.Fields).Where(f => f.IsSecret).Select(f => f.Property))]);
}
