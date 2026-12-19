using System.ComponentModel.DataAnnotations;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensions;
using DotFoundry.Runtime.Extensions.Development;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

/// <summary>A developer token in the admin center: a virtual table over the control plane's <see cref="ControlPlane.DeveloperToken"/>.</summary>
[Table("platform_developer_token", Type = TableType.Virtual), Caption("Developer Token")]
public class PlatformDeveloperToken : TableEntity
{
    [MaxLength(100), Field("description"), Caption("Description")]
    public string Description { get; set; } = string.Empty;

    [MaxLength(100), Field("user_name"), Caption("User")]
    public string UserName { get; set; } = string.Empty;

    [MaxLength(40), Field("customer_code"), Caption("Organization")]
    public string CustomerCode { get; set; } = string.Empty;

    [MaxLength(40), Field("environment"), Caption("Environment")]
    public string Environment { get; set; } = string.Empty;

    [MaxLength(20), Field("prefix"), Caption("Starts with")]
    public string Prefix { get; set; } = string.Empty;

    [Field("expires_at"), Caption("Expires")]
    public DateTimeOffset ExpiresAt { get; set; }

    [Field("last_used_at"), Caption("Last used")]
    public DateTimeOffset? LastUsedAt { get; set; }
}

/// <summary>
/// The tokens <c>dotnet dotfoundry publish</c> got by signing in through the browser, to upload and install extensions
/// in a sandbox from a developer's machine. Super administrators only: deleting one signs that machine out.
/// </summary>
[Page(UsageCategory.Administration), Caption("Developer tokens"), AdminCenterPage]
public class PlatformDeveloperTokenList : ListPage<PlatformDeveloperToken>
{
    protected override void Build(ListBuilder<PlatformDeveloperToken> list)
    {
        list.Column(t => t.Description);
        list.Column(t => t.Environment).Width(180);
        list.Column(t => t.CustomerCode).Width(160);
        list.Column(t => t.UserName).Width(180);
        list.Column(t => t.Prefix).Width(150);
        list.Column(t => t.ExpiresAt).Width(170);
        list.Column(t => t.LastUsedAt).Width(170);
        list.OrderBy(t => t.ExpiresAt);
    }
}

/// <summary>The developer tokens: super administrators see all of them and delete any; nobody else gets in.</summary>
public sealed class PlatformDeveloperTokenSource(DeveloperTokens tokens, IAdminCenterAccess access, ICurrentUser user) : TableSource<PlatformDeveloperToken>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => access.Scope(user).Level == AdminCenterLevel.Super;

    public override async Task<IReadOnlyList<PlatformDeveloperToken>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        RequireSuper(access, user);
        return [.. (await tokens.ListAsync(cancellationToken)).Select(t => new PlatformDeveloperToken
        {
            SystemId = t.SystemId, Description = t.Description, UserName = t.UserName, CustomerCode = t.CustomerCode, Environment = t.Environment,
            Prefix = t.Prefix + "…", ExpiresAt = t.ExpiresAt, LastUsedAt = t.LastUsedAt,
            SystemCreatedAt = t.SystemCreatedAt, SystemModifiedAt = t.SystemModifiedAt,
        })];
    }

    public override async Task DeleteAsync(PlatformDeveloperToken row, CancellationToken cancellationToken)
    {
        RequireSuper(access, user);
        await tokens.DeleteAsync(row.SystemId, cancellationToken);
    }

    internal static void RequireSuper(IAdminCenterAccess access, ICurrentUser user)
    {
        if (access.Scope(user).Level != AdminCenterLevel.Super)
            throw new PermissionDeniedException(T("Only platform administrators publish extensions: an extension is code that runs with the rights of the platform.")
                + $" ({ExtensionSecurityErrors.AdministratorsOnly})");
    }
}
