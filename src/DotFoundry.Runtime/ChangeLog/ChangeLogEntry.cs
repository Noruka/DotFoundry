using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.ChangeLog;

/// <summary>
/// Una entrada del registro de cambios (20/11/2026): qué fila de qué tabla
/// cambió, cuándo, quién y cómo. Una tabla por entorno con la empresa en una columna (las de sistema y las compartidas no
/// tienen empresa). La escribe en segundo plano <see cref="ChangeLogQueue"/> con <c>COPY</c>, nunca EF Core: desde la
/// aplicación no se inserta, ni se cambia, ni se borra (lo viejo lo quita la retención con SQL directo).
/// </summary>
[Table("change_log_entry", DataPerCompany = false), Caption("Change Log Entry"), NoChangeLog]
[Index(nameof(TableName), nameof(RecordId), nameof(ChangedAt))]
[Index(nameof(ChangedAt))]
public class ChangeLogEntry : TableEntity
{
    /// <summary>La clave: un Guid v7, ordenado por el momento en que se capturó.</summary>
    [Key]
    [Field("entry_id"), Caption("Entry ID")]
    public Guid EntryId { get; set; }

    [Field("changed_at"), Caption("Date and Time")]
    public DateTimeOffset ChangedAt { get; set; }

    [Field("user_id"), Caption("User ID")]
    public Guid UserId { get; set; }

    [MaxLength(50)]
    [Field("user_code"), Caption("User")]
    public string UserCode { get; set; } = string.Empty;

    [Field("origin"), Caption("Origin")]
    public ChangeLogOrigin Origin { get; set; }

    /// <summary>La empresa de la fila; vacío en una tabla compartida.</summary>
    [MaxLength(30)]
    [Field("company"), Caption("Company")]
    public string Company { get; set; } = string.Empty;

    /// <summary>La tabla, como <c>esquema.tabla</c>; un campo de extensión de tabla se apunta en la tabla extendida.</summary>
    [MaxLength(130)]
    [Field("table_name"), Caption("Table")]
    public string TableName { get; set; } = string.Empty;

    /// <summary>La <c>SystemId</c> de la fila: no cambia aunque cambie su clave.</summary>
    [Field("record_id"), Caption("Record ID")]
    public Guid RecordId { get; set; }

    /// <summary>La clave de la fila en texto, como <c>No.=C0001</c>.</summary>
    [MaxLength(250)]
    [Field("primary_key"), Caption("Primary Key")]
    public string PrimaryKey { get; set; } = string.Empty;

    [Field("type_of_change"), Caption("Type of Change")]
    public ChangeLogType TypeOfChange { get; set; }

    /// <summary>El campo por su nombre físico (<c>esquema.campo</c> si es de una extensión de tabla); vacío al insertar o borrar.</summary>
    [MaxLength(130)]
    [Field("field_name"), Caption("Field")]
    public string FieldName { get; set; } = string.Empty;

    [Field("old_value"), Caption("Old Value")]
    public string? OldValue { get; set; }

    [Field("new_value"), Caption("New Value")]
    public string? NewValue { get; set; }

    /// <summary>Al borrar, todos los campos de la fila (nombre físico → valor en texto invariante).</summary>
    [Field("snapshot"), Caption("Deleted Record")]
    public JsonDocument? Snapshot { get; set; }

    /// <summary>Las entradas de un mismo guardado comparten este valor.</summary>
    [Field("transaction_id"), Caption("Transaction ID")]
    public Guid TransactionId { get; set; }

    public override void OnInsert() => throw new PlatformException(T("Change log entries are written by the platform and cannot be added by hand."));

    public override void OnModify() => throw new PlatformException(T("Change log entries cannot be changed."));

    public override void OnDelete() => throw new PlatformException(T("Change log entries cannot be deleted one by one; old entries are removed by the retention period in Change Log Setup."));
}

/// <summary>La configuración del registro de cambios del entorno: cuántos días se guardan las entradas.</summary>
[Table("change_log_setup", DataPerCompany = false), Caption("Change Log Setup")]
public class ChangeLogSetup : SetupTable
{
    /// <summary>Días que se guardan las entradas; 0, para siempre. La limpieza diaria borra las más antiguas.</summary>
    [MinValue(0)]
    [Field("retention_days"), Caption("Retention Period (Days)")]
    public int RetentionDays { get; set; } = ChangeLogDefaults.RetentionDays;
}

public static class ChangeLogDefaults
{
    /// <summary>Un año, si no se configura otra cosa (plan del registro de cambios, 20/11/2026).</summary>
    public const int RetentionDays = 365;
}
