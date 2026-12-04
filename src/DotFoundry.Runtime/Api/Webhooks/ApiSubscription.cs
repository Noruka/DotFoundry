using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Api.Webhooks;

/// <summary>Estado de una suscripción: activa, o desactivada porque su receptor lleva demasiado tiempo fallando.</summary>
public enum ApiSubscriptionStatus
{
    [Style(FieldStyle.Favorable)] Active,
    [Style(FieldStyle.Unfavorable)] Disabled,
}

/// <summary>Qué le pasó a una fila: el <c>changeType</c> del aviso.</summary>
public enum ApiChangeType
{
    Created,
    Updated,
    Deleted,
}

/// <summary>
/// Una suscripción de un cliente de la API a los cambios de un conjunto de una página API
/// (13/11/2026). Se crea, renueva y borra por <c>/{tenant}/{entorno}/api/v1.0/subscriptions</c>
/// (<see cref="SubscriptionService"/>), nunca a mano: sus filas solo se leen y se borran desde la página. Del entorno, no de
/// una empresa: la empresa va en el recurso.
/// </summary>
[Table("api_subscription", DataPerCompany = false), Caption("API Subscription")]
public class ApiSubscription : TableEntity
{
    [Key, MaxLength(36), Field("subscription_id"), Caption("Subscription Id")]
    public string SubscriptionId { get; set; } = string.Empty;

    /// <summary>El <c>client_id</c> del cliente M2M que la creó: solo él la ve y la cambia por la API.</summary>
    [MaxLength(100), Field("client_id"), Caption("Client Id")]
    public string ClientId { get; set; } = string.Empty;

    [MaxLength(2048), Field("notification_url"), Caption("Notification URL")]
    public string NotificationUrl { get; set; } = string.Empty;

    /// <summary>El conjunto suscrito, como lo escribió el cliente: <c>northwind/crm/v1.0/companies(…)/accounts</c>.</summary>
    [MaxLength(500), Field("resource"), Caption("Resource")]
    public string Resource { get; set; } = string.Empty;

    /// <summary>Lo que el cliente quiere recibir en cada aviso para reconocer que viene de aquí.</summary>
    [MaxLength(2048), Field("client_state"), Caption("Client State")]
    public string? ClientState { get; set; }

    /// <summary>
    /// La clave con la que se firma cada aviso (03/12/2026, auditoría S-08): HMAC-SHA256 en <c>X-DotFoundry-Signature</c>.
    /// Se da una sola vez, al crear la suscripción, y se guarda cifrada.
    /// </summary>
    [Secret, MaxLength(64), Field("signing_secret"), Caption("Signing Secret")]
    public string SigningSecret { get; set; } = string.Empty;

    [Field("expiration_date_time"), Caption("Expiration Date-Time")]
    public DateTimeOffset ExpirationDateTime { get; set; }

    /// <summary>La tabla de la página API (<c>esquema.tabla</c>), la que vigila <see cref="ApiChangeRecorder"/>.</summary>
    [MaxLength(250), Field("table_name"), Caption("Table")]
    public string TableName { get; set; } = string.Empty;

    /// <summary>La empresa del recurso (su nombre, como en las filas) y su <c>SystemId</c> (el <c>id</c> de la API).</summary>
    [MaxLength(30), Field("company"), Caption("Company")]
    public string Company { get; set; } = string.Empty;

    [Field("company_id"), Caption("Company Id")]
    public Guid CompanyId { get; set; }

    [Field("status"), Caption("Status")]
    public ApiSubscriptionStatus Status { get; set; }

    /// <summary>El último cambio (<see cref="ApiChange.EntryNo"/>) que ya se avisó: el siguiente aviso lleva los posteriores.</summary>
    [Field("last_entry_no"), Caption("Last Entry No.")]
    public int LastEntryNo { get; set; }

    [Field("last_notified_at"), Caption("Last Notified At")]
    public DateTimeOffset? LastNotifiedAt { get; set; }

    /// <summary>Desde cuándo falla el receptor sin interrupción; pasadas 36 horas la suscripción se desactiva.</summary>
    [Field("failing_since"), Caption("Failing Since")]
    public DateTimeOffset? FailingSince { get; set; }

    [Field("next_attempt_at"), Caption("Next Attempt At")]
    public DateTimeOffset? NextAttemptAt { get; set; }

    [Field("attempts"), Caption("Attempts")]
    public int Attempts { get; set; }

    [MaxLength(500), Field("last_error"), Caption("Last Error")]
    public string? LastError { get; set; }

    // Solo SubscriptionService crea suscripciones (después de comprobar la URL y su respuesta): no es un campo de la tabla.
    internal bool CreatedByApi;

    public override void OnInsert()
    {
        if (!CreatedByApi)
            throw new PlatformException(T("API subscriptions are created by the API clients through /api/v1.0/subscriptions."));
    }
}

/// <summary>
/// Un cambio de una fila de una tabla con suscripciones, apuntado en la misma transacción que lo produjo
/// (<see cref="ApiChangeRecorder"/>) y borrado cuando ya se avisó a todas. Es la bandeja de salida de los webhooks.
/// </summary>
[Table("api_change", DataPerCompany = false), Caption("API Change"), NoChangeLog]
public class ApiChange : TableEntity
{
    [Key, AutoIncrement, Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [MaxLength(250), Field("table_name"), Caption("Table")]
    public string TableName { get; set; } = string.Empty;

    [Field("row_id"), Caption("Row Id")]
    public Guid RowId { get; set; }

    /// <summary>La empresa de la fila; vacía en una tabla que no es por empresa.</summary>
    [MaxLength(30), Field("company"), Caption("Company")]
    public string? Company { get; set; }

    [Field("change_type"), Caption("Change Type")]
    public ApiChangeType ChangeType { get; set; }

    [Field("changed_at"), Caption("Changed At")]
    public DateTimeOffset ChangedAt { get; set; }
}

[Page(UsageCategory.Administration), Caption("API subscriptions")]
public class ApiSubscriptionList : ListPage<ApiSubscription>
{
    protected override void Build(ListBuilder<ApiSubscription> list)
    {
        list.Column(s => s.ClientId).Width(160);
        list.Column(s => s.Resource);
        list.Column(s => s.NotificationUrl);
        list.Column(s => s.Status).Control(FieldControl.Badge).Width(120);
        list.Column(s => s.ExpirationDateTime).Width(170);
        list.Column(s => s.LastNotifiedAt).Width(170);
        list.Column(s => s.LastError);
        list.CardPage<ApiSubscriptionCard>();
        list.OrderBy(s => s.ExpirationDateTime);
        list.View("Failing", v => v.Where(s => s.Attempts, ">0"));
        list.View("Disabled", v => v.Where(s => s.Status, "Disabled"));
    }
}

[Page, Caption("API Subscription")]
public class ApiSubscriptionCard : CardPage<ApiSubscription>
{
    protected override void Build(CardBuilder<ApiSubscription> card)
    {
        card.Group("General", g =>
        {
            g.Field(s => s.SubscriptionId);
            g.Field(s => s.ClientId);
            g.Field(s => s.Resource).FullWidth();
            g.Field(s => s.NotificationUrl).FullWidth();
            g.Field(s => s.Company);
            g.Field(s => s.Status).Control(FieldControl.Badge);
            g.Field(s => s.ExpirationDateTime);
        });
        card.Group("Delivery", g =>
        {
            g.Field(s => s.LastNotifiedAt);
            g.Field(s => s.LastEntryNo);
            g.Field(s => s.Attempts);
            g.Field(s => s.FailingSince);
            g.Field(s => s.NextAttemptAt);
            g.Field(s => s.LastError).Control(FieldControl.Textarea).FullWidth();
        });
    }
}

/// <summary>
/// Las suscripciones se leen de PostgreSQL y se borran desde la página, pero no se crean ni se cambian a mano: eso lo hace el
/// cliente por la API, que comprueba su URL.
/// </summary>
public sealed class ApiSubscriptionSource : TableSource<ApiSubscription>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Delete;
}
