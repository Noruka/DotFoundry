using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Telemetry;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Platform;

/// <summary>A publisher telemetry endpoint an extension declares, with whether platform staff allow sending to it.</summary>
[Table("platform_extension_telemetry", Type = TableType.Virtual), Caption("Extension telemetry")]
public class PlatformExtensionTelemetry : TableEntity
{
    [Key, Field("id"), Caption("ID")]
    public Guid Id { get; set; }

    [MaxLength(128), Field("extension_id"), Caption("Extension")]
    public string ExtensionId { get; set; } = string.Empty;

    [MaxLength(250), Field("extension_name"), Caption("Name")]
    public string ExtensionName { get; set; } = string.Empty;

    [MaxLength(500), Field("endpoint"), Caption("Publisher endpoint")]
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>The names of the headers sent with each export; their values are not shown.</summary>
    [MaxLength(250), Field("headers"), Caption("Headers")]
    public string? Headers { get; set; }

    /// <summary>The environments where an installed version declares this endpoint.</summary>
    [MaxLength(2000), Field("environments"), Caption("Environments")]
    public string? Environments { get; set; }

    [Field("send_to_publisher"), Caption("Send to publisher")]
    public bool SendToPublisher { get; set; }

    [Field("last_sent_at"), Caption("Last sent")]
    public DateTimeOffset? LastSentAt { get; set; }
}

/// <summary>An event recently sent to a publisher endpoint by this process.</summary>
[Table("platform_sent_telemetry_event", Type = TableType.Virtual), Caption("Sent telemetry event")]
public class PlatformSentTelemetryEvent : TableEntity
{
    [Key, Field("telemetry_id"), Caption("Telemetry")]
    public Guid TelemetryId { get; set; }

    [Key, Field("no"), Caption("No.")]
    public int No { get; set; }

    [Field("sent_at"), Caption("Sent")]
    public DateTimeOffset SentAt { get; set; }

    [MaxLength(64), Field("event_id"), Caption("Event")]
    public string EventId { get; set; } = string.Empty;

    [MaxLength(20), Field("severity"), Caption("Severity")]
    public string Severity { get; set; } = string.Empty;

    [MaxLength(2000), Field("message"), Caption("Message")]
    public string Message { get; set; } = string.Empty;

    /// <summary>Every attribute as the publisher received it.</summary>
    [MaxLength(4000), Field("attributes"), Caption("Attributes")]
    public string Attributes { get; set; } = string.Empty;
}

/// <summary>
/// "Extension telemetry": the publisher endpoints the installed extensions declare. Nothing is sent to a publisher until
/// platform staff allow it here; a version that declares another endpoint needs a new permission.
/// </summary>
[Page(UsageCategory.Administration), Caption("Extension telemetry"), AdminCenterPage]
public class PlatformExtensionTelemetryList : ListPage<PlatformExtensionTelemetry>
{
    protected override void Build(ListBuilder<PlatformExtensionTelemetry> list)
    {
        list.Column(t => t.ExtensionId).Width(220);
        list.Column(t => t.Endpoint).Width(320);
        list.Column(t => t.SendToPublisher).Width(150);
        list.Column(t => t.LastSentAt).Width(180);
        list.Column(t => t.Environments);
        list.CardPage<PlatformExtensionTelemetryCard>();
        list.OrderBy(t => t.ExtensionId);
    }
}

[Page, Caption("Extension telemetry"), AdminCenterPage]
public class PlatformExtensionTelemetryCard : CardPage<PlatformExtensionTelemetry>
{
    protected override void Build(CardBuilder<PlatformExtensionTelemetry> card)
    {
        card.Group("General", g =>
        {
            g.Description("The publisher receives the extension's own events and the platform's signals about it, with the user, the company and the environment only as hashes and without error messages. The instance's own endpoint always receives everything.");
            g.Field(t => t.ExtensionId).ReadOnly();
            g.Field(t => t.ExtensionName).ReadOnly();
            g.Field(t => t.Endpoint).ReadOnly();
            g.Field(t => t.Headers).ReadOnly();
            g.Field(t => t.Environments).ReadOnly();
            g.Field(t => t.SendToPublisher).Help("Allows sending this extension's telemetry to this endpoint, from every environment. Every process applies a change within half a minute.");
            g.Field(t => t.LastSentAt).ReadOnly();
        });
        card.Part<PlatformSentTelemetryEventPart>().Caption("Recently sent").Link<PlatformSentTelemetryEvent>(e => e.TelemetryId, t => t.Id);
    }
}

/// <summary>What this process sent to the publisher lately, newest first.</summary>
[Page, Caption("Recently sent"), AdminCenterPage]
public class PlatformSentTelemetryEventPart : ListPartPage<PlatformSentTelemetryEvent>
{
    protected override void Build(ListBuilder<PlatformSentTelemetryEvent> list)
    {
        list.Column(e => e.SentAt).Width(180);
        list.Column(e => e.EventId).Width(110);
        list.Column(e => e.Severity).Width(110);
        list.Column(e => e.Message).Width(320);
        list.Column(e => e.Attributes);
        list.OrderBy(e => e.No);
    }
}

/// <summary>The endpoints of the extensions installed in this process's environments plus those staff already decided on. Staff only.</summary>
public sealed class PlatformExtensionTelemetrySource(EnvironmentRegistry registry, ExtensionTelemetrySettings settings, ExtensionTelemetry telemetry,
    IAdminCenterAccess access, ICurrentUser user) : TableSource<PlatformExtensionTelemetry>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify;

    public override bool CanAccess(ICurrentUser user) => access.Scope(user).IsStaff;

    public override async Task<IReadOnlyList<PlatformExtensionTelemetry>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var rows = await RowsAsync(registry, settings, telemetry, cancellationToken);
        return query.TryGet<Guid>(nameof(PlatformExtensionTelemetry.Id), out var id) ? [.. rows.Where(r => r.Id == id)] : rows;
    }

    public override async Task<PlatformExtensionTelemetry> ModifyAsync(PlatformExtensionTelemetry row, CancellationToken cancellationToken)
    {
        access.Scope(user).RequireStaff();
        await settings.SaveAsync(row.ExtensionId, row.Endpoint, row.SendToPublisher, cancellationToken);
        return (await RowsAsync(registry, settings, telemetry, cancellationToken)).First(r => r.Id == row.Id);
    }

    /// <summary>The rows, one per extension and endpoint.</summary>
    internal static async Task<List<PlatformExtensionTelemetry>> RowsAsync(EnvironmentRegistry registry, ExtensionTelemetrySettings settings, ExtensionTelemetry telemetry,
        CancellationToken cancellationToken)
    {
        var rows = new Dictionary<(string, string), PlatformExtensionTelemetry>();
        foreach (var environment in registry.Environments.Where(e => !e.IsControlPlane).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            foreach (var extension in environment.Models.Current.Extensions)
            {
                if (extension.Telemetry is not { } endpoint) continue;
                var row = Row(rows, extension.Id, endpoint.ToString());
                row.ExtensionName = extension.Name;
                row.Headers = extension.TelemetryHeaders.Count == 0 ? null : string.Join(", ", extension.TelemetryHeaders.Keys);
                row.Environments = row.Environments is null ? environment.Name : $"{row.Environments}, {environment.Name}";
            }
        }
        foreach (var setting in await settings.ListAsync(cancellationToken))
            Row(rows, setting.ExtensionId, setting.Endpoint).SendToPublisher = setting.SendToPublisher;
        foreach (var row in rows.Values)
            row.LastSentAt = telemetry.Recent(row.ExtensionId, row.Endpoint).FirstOrDefault()?.At;
        return [.. rows.Values];
    }

    private static PlatformExtensionTelemetry Row(Dictionary<(string, string), PlatformExtensionTelemetry> rows, string extensionId, string endpoint)
    {
        if (!rows.TryGetValue((extensionId, endpoint), out var row))
            rows[(extensionId, endpoint)] = row = new PlatformExtensionTelemetry { Id = IdOf(extensionId, endpoint), ExtensionId = extensionId, ExtensionName = extensionId, Endpoint = endpoint };
        return row;
    }

    /// <summary>A stable id for an extension and endpoint, so the address of its card does not change.</summary>
    internal static Guid IdOf(string extensionId, string endpoint) => new(MD5.HashData(Encoding.UTF8.GetBytes(extensionId.ToLowerInvariant() + "\n" + endpoint)));
}

/// <summary>The events this process sent lately to one publisher endpoint. Staff only.</summary>
public sealed class PlatformSentTelemetryEventSource(EnvironmentRegistry registry, ExtensionTelemetrySettings settings, ExtensionTelemetry telemetry,
    IAdminCenterAccess access) : TableSource<PlatformSentTelemetryEvent>
{
    public override TableOperations Operations => TableOperations.Read;

    public override bool CanAccess(ICurrentUser user) => access.Scope(user).IsStaff;

    public override async Task<IReadOnlyList<PlatformSentTelemetryEvent>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        if (!query.TryGet<Guid>(nameof(PlatformSentTelemetryEvent.TelemetryId), out var id)) return [];
        var row = (await PlatformExtensionTelemetrySource.RowsAsync(registry, settings, telemetry, cancellationToken)).FirstOrDefault(r => r.Id == id);
        if (row is null) return [];
        var no = 0;
        return [.. telemetry.Recent(row.ExtensionId, row.Endpoint).Select(e => new PlatformSentTelemetryEvent
        {
            TelemetryId = id, No = ++no, SentAt = e.At, EventId = e.EventId, Severity = e.Severity.ToString(), Message = e.Message,
            Attributes = e.Attributes.Length > 4000 ? e.Attributes[..4000] : e.Attributes,
        })];
    }
}
