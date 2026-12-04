using DotFoundry.Tables;

namespace DotFoundry.Extensions;

/// <summary>
/// An extension's install and upgrade logic in a single class: an extension declares at most one, deriving from this.
/// The framework runs it when the extension is first installed (<see cref="OnInstallAsync"/> and, for each company in the
/// environment, <see cref="OnInstallPerCompanyAsync"/>), when a new company is created (<see cref="OnInstallPerCompanyAsync"/>
/// of every installed extension) and when a higher version is installed (<see cref="OnUpgradeAsync"/> and
/// <see cref="OnUpgradePerCompanyAsync"/>). Each method runs in its own transaction; if it throws, the install or upgrade
/// fails and is logged. The class is created through dependency injection.
/// </summary>
public abstract class ExtensionLifecycle
{
    /// <summary>Once per environment, on first install: data shared by all companies.</summary>
    public virtual Task OnInstallAsync(LifecycleContext context) => Task.CompletedTask;

    /// <summary>Once per company, on first install and when a company is created: initial data, setup tables.</summary>
    public virtual Task OnInstallPerCompanyAsync(LifecycleContext context) => Task.CompletedTask;

    /// <summary>Once per environment, when moving to a higher version: move data out of <see cref="ObsoletedAttribute"/> fields.</summary>
    public virtual Task OnUpgradeAsync(UpgradeContext context) => Task.CompletedTask;

    /// <summary>Once per company, when moving to a higher version.</summary>
    public virtual Task OnUpgradePerCompanyAsync(UpgradeContext context) => Task.CompletedTask;
}

/// <summary>What an install step receives: the environment data (filtered by company, if any) and the version being installed.</summary>
public class LifecycleContext
{
    public LifecycleContext(IDataContext data, string? company, Version version, CancellationToken cancellationToken)
    {
        Data = data;
        Company = company;
        Version = version;
        CancellationToken = cancellationToken;
    }

    /// <summary>Queries and changes in the step's transaction; saved when the method finishes.</summary>
    public IDataContext Data { get; }

    /// <summary>The step's company, or null for per-environment steps.</summary>
    public string? Company { get; }

    /// <summary>The extension version being installed.</summary>
    public Version Version { get; }

    public CancellationToken CancellationToken { get; }
}

/// <summary>What an upgrade step receives: additionally, the previous version and the upgrade tags.</summary>
public sealed class UpgradeContext : LifecycleContext
{
    private readonly IUpgradeTags _tags;

    public UpgradeContext(IDataContext data, string? company, Version version, Version fromVersion, IUpgradeTags tags, CancellationToken cancellationToken)
        : base(data, company, version, cancellationToken)
    {
        FromVersion = fromVersion;
        _tags = tags;
    }

    /// <summary>The version that was installed.</summary>
    public Version FromVersion { get; }

    /// <summary>
    /// Whether the step with that tag already ran (in this company, or in the environment for a per-environment step): an
    /// idempotent step checks the tag, does its work and sets it.
    /// </summary>
    public Task<bool> HasTagAsync(string tag) => _tags.HasAsync(tag, Company, CancellationToken);

    /// <summary>Marks the tag as done; saved in the step's transaction.</summary>
    public Task SetTagAsync(string tag) => _tags.SetAsync(tag, Company, CancellationToken);
}

/// <summary>An extension's upgrade tags; implemented by the platform.</summary>
public interface IUpgradeTags
{
    Task<bool> HasAsync(string tag, string? company, CancellationToken cancellationToken = default);
    Task SetAsync(string tag, string? company, CancellationToken cancellationToken = default);
}
