using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Api.Webhooks;

/// <summary>A subscription's state: active, or disabled because its receiver has been failing for too long.</summary>
public enum ApiSubscriptionStatus
{
    [Style(FieldStyle.Favorable)] Active,
    [Style(FieldStyle.Unfavorable)] Disabled,
}

/// <summary>What happened to a row: the notification's <c>changeType</c>.</summary>
public enum ApiChangeType
{
    Created,
    Updated,
    Deleted,
}

/// <summary>
/// An API client's subscription to changes of an API page's entity set. Created, renewed and deleted through
/// <c>/{tenant}/{environment}/api/v1.0/subscriptions</c> (<see cref="SubscriptionService"/>), never by hand: its rows are
/// only read and deleted from the page. Belongs to the environment, not a company: the company is in the resource.
/// </summary>
[Table("api_subscription", DataPerCompany = false), Caption("API Subscription")]
public class ApiSubscription : TableEntity
{
    [Key, MaxLength(36), Field("subscription_id"), Caption("Subscription Id")]
    public string SubscriptionId { get; set; } = string.Empty;

    /// <summary>The <c>client_id</c> of the M2M client that created it: only that client sees and changes it through the API.</summary>
    [MaxLength(100), Field("client_id"), Caption("Client Id")]
    public string ClientId { get; set; } = string.Empty;

    [MaxLength(2048), Field("notification_url"), Caption("Notification URL")]
    public string NotificationUrl { get; set; } = string.Empty;

    /// <summary>The subscribed entity set, as the client wrote it: <c>northwind/crm/v1.0/companies(…)/accounts</c>.</summary>
    [MaxLength(500), Field("resource"), Caption("Resource")]
    public string Resource { get; set; } = string.Empty;

    /// <summary>What the client wants to receive in each notification to recognize it comes from here.</summary>
    [MaxLength(2048), Field("client_state"), Caption("Client State")]
    public string? ClientState { get; set; }

    /// <summary>
    /// The key used to sign each notification: HMAC-SHA256 in <c>X-DotFoundry-Signature</c>. It is returned only once, when
    /// the subscription is created, and stored encrypted.
    /// </summary>
    [Secret, MaxLength(64), Field("signing_secret"), Caption("Signing Secret")]
    public string SigningSecret { get; set; } = string.Empty;

    [Field("expiration_date_time"), Caption("Expiration Date-Time")]
    public DateTimeOffset ExpirationDateTime { get; set; }

    /// <summary>The API page's table (<c>schema.table</c>), the one <see cref="ApiChangeRecorder"/> watches.</summary>
    [MaxLength(250), Field("table_name"), Caption("Table")]
    public string TableName { get; set; } = string.Empty;

    /// <summary>The resource's company (its name, as in the rows) and its <c>SystemId</c> (the API <c>id</c>).</summary>
    [MaxLength(30), Field("company"), Caption("Company")]
    public string Company { get; set; } = string.Empty;

    [Field("company_id"), Caption("Company Id")]
    public Guid CompanyId { get; set; }

    [Field("status"), Caption("Status")]
    public ApiSubscriptionStatus Status { get; set; }

    /// <summary>The last change (<see cref="ApiChange.EntryNo"/>) already notified: the next notification carries later ones.</summary>
    [Field("last_entry_no"), Caption("Last Entry No.")]
    public int LastEntryNo { get; set; }

    [Field("last_notified_at"), Caption("Last Notified At")]
    public DateTimeOffset? LastNotifiedAt { get; set; }

    /// <summary>Since when the receiver has been failing without interruption; after 36 hours the subscription is disabled.</summary>
    [Field("failing_since"), Caption("Failing Since")]
    public DateTimeOffset? FailingSince { get; set; }

    [Field("next_attempt_at"), Caption("Next Attempt At")]
    public DateTimeOffset? NextAttemptAt { get; set; }

    [Field("attempts"), Caption("Attempts")]
    public int Attempts { get; set; }

    [MaxLength(500), Field("last_error"), Caption("Last Error")]
    public string? LastError { get; set; }

    // Only SubscriptionService creates subscriptions (after checking the URL and its response): this is not a table field.
    internal bool CreatedByApi;

    public override void OnInsert()
    {
        if (!CreatedByApi)
            throw new PlatformException(T("API subscriptions are created by the API clients through /api/v1.0/subscriptions."));
    }
}

/// <summary>
/// A change to a row of a table with subscriptions, recorded in the same transaction that produced it
/// (<see cref="ApiChangeRecorder"/>) and deleted once all subscriptions were notified. It is the webhooks' outbox.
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

    /// <summary>The row's company; empty for a table that is not per company.</summary>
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
/// Subscriptions are read from PostgreSQL and deleted from the page, but never created or changed by hand: the client does
/// that through the API, which checks its URL.
/// </summary>
public sealed class ApiSubscriptionSource : TableSource<ApiSubscription>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Delete;
}
