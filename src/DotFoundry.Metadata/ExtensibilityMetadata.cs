using System.Reflection;
using DotFoundry.Extensions;
using DotFoundry.Globalization;

namespace DotFoundry.Metadata;

public sealed record ExtensionMetadata(string Id, string Name, string Schema, Version Version, Assembly Assembly, IReadOnlyList<ExtensionDependency> Dependencies)
{
    /// <summary>The extension's own icons (<c>Icons/*.svg</c>), sanitized, by file name.</summary>
    public IReadOnlyDictionary<string, ExtensionIcon> Icons { get; init; } = new Dictionary<string, ExtensionIcon>();

    /// <summary>The publisher's telemetry endpoint (<c>ExtensionAttribute.Telemetry</c>), or null if it declares none.</summary>
    public Uri? Telemetry { get; init; }

    /// <summary>The headers for <see cref="Telemetry"/> (<c>ExtensionAttribute.TelemetryHeaders</c>), by name.</summary>
    public IReadOnlyDictionary<string, string> TelemetryHeaders { get; init; } = new Dictionary<string, string>();
}

/// <summary>The extensibility parts of the model, grouped to keep the constructor short.</summary>
public sealed record ExtensibilityMetadata(
    IReadOnlyList<SubscriberMetadata> Subscribers,
    IReadOnlyList<LifecycleMetadata> Lifecycles,
    IReadOnlyList<JobMetadata> Jobs,
    IReadOnlyList<PermissionSetMetadata> PermissionSets,
    IReadOnlyList<StartupMetadata> Startups,
    IReadOnlyList<(string Schema, string Name)> RemovedTables)
{
    public static ExtensibilityMetadata Empty { get; } = new([], [], [], [], [], []);
}

/// <summary>
/// A validated event subscriber: the method, the declaring class (created through dependency injection if the method is not
/// static), the event (a table event with its table and optionally its field, or an integration event with the event
/// type) and how each parameter is filled.
/// </summary>
public sealed record SubscriberMetadata(
    MethodInfo Method,
    Type TargetType,
    ExtensionMetadata Extension,
    Type? TableType,
    Events.TableEvent? Event,
    string? Field,
    Type? EventType,
    IReadOnlyList<SubscriberParameter> Parameters,
    Type? PageType = null,
    string? ActionName = null,
    Events.ActionEvent? ActionEvent = null)
{
    /// <summary>Whether it runs protected (<see cref="Events.EventSubscriberAttribute.Isolated"/>).</summary>
    public bool Isolated { get; init; }
}

/// <summary>What each subscriber parameter receives.</summary>
public enum SubscriberParameter
{
    /// <summary>The row of the table event.</summary>
    Record,
    /// <summary>The integration event object.</summary>
    Event,
    /// <summary>The name of the validated field (<c>OnAfterValidate</c>).</summary>
    FieldName,
    Data,
    User,
    CancellationToken,
    /// <summary>A service, resolved through dependency injection.</summary>
    Service,
    /// <summary>The selection of the subscribed action (<c>IQueryable&lt;T&gt;</c>).</summary>
    Selection,
    /// <summary>The <c>ActionContext</c> of the subscribed action.</summary>
    ActionContext,
}

/// <summary>An extension's install and upgrade step.</summary>
public sealed record LifecycleMetadata(Type ClrType, ExtensionMetadata Extension);

/// <summary>A job declared by an extension; <see cref="Id"/> is unique across the platform (<c>extension:name</c>).</summary>
public sealed record JobMetadata(Type ClrType, string Name, string Caption, string? Cron, bool PerCompany, ExtensionMetadata Extension, int TimeoutMinutes = 60)
{
    private readonly string _caption = Caption;

    /// <summary>The caption in the user's language (<see cref="Translations"/>); <see cref="SourceCaption"/> is the one in code.</summary>
    public string Caption { get => Translations.Of(ClrType.Assembly, _caption); init => _caption = value; }

    /// <summary>The caption in code, in English: the key for translations and addresses.</summary>
    public string SourceCaption => _caption;

    public string Id => $"{Extension.Id}:{Name}";

    /// <summary>The parameters declared with <c>[JobParameter]</c>.</summary>
    public IReadOnlyList<JobParameterMetadata> Parameters { get; init; } = [];

    /// <summary>Initial values for new job queue entries: attempts, delay between them and category.</summary>
    public int MaxAttempts { get; init; } = 1;

    public int RerunDelaySeconds { get; init; } = 60;

    public string? Category { get; init; }
}

/// <summary>A job parameter (<c>[JobParameter]</c>).</summary>
public sealed record JobParameterMetadata(string Name, bool Required, string? Description);

/// <summary>A permission set declared in code, resolved against the model's tables and pages.</summary>
public sealed record PermissionSetMetadata(
    Type ClrType,
    string Code,
    string Name,
    ExtensionMetadata Extension,
    IReadOnlyList<(TableMetadata Table, Security.TablePermission Permission)> Tables,
    IReadOnlyList<PageMetadata> Pages)
{
    /// <summary>The reports it allows to run.</summary>
    public IReadOnlyList<ReportMetadata> Reports { get; init; } = [];

    /// <summary>Indirect permissions per table.</summary>
    public IReadOnlyList<(TableMetadata Table, Security.TablePermission Permission)> Indirect { get; init; } = [];
}

/// <summary>A class that registers its extension's services.</summary>
public sealed record StartupMetadata(Type ClrType, ExtensionMetadata Extension);
