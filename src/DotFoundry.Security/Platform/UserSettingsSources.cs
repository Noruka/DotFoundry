using System.Globalization;
using Microsoft.EntityFrameworkCore;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.RoleCenters;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Platform;

/// <summary>The UI languages: the ones the platform ships translated.</summary>
public sealed class PlatformLanguageSource : TableSource<PlatformLanguage>
{
    public override Task<IReadOnlyList<PlatformLanguage>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PlatformLanguage>>([.. UserCultures.Languages.Select(l => new PlatformLanguage { Code = l, Name = UserCultures.LanguageName(l) })]);
}

/// <summary>The regions offered, each with its name in its own language.</summary>
public sealed class PlatformRegionSource : TableSource<PlatformRegion>
{
    public override Task<IReadOnlyList<PlatformRegion>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PlatformRegion>>([.. UserCultures.Regions.Select(r => new PlatformRegion { Code = r, Name = UserCultures.RegionName(r) })]);
}

/// <summary>The settings of whoever opens it: a single row, their own. Anyone signed in.</summary>
public sealed class UserSettingsSource(UserService users, ICurrentUser me, DotFoundry.Runtime.UserTimeZone zone, AccountSecurity accounts,
    DotFoundry.Runtime.Branding.InstanceBrandingService branding, RoleCenterService roleCenters, EnvironmentAccessor session, AccountPasskeys passkeys) : TableSource<UserSettings>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify;

    public override async Task<IReadOnlyList<UserSettings>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var user = await users.FindAsync(me.UserId);
        // The key is only shown during setup: once enabled it is no longer needed and is not shown again.
        var pending = user is { TwoFactorEnabled: false } ? await accounts.AuthenticatorAsync(user, UserSettingsCard.Issuer(branding)) : null;
        var inEnvironment = !session.Current.IsControlPlane;
        var profile = inEnvironment ? (await roleCenters.ListUserProfilesAsync(cancellationToken)).GetValueOrDefault(me.UserId) : null;
        return [new UserSettings
        {
            UserName = user?.Email ?? me.DisplayName, ProfileCode = profile, HasProfiles = inEnvironment, Language = UserCultures.Language(user?.Language), Region = UserCultures.Region(user?.Region),
            TimeZone = user?.TimeZone, Example = Example(user?.Language, user?.Region),
            TwoStepVerification = user?.TwoFactorEnabled == true,
            Passkeys = user is null ? 0 : (await passkeys.ListAsync(user)).Count, PasskeysAvailable = await passkeys.IsAvailableAsync(cancellationToken),
            AuthenticatorKey = pending?.Key ?? string.Empty, AuthenticatorSetup = pending?.Uri ?? string.Empty,
        }];
    }

    public override async Task<UserSettings> ModifyAsync(UserSettings row, CancellationToken cancellationToken)
    {
        if (await users.FindAsync(me.UserId) is null)
            throw new PlatformException(T("Only a signed-in user has settings."));
        await users.SetCultureAsync(me.UserId, string.IsNullOrWhiteSpace(row.Language) ? null : row.Language, string.IsNullOrWhiteSpace(row.Region) ? null : row.Region);
        await users.SetTimeZoneAsync(me.UserId, row.TimeZone);
        if (!session.Current.IsControlPlane)
        {
            var profile = string.IsNullOrWhiteSpace(row.ProfileCode) ? null : row.ProfileCode.Trim();
            if (profile != (await roleCenters.ListUserProfilesAsync(cancellationToken)).GetValueOrDefault(me.UserId))
                await roleCenters.SetUserProfileAsync(me.UserId, profile, cancellationToken);
        }
        // The time zone applies to this session right away; language and region with "Apply" (reload with the culture
        // cookie).
        zone.Preferred = string.IsNullOrWhiteSpace(row.TimeZone) ? null : row.TimeZone.Trim();
        return (await ReadAsync(TableSourceQuery.All, cancellationToken))[0];
    }

    /// <summary>A date and an amount in the region (or the language's, or the current one).</summary>
    internal static string Example(string? language, string? region)
    {
        var culture = UserCultures.Region(region) is { } r ? CultureInfo.GetCultureInfo(r)
            : UserCultures.Language(language) is { } l ? CultureInfo.GetCultureInfo(UserCultures.RegionFor(l))
            : CultureInfo.CurrentCulture;
        var now = DateTime.Now;
        return string.Join(" · ", now.ToString("D", culture), now.ToString("t", culture), 1234567.89m.ToString("N2", culture));
    }
}

/// <summary>The passkeys of whoever opens "My passkeys": renamed and removed here, added on the account screen.</summary>
public sealed class MyPasskeySource(UserService users, ICurrentUser me, AccountPasskeys passkeys) : TableSource<MyPasskey>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify | TableOperations.Delete;

    public override async Task<IReadOnlyList<MyPasskey>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => await users.FindAsync(me.UserId) is { } user
            ? [.. (await passkeys.ListAsync(user)).Select(p => new MyPasskey { Id = p.Id, Name = p.Name, CreatedAt = p.CreatedAt, BackedUp = p.BackedUp })]
            : [];

    public override async Task<MyPasskey> ModifyAsync(MyPasskey row, CancellationToken cancellationToken)
    {
        await passkeys.RenameAsync(await MeAsync(), row.Id, row.Name);
        return row;
    }

    public override async Task DeleteAsync(MyPasskey row, CancellationToken cancellationToken)
        => await passkeys.RemoveAsync(await MeAsync(), row.Id);

    private async Task<Model.AppUser> MeAsync()
        => await users.FindAsync(me.UserId) ?? throw new PlatformException(T("Only a signed-in user has settings."));
}
