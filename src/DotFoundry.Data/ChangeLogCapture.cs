using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Tables;

namespace DotFoundry.Data;

/// <summary>
/// Una entrada del registro de cambios ya calculada, lista para escribir (20/11/2026). La forma la escribe el runtime en
/// <c>dotfoundry.change_log_entry</c> con <c>COPY</c>, fuera de la transacción que la produjo.
/// </summary>
public sealed class ChangeLogItem
{
    public Guid EntryId { get; init; } = Guid.CreateVersion7();
    public DateTimeOffset ChangedAt { get; init; }
    public Guid UserId { get; init; }
    public string UserCode { get; init; } = string.Empty;
    public ChangeLogOrigin Origin { get; init; }
    /// <summary>La empresa de la fila; vacía en una tabla común a todas las empresas.</summary>
    public string Company { get; init; } = string.Empty;
    /// <summary>La tabla (<c>esquema.tabla</c>); la de la fila extendida si el campo lo añade una extensión de tabla.</summary>
    public string TableName { get; init; } = string.Empty;
    public Guid RecordId { get; init; }
    /// <summary>La clave de la fila en texto, <c>Caption=valor</c> separados por comas; se rellena al terminar de escribir.</summary>
    public string PrimaryKey { get; set; } = string.Empty;
    public ChangeLogType Type { get; init; }
    /// <summary>
    /// El campo (nombre físico); el de una extensión de tabla lleva delante el esquema de la extensión
    /// (<c>fabrikam.vehicle_count</c>). Vacío en una inserción o un borrado.
    /// </summary>
    public string FieldName { get; init; } = string.Empty;
    public string? OldValue { get; init; }
    public string? NewValue { get; init; }
    /// <summary>En un borrado, los valores de la fila (campo → valor) como objeto JSON.</summary>
    public string? Snapshot { get; init; }
    /// <summary>Agrupa las entradas de un mismo guardado.</summary>
    public Guid TransactionId { get; init; }
}

/// <summary>Las entradas de un guardado confirmado, con la base de datos del entorno en que hay que escribirlas.</summary>
public sealed record ChangeLogBatch(string ConnectionString, IReadOnlyList<ChangeLogItem> Items);

/// <summary>
/// La cola del registro de cambios del proceso (la implementa el runtime). El interceptor le entrega lo confirmado y ella lo
/// escribe en segundo plano, en otra conexión y otra transacción: un fallo al escribir nunca llega al guardado del usuario.
/// </summary>
public interface IChangeLogSink
{
    /// <summary>Si el modelo tiene la tabla del registro de cambios (un entorno; el plano de control, también).</summary>
    bool IsAvailable(MetadataModel model);

    /// <summary>Entrega un lote confirmado. Si la cola está llena, espera un poco antes de descartarlo al log de la aplicación.</summary>
    ValueTask EnqueueAsync(ChangeLogBatch batch, CancellationToken cancellationToken = default);
}

/// <summary>Lo que el registro de cambios lleva de un contexto: lo de cada guardado y lo guardado que espera al commit.</summary>
internal sealed class ChangeLogBuffer
{
    /// <summary>Lo del guardado en curso, aún sin escribir en PostgreSQL (la clave de una fila nueva aún no está).</summary>
    public List<(ChangeLogItem Item, TableEntity? Entity, TableMetadata Table)> Staged { get; } = [];

    /// <summary>Lo ya escrito dentro de la transacción en curso, que espera a su commit.</summary>
    public List<ChangeLogItem> Pending { get; } = [];
}

/// <summary>
/// Calcula las entradas del registro de cambios de un guardado (20/11/2026) comparando en memoria lo que EF Core ya tiene: los
/// valores originales y los actuales de cada fila. No consulta ni escribe nada. Insertar deja una entrada por fila, modificar
/// una por campo que cambió (valor anterior y nuevo) y borrar una por fila con la foto de sus campos.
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
            // La clave sale de la fila extendida: la de una compañera es su SystemId. Si no está en el contexto, sin clave.
            var keyRow = table.IsExtension ? entries.FirstOrDefault(e => e.Entity is not TableExtension && e.Entity.SystemId == entry.Entity.SystemId)?.Entity : entry.Entity;
            void Add(ChangeLogItem item) => context.ChangeLogBuffer.Staged.Add((item, keyRow, target));

            // Una extensión de tabla: sus campos son de la fila extendida. Si esta también se inserta o se borra, esa entrada
            // ya lo dice; si no, cada campo que cambia es una modificación de la fila extendida.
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
                    // La compañera nueva de una fila que ya existía: sus campos valían lo que da C# por defecto.
                    var defaults = entry.State == EntityState.Added && table.IsExtension ? Activator.CreateInstance(entry.Entity.GetType()) : null;
                    foreach (var field in table.Fields.Where(f => f.IsChangeLogged))
                    {
                        var property = entry.Property(field.Property.Name);
                        var oldValue = defaults is not null ? ChangeLogValues.Format(field, field.Property.GetValue(defaults))
                            : entry.State == EntityState.Added ? null : ChangeLogValues.Format(field, property.OriginalValue);
                        var newValue = entry.State == EntityState.Deleted ? null : ChangeLogValues.Format(field, property.CurrentValue);
                        if (string.Equals(oldValue, newValue, StringComparison.Ordinal)) continue;
                        // Se compara el valor real y se apunta enmascarado: de una contraseña solo queda que cambió.
                        if (passwords.Contains(field.Property))
                            (oldValue, newValue) = (oldValue is null ? null : ChangeLogValues.Masked, newValue is null ? null : ChangeLogValues.Masked);
                        Add(Item(ChangeLogType.Modification, ChangeLogValues.FieldName(field), oldValue, newValue));
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// Un renombrado (03/12/2026): cada campo de la clave que cambia es una modificación de la fila, con la clave nueva. Lo
    /// apunta ya listo para el commit (el renombrado no pasa por el guardado de EF Core).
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

    /// <summary>Pasa lo del guardado recién escrito a lo que espera el commit: ya se conoce la clave de las filas nuevas.</summary>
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

    /// <summary>Entrega a la cola lo que esperaba el commit.</summary>
    internal static async ValueTask FlushAsync(PlatformDbContext context, CancellationToken cancellationToken)
    {
        var buffer = context.ChangeLogBuffer;
        if (buffer.Pending.Count == 0 || context.ChangeLog is not { } sink) return;
        var items = buffer.Pending.ToList();
        buffer.Pending.Clear();
        await sink.EnqueueAsync(new ChangeLogBatch(context.Database.GetConnectionString()!, items), cancellationToken);
    }

    /// <summary>Olvida lo del guardado en curso (falló) o también lo que esperaba el commit (la transacción se revirtió).</summary>
    internal static void Discard(PlatformDbContext context, bool pending)
    {
        context.ChangeLogBuffer.Staged.Clear();
        if (pending) context.ChangeLogBuffer.Pending.Clear();
    }

    /// <summary>Quién actúa: un cliente M2M lleva el claim <c>dotfoundry:client_id</c>; sin usuario, un proceso del sistema.</summary>
    public static ChangeLogOrigin OriginOf(ICurrentUser user) =>
        user.Principal.HasClaim(c => c.Type == "dotfoundry:client_id") ? ChangeLogOrigin.ApiClient
        : user.UserId == Guid.Empty ? ChangeLogOrigin.System
        : ChangeLogOrigin.User;

    /// <summary>La clave de la fila en texto legible: <c>No.=C0001</c>, varios separados por comas (sin la empresa).</summary>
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

/// <summary>Cómo se guardan los nombres y valores de los campos en el registro de cambios.</summary>
public static class ChangeLogValues
{
    /// <summary>Cómo se ve una contraseña en el registro: el valor nunca se guarda.</summary>
    public const string Masked = "***";

    /// <summary>El nombre del campo en una entrada: el físico; el de una extensión de tabla, con su esquema delante.</summary>
    public static string FieldName(FieldMetadata field) => field.IsExtensionField ? $"{field.Owner.Schema}.{field.Name}" : field.Name;

    /// <summary>El campo de una entrada en la tabla (con sus extensiones), o null si ya no existe.</summary>
    public static FieldMetadata? FindField(TableMetadata table, string name) =>
        table.Fields.FirstOrDefault(f => FieldName(f) == name)
        ?? table.Extensions.SelectMany(e => e.Fields).FirstOrDefault(f => !f.IsSystem && FieldName(f) == name);

    /// <summary>
    /// El valor en texto invariante: fechas ISO 8601, punto decimal, el nombre del miembro de un enumerado, el JSON tal cual,
    /// el tamaño de unos bytes y <see cref="Masked"/> en un campo de contraseña.
    /// </summary>
    public static string? Format(MetadataModel model, FieldMetadata field, object? value) =>
        value is not null && PasswordFields(model).Contains(field.Property) ? Masked : Format(field, value);

    /// <summary>El valor en texto invariante, sin mirar si es una contraseña (las claves de una fila).</summary>
    public static string? Format(FieldMetadata field, object? value)
    {
        if (value is null) return null;
        // Un enumerado guardado como número (un valor que no pasó por la propiedad) se escribe igual, por su nombre.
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
    /// Los campos que alguna página del modelo pinta con el control <c>Password</c>: su valor nunca va al registro, solo que
    /// cambió. Se calcula una vez por modelo.
    /// </summary>
    public static HashSet<System.Reflection.PropertyInfo> PasswordFields(MetadataModel model) => Passwords.GetValue(model, m => [.. m.Pages
        .SelectMany(p => p.Layout.Columns.Concat(p.Layout.Groups.SelectMany(g => g.Fields)))
        .Where(f => f.Control == DotFoundry.Pages.FieldControl.Password)
        .Select(f => f.Property)
        // Y los [Secret] (03/12/2026), los pinte una página o no.
        .Concat(m.Tables.SelectMany(t => t.Fields).Where(f => f.IsSecret).Select(f => f.Property))]);
}
