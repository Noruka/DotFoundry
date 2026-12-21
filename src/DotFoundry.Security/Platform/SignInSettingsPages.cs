using System.ComponentModel.DataAnnotations;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Platform;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.Tables;

namespace DotFoundry.Security.Platform;

/// <summary>The instance's sign-in settings, as the Admin center shows them.</summary>
[Table("platform_sign_in_settings", Type = TableType.Virtual), Caption("Sign-in Settings")]
public class PlatformSignInSettings : SetupTable
{
    [Field("allow_password_reset"), Caption("Allow Password Reset")]
    public bool AllowPasswordReset { get; set; } = true;

    [MinValue(SignInSettingsService.MinResetMinutes), MaxValue(SignInSettingsService.MaxResetMinutes), Field("reset_link_minutes"), Caption("Reset Link Valid (Minutes)")]
    public int ResetLinkMinutes { get; set; } = 30;

    [MinValue(SignInSettingsService.MinWelcomeHours), MaxValue(SignInSettingsService.MaxWelcomeHours), Field("welcome_link_hours"), Caption("Welcome Link Valid (Hours)")]
    public int WelcomeLinkHours { get; set; } = 24;

    [Field("allow_passkeys"), Caption("Allow Passkeys")]
    public bool AllowPasskeys { get; set; } = true;

    [Field("require_staff_two_factor"), Caption("Require Two-Step Verification for Staff")]
    public bool RequireStaffTwoFactor { get; set; }

    [Field("require_provider_mfa"), Caption("Require a Second Factor at the Provider")]
    public bool RequireProviderMfa { get; set; }

    [MaxLength(200), Field("accepted_amr"), Caption("Accepted Methods (amr)")]
    public string AcceptedAmr { get; set; } = SignInSettings.DefaultAcceptedAmr;

    [MinValue(1), MaxValue(SignInSettingsService.MaxCredentialDays), Field("max_credential_days"), Caption("Max. API Credential Lifetime (Days)")]
    public int MaxCredentialDays { get; set; } = 730;

    [Field("external_sign_in"), Caption("External Sign-in")]
    public bool ExternalSignIn { get; set; }
}

/// <summary>"Sign-in Settings": password reset, passkeys, two-step verification and API credential lifetimes.</summary>
[Page(UsageCategory.Administration), Caption("Sign-in Settings"), AdminCenterPage]
public class PlatformSignInSettingsCard : SetupPage<PlatformSignInSettings>
{
    protected override void Build(CardBuilder<PlatformSignInSettings> card)
    {
        card.Group("Passwords", g =>
        {
            g.Visible(e => !e.ExternalSignIn);
            g.Description("How people who sign in with a password of this instance recover it. The emails use the instance email and its templates.");
            g.Field(e => e.AllowPasswordReset).Help("Offers \"Forgot your password?\" on the sign-in screen. Administrators can always send a reset link from the user's card.");
            g.Field(e => e.ResetLinkMinutes).Help("How long a password reset link works. A link is single-use either way.");
            g.Field(e => e.WelcomeLinkHours).Help("How long the link in the welcome email of a new user works.");
        });
        card.Group("Passkeys and two-step verification", g =>
        {
            g.Visible(e => !e.ExternalSignIn);
            g.Field(e => e.AllowPasskeys).Help("Lets users add passkeys and sign in with them. While it is off, existing passkeys are kept but not accepted.");
            g.Field(e => e.RequireStaffTwoFactor).Help("Administrators and technicians without two-step verification set it up on the sign-in screen before going on. A passkey counts as two-step verification.");
        });
        card.Group("External provider", g =>
        {
            g.Visible(e => e.ExternalSignIn);
            g.Description("Sign-in goes through an external OpenID Connect provider, which handles passwords and second factors.");
            g.Field(e => e.RequireProviderMfa).Help("Refuses the sign-in unless the provider's token says a second factor was used (the amr claim).");
            g.Field(e => e.AcceptedAmr).FullWidth().Help("The amr values that count as a second factor, separated by commas. The defaults cover most providers.");
        });
        card.Group("API clients", g =>
        {
            g.Field(e => e.MaxCredentialDays).Help("The longest lifetime a new API client credential can have. Existing credentials keep their expiry.");
        });
    }
}

/// <summary>The sign-in settings: only platform staff see and change them.</summary>
public sealed class PlatformSignInSettingsSource(SignInSettingsService settings, IAdminCenterAccess access, ICurrentUser user, PlatformIdentityOptions? identity = null)
    : TableSource<PlatformSignInSettings>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Modify;

    public override bool CanAccess(ICurrentUser user) => access.Scope(user).IsStaff;

    public override async Task<IReadOnlyList<PlatformSignInSettings>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => [Row(await settings.GetAsync(cancellationToken))];

    public override async Task<PlatformSignInSettings> ModifyAsync(PlatformSignInSettings row, CancellationToken cancellationToken)
    {
        access.Scope(user).RequireStaff();
        var saved = await settings.SaveAsync(s =>
        {
            s.AllowPasswordReset = row.AllowPasswordReset;
            s.ResetLinkMinutes = row.ResetLinkMinutes;
            s.WelcomeLinkHours = row.WelcomeLinkHours;
            s.AllowPasskeys = row.AllowPasskeys;
            s.RequireStaffTwoFactor = row.RequireStaffTwoFactor;
            s.RequireProviderMfa = row.RequireProviderMfa;
            s.AcceptedAmr = row.AcceptedAmr ?? string.Empty;
            s.MaxCredentialDays = row.MaxCredentialDays;
        }, cancellationToken);
        return Row(saved);
    }

    private PlatformSignInSettings Row(SignInSettings s) => new()
    {
        AllowPasswordReset = s.AllowPasswordReset,
        ResetLinkMinutes = s.ResetLinkMinutes,
        WelcomeLinkHours = s.WelcomeLinkHours,
        AllowPasskeys = s.AllowPasskeys,
        RequireStaffTwoFactor = s.RequireStaffTwoFactor,
        RequireProviderMfa = s.RequireProviderMfa,
        AcceptedAmr = s.AcceptedAmr,
        MaxCredentialDays = s.MaxCredentialDays,
        ExternalSignIn = identity?.ExternalSignIn ?? false,
    };
}
