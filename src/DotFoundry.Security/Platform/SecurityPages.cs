using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Platform;
using DotFoundry.Runtime;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Platform;

// ---- Users ----

/// <summary>
/// The environment's users: the members of its organization and anyone else who has entered it (platform staff), with
/// the roles they have in this environment or in the whole organization. Adding one here makes the person a member (and creates them if they do not exist, except when
/// organizations come from the identity provider).
/// </summary>
[Page(UsageCategory.Administration), Caption("Users")]
public class PlatformUserList : ListPage<PlatformUser>
{
    protected override void Build(ListBuilder<PlatformUser> list)
    {
        list.Column(u => u.Email).Control(FieldControl.Email).Width(260);
        list.Column(u => u.DisplayName);
        list.Column(u => u.UserCode).Width(150);
        list.Column(u => u.Roles).Width(180);
        list.Column(u => u.IsMember).Width(100);
        list.Column(u => u.OrganizationRole).Width(140);
        list.Column(u => u.ProfileCode).Width(160);
        list.Column(u => u.Locked).Width(100);
        list.CardPage<PlatformUserCard>();
        list.OrderBy(u => u.Email);
        list.View("Locked", v => v.Where(u => u.Locked, "Yes"));
    }

    [PageAction("Roles", Icon = Icon.Shield, Area = ActionArea.Related)]
    public void Roles(ActionContext<PlatformUser> context) => context.Open<PlatformRoleList>();
}

[Page(DelayedInsert = true), Caption("User")]
public class PlatformUserCard : CardPage<PlatformUser>
{
    protected override void Build(CardBuilder<PlatformUser> card)
    {
        card.Group("General", g =>
        {
            g.Description("Without a password, the person gets an email to choose one if the instance email is set up; otherwise they cannot sign in until a password is set.");
            g.Field(u => u.Email).Control(FieldControl.Email).Editable<PlatformUser>(_ => false);
            g.Field(u => u.DisplayName);
            g.Field(u => u.UserCode).Help("How the user appears in records and in %me filters. Empty: one is proposed from the e-mail.");
            g.Field(u => u.Password).Control(FieldControl.Password).Help("Write a new password to set it. It is never shown.").Visible<PlatformUser>(u => !u.SignsInExternally);
            g.Field(u => u.Locked).Help("A locked user cannot sign in and their open sessions end.");
        });
        card.Group("Preferences", g =>
        {
            g.Field(u => u.ProfileCode).Help("The role center the user lands on in this environment. Empty: the default profile.");
            g.Field(u => u.Language);
            g.Field(u => u.Region);
        });
        card.Part<PlatformUserRolePart>().Caption("Roles").Link<PlatformUserRole>(r => r.UserId, u => u.SystemId);
        card.NewDialog(u => u.Email, u => u.DisplayName, u => u.UserCode, u => u.Password);
    }

    [PageAction("Send password reset link", Icon = Icon.Mail, Visible = nameof(SignsInLocally),
        Tooltip = "Emails the person a link to choose a new password. It works once and expires in 30 minutes.")]
    public async Task SendResetLink(PlatformUser user, ActionContext<PlatformUser> context, TableSource<PlatformUser> source, CancellationToken cancellationToken)
    {
        await ((PlatformUserSource)source).SendResetLinkAsync(user.SystemId, cancellationToken);
        context.Message(T("A link to choose a new password is on its way to {0}.", user.Email));
    }

    [PageAction("Remove all passkeys", Icon = Icon.Fingerprint, Visible = nameof(SignsInLocally), Destructive = true,
        Confirm = "The person can no longer sign in with the passkeys they have; their password still works.")]
    public async Task RemovePasskeys(PlatformUser user, ActionContext<PlatformUser> context, TableSource<PlatformUser> source)
        => context.Message(T("{0} passkeys removed.", await ((PlatformUserSource)source).RemovePasskeysAsync(user.SystemId)));

    public bool SignsInLocally(PlatformUser user) => !user.SignsInExternally;
}

[Page(DelayedInsert = true), Caption("Roles")]
public class PlatformUserRolePart : ListPartPage<PlatformUserRole>
{
    protected override void Build(ListBuilder<PlatformUserRole> list)
    {
        list.Column(r => r.RoleName);
        list.Column(r => r.Scope).Width(160).Help("Environment: only in this environment. Organization: in every environment of the organization.");
        list.OrderBy(r => r.RoleName);
    }
}

// ---- Roles ----

/// <summary>The roles: each one groups permission sets and is assigned to users and API clients.</summary>
[Page(UsageCategory.Administration), Caption("Roles")]
public class PlatformRoleList : ListPage<PlatformRole>
{
    protected override void Build(ListBuilder<PlatformRole> list)
    {
        list.Column(r => r.Name).Width(200);
        list.Column(r => r.Description);
        list.Column(r => r.PermissionSets).Width(240);
        list.Column(r => r.Users).Width(100);
        list.Column(r => r.Clients).Width(110);
        list.Column(r => r.CustomerCode).Width(160);
        list.Column(r => r.IsSystem).Width(100);
        list.CardPage<PlatformRoleCard>();
        list.OrderBy(r => r.Name);
    }

    [PageAction("Permission sets", Icon = Icon.KeyRound, Area = ActionArea.Related)]
    public void PermissionSets(ActionContext<PlatformRole> context) => context.Open<PlatformPermissionSetList>();
}

[Page(DelayedInsert = true), Caption("Role")]
public class PlatformRoleCard : CardPage<PlatformRole>
{
    protected override void Build(CardBuilder<PlatformRole> card)
    {
        card.Group("General", g =>
        {
            g.Field(r => r.Name);
            g.Field(r => r.Description);
            g.Field(r => r.IsSystem).ReadOnly();
            g.Field(r => r.CustomerCode).ReadOnly().Help("The organization the role belongs to. Empty: a role of the whole platform.");
            g.Field(r => r.Users).ReadOnly();
            g.Field(r => r.Clients).ReadOnly();
        });
        card.Part<PlatformRolePermissionSetPart>().Caption("Permission sets").Link<PlatformRolePermissionSet>(s => s.RoleName, r => r.Name);
        card.NewDialog();
    }
}

[Page(DelayedInsert = true), Caption("Permission sets")]
public class PlatformRolePermissionSetPart : ListPartPage<PlatformRolePermissionSet>
{
    protected override void Build(ListBuilder<PlatformRolePermissionSet> list)
    {
        list.Column(s => s.PermissionSetCode);
        list.OrderBy(s => s.PermissionSetCode);
    }
}

// ---- Permission sets ----

/// <summary>
/// The permission sets: which tables (read, insert, modify, delete) and which pages (execute) they grant.
/// </summary>
[Page(UsageCategory.Administration), Caption("Permission sets")]
public class PlatformPermissionSetList : ListPage<PlatformPermissionSet>
{
    protected override void Build(ListBuilder<PlatformPermissionSet> list)
    {
        list.Column(s => s.Code).Width(180);
        list.Column(s => s.Name);
        list.Column(s => s.Entries).Width(100);
        list.Column(s => s.CustomerCode).Width(160);
        list.Column(s => s.IsSystem).Width(100);
        list.CardPage<PlatformPermissionSetCard>();
        list.OrderBy(s => s.Code);
    }

    [PageAction("Objects", Icon = Icon.Boxes, Area = ActionArea.Related, Tooltip = "The tables and pages installed in this environment, with the names permissions use.")]
    public void Objects(ActionContext<PlatformPermissionSet> context) => context.Open<PlatformObjectList>();
}

[Page(DelayedInsert = true), Caption("Permission Set")]
public class PlatformPermissionSetCard : CardPage<PlatformPermissionSet>
{
    protected override void Build(CardBuilder<PlatformPermissionSet> card)
    {
        card.Editable(s => !s.IsSystem, "System permission sets (SUPER, LOGIN and the ones extensions declare in code) cannot be changed.");
        card.Group("General", g =>
        {
            g.Field(s => s.Code);
            g.Field(s => s.Name);
            g.Field(s => s.CustomerCode).ReadOnly().Help("The organization the permission set belongs to. Empty: a permission set of the whole platform.");
            g.Field(s => s.IsSystem).ReadOnly();
        });
        card.Part<PlatformPermissionEntryPart>().Caption("Permissions").Link<PlatformPermissionEntry>(e => e.SetCode, s => s.Code);
        card.NewDialog();
    }
}

[Page(DelayedInsert = true), Caption("Permissions")]
public class PlatformPermissionEntryPart : ListPartPage<PlatformPermissionEntry>
{
    protected override void Build(ListBuilder<PlatformPermissionEntry> list)
    {
        list.Editable(e => !e.SystemSet);
        list.Column(e => e.ObjectType).Width(120);
        list.Column(e => e.ObjectName).Help("A table, page or report of the line's type, shown by its caption; * means every object of its type.");
        list.Column(e => e.Read).Width(120);
        list.Column(e => e.Insert).Width(120);
        list.Column(e => e.Modify).Width(120);
        list.Column(e => e.Delete).Width(120);
        list.Column(e => e.Execute).Width(120);
        list.Column(e => e.Indirect).Help("Permissions that only count inside code that declares them with [IndirectPermission], such as posting routines.");
        list.OrderBy(e => e.ObjectName);
    }
}

[Page, Caption("Objects")]
public class PlatformObjectList : ListPage<PlatformObject>
{
    protected override void Build(ListBuilder<PlatformObject> list)
    {
        list.Column(o => o.ObjectType).Width(120);
        list.Column(o => o.ObjectName);
        list.Column(o => o.Caption).Width(240);
        list.Column(o => o.ExtensionName).Width(200);
        list.OrderBy(o => o.ObjectName);
        list.View("Tables", v => v.Where(o => o.ObjectType, "Table"));
        list.View("Pages", v => v.Where(o => o.ObjectType, "Page"));
    }
}

// ---- API clients ----

/// <summary>
/// Credentials for integrations: machine-to-machine clients that request tokens at <c>/connect/token</c> with
/// <c>client_credentials</c>. Each client has several credentials (secrets) with their own expiry, so one is rotated
/// without downtime; a secret is shown once, when it is created. They live in the admin center, each in its
/// organization: a client only gets into that organization's environments.
/// </summary>
[Page(UsageCategory.Administration), Caption("API clients"), AdminCenterPage]
public class PlatformApiClientList : ListPage<PlatformApiClient>
{
    protected override void Build(ListBuilder<PlatformApiClient> list)
    {
        list.Column(c => c.DisplayName);
        list.Column(c => c.CustomerCode).Width(160);
        list.Column(c => c.ClientId).Width(260);
        list.Column(c => c.Roles).Width(200);
        list.Column(c => c.Environments).Width(240);
        list.Column(c => c.ActiveCredentials).Width(150);
        list.Column(c => c.ExpiringSoon).Width(130);
        list.CardPage<PlatformApiClientCard>();
        list.OrderBy(c => c.DisplayName);
        list.View("Expiring soon", v => v.Where(c => c.ExpiringSoon, "Yes"));
    }

    [PageAction("New credential", Icon = Icon.KeyRound, Tooltip = "Adds a secret with its own expiry; the others keep working.")]
    public Task NewCredential(PlatformApiClient client, ActionContext<PlatformApiClient> context, ApiClientService clients, SecurityHere here, CancellationToken cancellationToken)
        => ApiClientActions.NewCredentialAsync(client, context, clients, here, cancellationToken);
}

[Page, Caption("API Client"), AdminCenterPage]
public class PlatformApiClientCard : CardPage<PlatformApiClient>
{
    protected override void Build(CardBuilder<PlatformApiClient> card)
    {
        card.Group("General", g =>
        {
            g.Description("The client is created as soon as you enter its name, with a first credential that lasts a year. Copy the secret then: it is not shown again.");
            g.Field(c => c.DisplayName);
            g.Field(c => c.CustomerCode).Help("The organization of the client: it only enters its environments. Empty: a client of the whole platform (only platform staff).");
            g.Field(c => c.ClientId).ReadOnly();
            g.Field(c => c.Secret).ReadOnly().Visible<PlatformApiClient>(c => c.Secret is not null);
            g.Field(c => c.Environments).Control(FieldControl.Tags).Help("organization/environment, e.g. default/production. Empty: every environment of its organization.");
        });
        card.Part<PlatformApiClientRolePart>().Caption("Roles").Link<PlatformApiClientRole>(r => r.ClientId, c => c.SystemId);
        card.Part<PlatformApiClientCredentialPart>().Caption("Credentials").Link<PlatformApiClientCredential>(r => r.ClientId, c => c.SystemId);
    }

    [PageAction("New credential", Icon = Icon.KeyRound, Promoted = true, Tooltip = "Adds a secret with its own expiry; the others keep working.")]
    public Task NewCredential(PlatformApiClient client, ActionContext<PlatformApiClient> context, ApiClientService clients, SecurityHere here, CancellationToken cancellationToken)
        => ApiClientActions.NewCredentialAsync(client, context, clients, here, cancellationToken);
}

/// <summary>
/// The credentials of an API client. To rotate a secret without downtime: "New credential", deploy the new secret, then
/// "Revoke" the old one.
/// </summary>
[Page, Caption("Credentials"), AdminCenterPage]
public class PlatformApiClientCredentialPart : ListPartPage<PlatformApiClientCredential>
{
    protected override void Build(ListBuilder<PlatformApiClientCredential> list)
    {
        list.Column(c => c.Name);
        list.Column(c => c.Status).Width(130);
        list.Column(c => c.ExpiresAt).Width(170);
        list.Column(c => c.LastUsedAt).Width(170);
        list.Column(c => c.CreatedAt).Width(170);
        list.Column(c => c.CreatedBy).Width(200);
        list.Column(c => c.RevokedAt).Width(170);
        list.OrderBy(c => c.CreatedAt, descending: true);
    }

    [PageAction("Revoke", Icon = Icon.Ban, Promoted = true, Destructive = true, Enabled = nameof(CanRevoke),
        Confirm = "The secret stops getting tokens, and the tokens it got stop working within 30 seconds.")]
    public async Task Revoke(PlatformApiClientCredential credential, ActionContext<PlatformApiClientCredential> context, ApiClientService clients, SecurityHere here,
        CancellationToken cancellationToken)
    {
        await PlatformApiClientCredentialSource.RequireEditAsync(clients, here, credential.ClientId, cancellationToken);
        await clients.RevokeCredentialAsync(credential.ClientId, credential.SystemId, ApiClientActions.Who(context.User), cancellationToken);
        context.Message(T("Credential {0} revoked.", credential.Name));
    }

    public bool CanRevoke(PlatformApiClientCredential credential) => credential.Status != ApiCredentialStatus.Revoked;
}

[Page(DelayedInsert = true), Caption("Roles"), AdminCenterPage]
public class PlatformApiClientRolePart : ListPartPage<PlatformApiClientRole>
{
    protected override void Build(ListBuilder<PlatformApiClientRole> list)
    {
        list.Column(r => r.RoleName);
        list.OrderBy(r => r.RoleName);
    }
}

internal static class ApiClientActions
{
    private static readonly (string Caption, int Days)[] Lifetimes = [("90 days", 90), ("6 months", 182), ("1 year", 365), ("2 years", 730)];

    public static async Task NewCredentialAsync(PlatformApiClient client, ActionContext context, ApiClientService clients, SecurityHere here, CancellationToken cancellationToken)
    {
        await PlatformApiClientCredentialSource.RequireEditAsync(clients, here, client.SystemId, cancellationToken);
        var max = (await clients.MaxLifetimeAsync(cancellationToken)).TotalDays;
        var offered = Lifetimes.Where(l => l.Days <= max).ToArray();
        if (offered.Length == 0) offered = [(T("{0} days", (int)max), (int)max)];
        var chosen = await context.StrMenuAsync([.. offered.Select(l => T(l.Caption))], Math.Min(2, offered.Length - 1), T("How long does the new credential last?"));
        if (chosen is not { } index) return;
        var lifetime = offered[index];
        var name = T("{0} credential", context.User.DisplayName is { Length: > 0 } who ? who : client.DisplayName);
        if (name.Length > ApiClientService.MaxCredentialNameLength) name = name[..ApiClientService.MaxCredentialNameLength];
        var created = await clients.AddCredentialAsync(client.SystemId, name, TimeSpan.FromDays(lifetime.Days), Who(context.User), cancellationToken);
        context.Show(T("New credential for {0}", created.ClientId), created.Secret ?? string.Empty);
        context.Message(T("Copy the secret now: it is not shown again. It lasts {0}; the other credentials keep working until you revoke them.", T(lifetime.Caption)));
    }

    /// <summary>Who is acting, as the credential's history records it: their email if the identity has one.</summary>
    public static string Who(DotFoundry.Extensions.ICurrentUser user)
        => user.Principal.FindFirst(OpenIddict.Abstractions.OpenIddictConstants.Claims.Email)?.Value
           ?? user.Principal.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value
           ?? user.DisplayName;
}

// ---- Members and platform users (admin center) ----

/// <summary>
/// The members of the organizations administered by whoever opens it: who gets into their environments and who is an
/// owner. When organizations come from the identity provider, members come from it and are read-only here (DF0354).
/// </summary>
[Page(UsageCategory.Administration), Caption("Members"), AdminCenterPage]
public class OrganizationMemberList : ListPage<OrganizationMember>
{
    protected override void Build(ListBuilder<OrganizationMember> list)
    {
        list.Column(m => m.CustomerCode).Width(180);
        list.Column(m => m.Email).Control(FieldControl.Email).Width(260);
        list.Column(m => m.DisplayName);
        list.Column(m => m.Role).Width(120);
        list.Column(m => m.Source).Width(110);
        list.CardPage<OrganizationMemberCard>();
        list.OrderBy(m => m.CustomerCode);
        list.View("Owners", v => v.Where(m => m.Role, "Owner"));
    }
}

[Page(DelayedInsert = true), Caption("Member"), AdminCenterPage]
public class OrganizationMemberCard : CardPage<OrganizationMember>
{
    protected override void Build(CardBuilder<OrganizationMember> card)
    {
        card.Group("General", g =>
        {
            g.Description("The person is added when you leave the card; if they have no user yet, it is created.");
            g.Field(m => m.CustomerCode).Editable<OrganizationMember>(_ => false);
            g.Field(m => m.Email).Control(FieldControl.Email).Editable<OrganizationMember>(_ => false);
            g.Field(m => m.DisplayName);
            g.Field(m => m.Role).Help("An owner manages the organization in the admin center and gets the Superuser role in its environments, which can be removed there.");
            g.Field(m => m.Password).Control(FieldControl.Password).Help("Only for a new user: their first password. It is never shown.").Visible<OrganizationMember>(m => !m.SignsInExternally);
            g.Field(m => m.Source).ReadOnly();
        });
        card.NewDialog();
    }
}

[Page(DelayedInsert = true), Caption("Members"), AdminCenterPage]
public class OrganizationMemberPart : ListPartPage<OrganizationMember>
{
    protected override void Build(ListBuilder<OrganizationMember> list)
    {
        list.Column(m => m.Email).Control(FieldControl.Email).Width(260);
        list.Column(m => m.DisplayName);
        list.Column(m => m.Role).Width(120);
        list.Column(m => m.Source).Width(110);
        list.CardPage<OrganizationMemberCard>();
        list.OrderBy(m => m.Email);
    }
}

/// <summary>The members on the organization card (the page belongs to the runtime, the members to security).</summary>
[ExtendsPage<PlatformCustomerCard>]
public class PlatformCustomerCardMembers : PageExtension<PlatformCustomer>
{
    protected override void Build(PageExtensionBuilder<PlatformCustomer> page)
        => page.AddPart<OrganizationMemberPart>().Caption("Members").Link<OrganizationMember>(m => m.CustomerCode, c => c.Code);
}

/// <summary>
/// All platform users, for platform staff only: their platform roles (super administrator, technician) and the
/// organizations they are members of. A technician cannot change platform staff (DF0352).
/// </summary>
[Page(UsageCategory.Administration), Caption("Platform users"), AdminCenterPage]
public class CenterUserList : ListPage<CenterUser>
{
    protected override void Build(ListBuilder<CenterUser> list)
    {
        list.Column(u => u.Email).Control(FieldControl.Email).Width(260);
        list.Column(u => u.DisplayName);
        list.Column(u => u.PlatformRoles).Width(200);
        list.Column(u => u.Organizations).Width(240);
        list.Column(u => u.External).Width(150);
        list.Column(u => u.Locked).Width(100);
        list.CardPage<CenterUserCard>();
        list.OrderBy(u => u.Email);
        list.View("Platform staff", v => v.Where(u => u.PlatformRoles, "<>''"));
    }

    [PageAction("Unlink sign-in", Icon = Icon.Unlink, Visible = nameof(IsLinked), Destructive = true,
        Confirm = "The person is linked again by e-mail the next time they sign in. Their open sessions end.",
        Tooltip = "Forget the identity of the provider this user signs in with, for example after changing providers.")]
    public Task Unlink(CenterUser user, ActionContext<CenterUser> context, TableSource<CenterUser> source, CancellationToken cancellationToken)
        => CenterUserActions.UnlinkAsync(user, context, source, cancellationToken);

    public bool IsLinked(CenterUser user) => user.External;
}

/// <summary>The actions shared by the platform users list and card.</summary>
internal static class CenterUserActions
{
    public static async Task UnlinkAsync(CenterUser user, ActionContext<CenterUser> context, TableSource<CenterUser> source, CancellationToken cancellationToken)
    {
        await ((CenterUserSource)source).UnlinkAsync(user.SystemId, cancellationToken);
        context.Message(T("{0} is no longer linked to an external sign-in.", user.Email));
    }
}

[Page(DelayedInsert = true), Caption("Platform User"), AdminCenterPage]
public class CenterUserCard : CardPage<CenterUser>
{
    protected override void Build(CardBuilder<CenterUser> card)
    {
        card.Group("General", g =>
        {
            g.Description("With an external sign-in, the person is linked by this e-mail the first time they sign in; with the licensing service, people are created then.");
            g.Field(u => u.Email).Control(FieldControl.Email).Editable<CenterUser>(_ => false);
            g.Field(u => u.DisplayName);
            g.Field(u => u.UserCode);
            g.Field(u => u.Password).Control(FieldControl.Password).Help("Write a new password to set it. It is never shown.").Visible<CenterUser>(u => !u.SignsInExternally);
            g.Field(u => u.Locked).Help("A locked user cannot sign in and their open sessions end.");
            g.Field(u => u.Organizations).ReadOnly();
            g.Field(u => u.External).ReadOnly();
        });
        card.Part<CenterUserRolePart>().Caption("Platform roles").Link<CenterUserRole>(r => r.UserId, u => u.SystemId);
        card.NewDialog(u => u.Email, u => u.DisplayName, u => u.UserCode, u => u.Password);
    }

    [PageAction("Unlink sign-in", Icon = Icon.Unlink, Visible = nameof(IsLinked), Destructive = true,
        Confirm = "The person is linked again by e-mail the next time they sign in. Their open sessions end.",
        Tooltip = "Forget the identity of the provider this user signs in with, for example after changing providers.")]
    public Task Unlink(CenterUser user, ActionContext<CenterUser> context, TableSource<CenterUser> source, CancellationToken cancellationToken)
        => CenterUserActions.UnlinkAsync(user, context, source, cancellationToken);

    [PageAction("Send password reset link", Icon = Icon.Mail, Visible = nameof(SignsInLocally),
        Tooltip = "Emails the person a link to choose a new password. It works once and expires in 30 minutes.")]
    public async Task SendResetLink(CenterUser user, ActionContext<CenterUser> context, TableSource<CenterUser> source, CancellationToken cancellationToken)
    {
        await ((CenterUserSource)source).SendResetLinkAsync(user.SystemId, cancellationToken);
        context.Message(T("A link to choose a new password is on its way to {0}.", user.Email));
    }

    [PageAction("Remove all passkeys", Icon = Icon.Fingerprint, Visible = nameof(SignsInLocally), Destructive = true,
        Confirm = "The person can no longer sign in with the passkeys they have; their password still works.")]
    public async Task RemovePasskeys(CenterUser user, ActionContext<CenterUser> context, TableSource<CenterUser> source, CancellationToken cancellationToken)
        => context.Message(T("{0} passkeys removed.", await ((CenterUserSource)source).RemovePasskeysAsync(user.SystemId, cancellationToken)));

    public bool IsLinked(CenterUser user) => user.External;

    public bool SignsInLocally(CenterUser user) => !user.SignsInExternally;
}

[Page(DelayedInsert = true), Caption("Platform roles"), AdminCenterPage]
public class CenterUserRolePart : ListPartPage<CenterUserRole>
{
    protected override void Build(ListBuilder<CenterUserRole> list)
    {
        list.Column(r => r.RoleName).Help("Administrator (super administrator) or Technician: they work in every environment and in the whole admin center.");
        list.OrderBy(r => r.RoleName);
    }
}

// ---- My settings ----

/// <summary>
/// "My settings": the language and region of whoever opens it. "Apply" reloads this page with them. Below, the page
/// notices they chose not to see again.
/// </summary>
[Page(UsageCategory.Administration), Caption("My settings")]
public class UserSettingsCard : SetupPage<UserSettings>
{
    protected override void Build(CardBuilder<UserSettings> card)
    {
        card.Group("General", g =>
        {
            g.Field(s => s.UserName).ReadOnly();
            g.Field(s => s.ProfileCode).Visible((UserSettings s) => s.HasProfiles)
                .Help("The role center you land on in this environment. Empty: the default profile.");
            g.Field(s => s.Language).Help("The language of the interface. Empty: the one of your browser.");
            g.Field(s => s.Region).Help("How dates, numbers and amounts are written. Empty: the usual one for the language.");
            g.Field(s => s.TimeZone).Help("Where your days, weeks and months start in charts by period. Empty: the one of your browser.");
            g.Field(s => s.Example).ReadOnly();
        });
        // Two-step verification: "Set up" shows the QR code and the key; "Turn on" asks for the first code.
        card.Group("Security", g =>
        {
            g.Field(s => s.TwoStepVerification).ReadOnly().Help("When it is on, signing in also asks for the 6-digit code of an authenticator app.");
            g.Field(s => s.AuthenticatorSetup).ReadOnly().Control(FieldControl.QrCode).Visible((UserSettings s) => s.AuthenticatorSetup.Length > 0)
                .Help("Scan it with Microsoft Authenticator, Google Authenticator or any TOTP app, then use «Turn on two-step verification».");
            g.Field(s => s.AuthenticatorKey).ReadOnly().Visible((UserSettings s) => s.AuthenticatorKey.Length > 0).Help("Or type this key in the app.");
            g.Field(s => s.Passkeys).ReadOnly().Visible((UserSettings s) => s.PasskeysAvailable)
                .Help("Passkeys sign you in with your fingerprint, face or device PIN, without password or code. «My passkeys» adds and removes them.");
        });
        // The page notices the user chose not to see again; "Show again" brings them back.
        card.Part<DotFoundry.Runtime.Notifications.HiddenNotificationPart>().Caption("Hidden notifications");
    }

    [PageAction("Apply", Icon = Icon.Check, Promoted = true, Tooltip = "Reload the application with the saved language and region.")]
    public void Apply(ActionContext<UserSettings> context) => context.Hyperlink(UserCultures.Path);

    [PageAction("Set up two-step verification", Icon = Icon.Smartphone, Visible = nameof(CanSetUp), Group = "Two-step verification",
        Tooltip = "Shows a QR code to add this account to an authenticator app.")]
    public async Task SetUpTwoStep(UserSettings settings, ActionContext<UserSettings> context, AccountSecurity accounts, UserService users, DotFoundry.Extensions.ICurrentUser me, DotFoundry.Runtime.Branding.InstanceBrandingService branding)
        => await accounts.NewAuthenticatorAsync(await Me(users, me), Issuer(branding));

    [PageAction("Turn on two-step verification", Icon = Icon.ShieldCheck, Visible = nameof(IsPending), Group = "Two-step verification")]
    public async Task TurnOnTwoStep(UserSettings settings, ActionContext<UserSettings> context, TwoStepCode code, AccountSecurity accounts, UserService users, DotFoundry.Extensions.ICurrentUser me)
    {
        var codes = await accounts.EnableTwoFactorAsync(await Me(users, me), code.Code)
            ?? throw new PlatformException(T("The code is not right: check the time of your phone and try the next one. ({0})", AuthenticationErrors.InvalidTwoFactorCode));
        context.Show(T("Recovery codes"), RecoveryText(codes));
    }

    [PageAction("New recovery codes", Icon = Icon.KeyRound, Visible = nameof(IsOn), Group = "Two-step verification",
        Confirm = "The recovery codes you have now stop working.")]
    public async Task NewRecoveryCodes(UserSettings settings, ActionContext<UserSettings> context, AccountSecurity accounts, UserService users, DotFoundry.Extensions.ICurrentUser me)
        => context.Show(T("Recovery codes"), RecoveryText(await accounts.NewRecoveryCodesAsync(await Me(users, me))));

    [PageAction("Turn off two-step verification", Icon = Icon.ShieldOff, Visible = nameof(IsOn), Group = "Two-step verification", Destructive = true,
        Confirm = "Signing in will only ask for your password.")]
    public async Task TurnOffTwoStep(UserSettings settings, ActionContext<UserSettings> context, AccountSecurity accounts, UserService users, DotFoundry.Extensions.ICurrentUser me)
        => await accounts.DisableTwoFactorAsync(await Me(users, me));

    [PageAction("My passkeys", Icon = Icon.Fingerprint, Visible = nameof(HasPasskeys), Promoted = true,
        Tooltip = "Add, rename or remove the passkeys you sign in with.")]
    public void MyPasskeys(UserSettings settings, ActionContext<UserSettings> context) => context.Open<MyPasskeyList>();

    public bool HasPasskeys(UserSettings settings) => settings.PasskeysAvailable && !string.IsNullOrEmpty(settings.UserName);

    public bool CanSetUp(UserSettings settings) => !settings.TwoStepVerification && !string.IsNullOrEmpty(settings.UserName);
    public bool IsPending(UserSettings settings) => !settings.TwoStepVerification && settings.AuthenticatorKey.Length > 0;
    public bool IsOn(UserSettings settings) => settings.TwoStepVerification;

    private static async Task<Model.AppUser> Me(UserService users, DotFoundry.Extensions.ICurrentUser me)
        => await users.FindAsync(me.UserId) ?? throw new PlatformException(T("Only a signed-in user has settings."));

    /// <summary>The name the authenticator app stores the account under: the instance's app name.</summary>
    internal static string Issuer(DotFoundry.Runtime.Branding.InstanceBrandingService branding) => branding.Current.AppName;

    private static string RecoveryText(IReadOnlyList<string> codes)
        => T("Keep these codes somewhere safe. Each one signs you in once if you lose your phone:") + "\n\n" + string.Join("\n", codes);
}

/// <summary>"My passkeys": the passkeys of whoever opens it. "Add a passkey" goes to the account screen that creates one.</summary>
[Page(UsageCategory.Administration), Caption("My passkeys")]
public class MyPasskeyList : ListPage<MyPasskey>
{
    protected override void Build(ListBuilder<MyPasskey> list)
    {
        list.Column(p => p.Name).Width(280);
        list.Column(p => p.CreatedAt).Width(200);
        list.Column(p => p.BackedUp).Width(120);
        list.OrderBy(p => p.CreatedAt);
    }

    [PageAction("Add a passkey", Icon = Icon.Plus, Promoted = true, Tooltip = "Your browser creates a passkey on this device or in your password manager.")]
    public void Add(ActionContext<MyPasskey> context, EnvironmentAccessor session)
    {
        var environment = session.Current;
        var back = environment.IsControlPlane ? "/" : $"/{Uri.EscapeDataString(environment.CustomerCode)}/{Uri.EscapeDataString(environment.Name)}/my-passkeys";
        context.Hyperlink($"/account/passkeys/new?returnUrl={Uri.EscapeDataString(back)}");
    }
}
