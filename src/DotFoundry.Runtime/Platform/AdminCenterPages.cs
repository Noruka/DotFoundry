using System.ComponentModel.DataAnnotations;
using DotFoundry.ControlPlane;
using DotFoundry.Extensions;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

/// <summary>
/// An organization (a platform customer) in the admin center: a virtual table over the control plane's
/// <see cref="Customer"/> (<see cref="PlatformCustomerSource"/>). The table and the tenant code are still called
/// "customer"; the UI says "Organization".
/// </summary>
[Table("platform_customer", Type = TableType.Virtual), Caption("Organization")]
public class PlatformCustomer : TableEntity
{
    [Key, MaxLength(40), Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(200), Field("contact_email"), Caption("Contact e-mail")]
    public string? ContactEmail { get; set; }

    [Field("environments"), Caption("Environments")]
    public int Environments { get; set; }

    [Field("members"), Caption("Members")]
    public int Members { get; set; }

    /// <summary>The customer's organization in the license checker (Dynasoft Hub); its members can enter its environments.</summary>
    [Field("external_organization_id"), Caption("External organization")]
    public Guid? ExternalOrganizationId { get; set; }

    /// <summary>A blocked customer only lets platform administrators into its environments.</summary>
    [Field("blocked"), Caption("Blocked")]
    public bool Blocked { get; set; }
}

/// <summary>
/// A customer environment seen from any environment: a virtual table over the control plane's
/// <see cref="TenantEnvironment"/>. Inserting one creates it (or copies it, with <see cref="CopiedFrom"/>) in the
/// background; deleting it drops its database.
/// </summary>
[Table("platform_environment", Type = TableType.Virtual), Caption("Environment")]
public class PlatformEnvironment : TableEntity
{
    /// <summary>Unique name on the platform, lower case (<c>production</c>, <c>acme-sandbox</c>).</summary>
    [Key, MaxLength(40), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(40), Field("customer_code"), Caption("Organization")]
    [TableRelation(typeof(PlatformCustomer), DisplayField = nameof(PlatformCustomer.Name))]
    public string CustomerCode { get; set; } = string.Empty;

    [Field("type"), Caption("Type")]
    public EnvironmentType Type { get; set; }

    [Field("state"), Caption("State")]
    public EnvironmentState State { get; set; } = EnvironmentState.Creating;

    [Field("companies"), Caption("Companies")]
    public int Companies { get; set; }

    [MaxLength(63), Field("database_name"), Caption("Database")]
    public string DatabaseName { get; set; } = string.Empty;

    /// <summary>Environment it was copied from (or is being copied from, on a new card opened with "Copy").</summary>
    [MaxLength(40), Field("copied_from"), Caption("Copied from")]
    public string? CopiedFrom { get; set; }

    /// <summary>The company a new environment starts with; only used on creation.</summary>
    [MaxLength(30), Field("first_company"), Caption("First company")]
    public string FirstCompany { get; set; } = "Main";

    [Field("status_message"), Caption("Status")]
    public string? StatusMessage { get; set; }

    [Field("ready_at"), Caption("Ready")]
    public DateTimeOffset? ReadyAt { get; set; }

    /// <summary>Time zone for what runs without a browser (jobs, API, email); empty means the platform's.</summary>
    [MaxLength(64), Field("time_zone"), Caption("Time zone")]
    [TableRelation(typeof(PlatformTimeZone), DisplayField = nameof(PlatformTimeZone.Name))]
    public string? TimeZone { get; set; }

    /// <summary>Status of the platform's base license at the last check.</summary>
    [MaxLength(30), Field("license_status"), Caption("License")]
    public string? LicenseStatus { get; set; }

    [Field("license_checked_at"), Caption("Licenses checked")]
    public DateTimeOffset? LicenseCheckedAt { get; set; }

    /// <summary>Without a base license, the environment is deleted on this date unless it is renewed.</summary>
    [Field("license_grace_until"), Caption("Deleted on")]
    public DateTimeOffset? LicenseGraceUntil { get; set; }

    [Field("license_error"), Caption("License check error")]
    public string? LicenseError { get; set; }

    /// <summary>Whether the row is already an environment (being created or created): its name, customer and type no longer change.</summary>
    public static bool IsNew(PlatformEnvironment environment) => environment.DatabaseName.Length == 0;

    /// <summary>Being created, copied or deleted: the page reloads itself until it finishes.</summary>
    public static bool InProgress(PlatformEnvironment environment) => environment.State is EnvironmentState.Creating or EnvironmentState.Copying or EnvironmentState.Deleting;
}

/// <summary>The admin center's organizations: all of them for platform staff, their own for an owner.</summary>
[Page(UsageCategory.Administration), Caption("Organizations"), AdminCenterPage]
public class PlatformCustomerList : ListPage<PlatformCustomer>
{
    protected override void Build(ListBuilder<PlatformCustomer> list)
    {
        list.Column(c => c.Code).Width(160);
        list.Column(c => c.Name);
        list.Column(c => c.ContactEmail).Control(FieldControl.Email).Width(240);
        list.Column(c => c.Environments).Width(130);
        list.Column(c => c.Members).Width(110);
        list.Column(c => c.ExternalOrganizationId).Width(300);
        list.Column(c => c.Blocked).Width(100);
        list.CardPage<PlatformCustomerCard>();
        list.OrderBy(c => c.Code);
    }

    [PageAction("Environments", Icon = "server", Area = ActionArea.Related)]
    public void Environments(ActionContext<PlatformCustomer> context) => context.Open<PlatformEnvironmentList>();
}

[Page, Caption("Organization"), AdminCenterPage]
public class PlatformCustomerCard : CardPage<PlatformCustomer>
{
    protected override void Build(CardBuilder<PlatformCustomer> card)
    {
        card.Group("General", g =>
        {
            g.Field(c => c.Code).Editable<PlatformCustomer>(c => c.SystemCreatedAt == default)
                .Help("2 to 40 lowercase letters, digits or hyphens. It is part of the address and of the database name of its environments.");
            g.Field(c => c.Name);
            g.Field(c => c.ContactEmail).Control(FieldControl.Email);
        });
        card.Group("Licensing", g =>
        {
            g.Field(c => c.ExternalOrganizationId).Help("The organization in the licensing service (Dynasoft Hub). Its members can sign in to its environments. Only platform staff change it.");
            g.Field(c => c.Blocked).Help("Nobody but platform staff can work in the environments of a blocked organization. Only platform staff change it.");
        });
        card.Part<PlatformEnvironmentPart>().Caption("Environments").Link<PlatformEnvironment>(e => e.CustomerCode, c => c.Code);
    }
}

/// <summary>
/// The environments of the organizations the user administers (all of them for platform staff): create one ("New", with
/// the name last because typing it creates the environment), copy an active one to another (production to sandbox), open
/// and delete. Reloads itself while any operation is in progress. It is the admin center's home page.
/// </summary>
[Page(UsageCategory.Administration), Caption("Environments"), AdminCenterPage]
public class PlatformEnvironmentList : ListPage<PlatformEnvironment>
{
    protected override void Build(ListBuilder<PlatformEnvironment> list)
    {
        PlatformEnvironmentColumns.Add(list);
        list.CardPage<PlatformEnvironmentCard>();
        list.OrderBy(e => e.Name);
        list.View("Production", v => v.Where(e => e.Type, "Production"));
        list.View("Sandbox", v => v.Where(e => e.Type, "Sandbox"));
        list.RefreshWhile(PlatformEnvironment.InProgress);
    }

    [PageAction("Open", Icon = "log-in", Promoted = true, Permission = "Read", Enabled = nameof(IsActive), Tooltip = "Work in this environment.")]
    public void Open(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context) => PlatformEnvironmentActions.Open(environment, context);

    [PageAction("Copy", Icon = "copy", Promoted = true, Enabled = nameof(IsActive),
        Tooltip = "A new environment with all the data, companies and installed extensions of this one, like copying production to a sandbox.")]
    public void Copy(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context) => PlatformEnvironmentActions.Copy(environment, context);

    [PageAction("Check licenses now", Icon = "badge-check", Enabled = nameof(IsActive), Tooltip = "Ask the licensing service again for the licenses of this environment.")]
    public Task CheckLicenses(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context, Licensing.LicenseHeartbeat heartbeat, CancellationToken cancellationToken)
        => PlatformEnvironmentActions.CheckLicensesAsync(environment, context, heartbeat, cancellationToken);

    [PageAction("Organizations", Icon = "building-2", Area = ActionArea.Related)]
    public void Customers(ActionContext<PlatformEnvironment> context) => context.Open<PlatformCustomerList>();

    [PageAction("Operations", Icon = "clock", Area = ActionArea.Navigation)]
    public void Jobs(ActionContext<PlatformEnvironment> context) => context.Open<PlatformBackgroundJobList>();

    public bool IsActive(PlatformEnvironment environment) => environment.State == EnvironmentState.Active;
}

/// <summary>An organization's environments, on its card.</summary>
[Page, Caption("Organization environments"), AdminCenterPage]
public class PlatformEnvironmentPart : ListPartPage<PlatformEnvironment>
{
    protected override void Build(ListBuilder<PlatformEnvironment> list)
    {
        PlatformEnvironmentColumns.Add(list);
        list.CardPage<PlatformEnvironmentCard>();
        list.OrderBy(e => e.Name);
        list.RefreshWhile(PlatformEnvironment.InProgress);
    }
}

[Page, Caption("Environment"), AdminCenterPage]
public class PlatformEnvironmentCard : CardPage<PlatformEnvironment>
{
    protected override void Build(CardBuilder<PlatformEnvironment> card)
    {
        card.Group("General", g =>
        {
            g.Description("The environment is created as soon as you enter its name: fill in the other fields first.");
            g.Field(e => e.CustomerCode).Editable<PlatformEnvironment>(PlatformEnvironment.IsNew);
            g.Field(e => e.Type).Editable<PlatformEnvironment>(PlatformEnvironment.IsNew);
            g.Field(e => e.CopiedFrom).ReadOnly();
            g.Field(e => e.FirstCompany).Visible<PlatformEnvironment>(e => e.CopiedFrom is null && e.DatabaseName.Length == 0);
            g.Field(e => e.Name).Editable<PlatformEnvironment>(PlatformEnvironment.IsNew)
                .Help("2 to 40 lowercase letters, digits or hyphens, starting with a letter. Unique in the platform.");
            g.Field(e => e.TimeZone).Help("For what runs without a browser: jobs, the API and e-mails. Empty: the platform's (DotFoundry:TimeZone). Users see their own.");
        });
        card.Group("Status", g =>
        {
            // Assigned by the platform: hidden until the environment exists.
            g.Visible(e => e.DatabaseName.Length > 0);
            g.Field(e => e.State).Control(FieldControl.Badge);
            g.Field(e => e.StatusMessage);
            g.Field(e => e.DatabaseName);
            g.Field(e => e.Companies);
            g.Field(e => e.ReadyAt);
        });
        card.Group("Licensing", g =>
        {
            g.Visible(e => e.DatabaseName.Length > 0 && e.LicenseCheckedAt != null || e.LicenseError != null);
            g.Field(e => e.LicenseStatus);
            g.Field(e => e.LicenseCheckedAt);
            g.Field(e => e.LicenseGraceUntil).Help("Without a valid base license the environment is kept for a grace period and then deleted.");
            g.Field(e => e.LicenseError);
        });
        card.RefreshWhile(PlatformEnvironment.InProgress);
    }

    [PageAction("Check licenses now", Icon = "badge-check", Enabled = nameof(IsActive), Tooltip = "Ask the licensing service again for the licenses of this environment.")]
    public Task CheckLicenses(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context, Licensing.LicenseHeartbeat heartbeat, CancellationToken cancellationToken)
        => PlatformEnvironmentActions.CheckLicensesAsync(environment, context, heartbeat, cancellationToken);

    [PageAction("Open", Icon = "log-in", Promoted = true, Permission = "Read", Enabled = nameof(IsActive), Tooltip = "Work in this environment.")]
    public void Open(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context) => PlatformEnvironmentActions.Open(environment, context);

    [PageAction("Copy", Icon = "copy", Promoted = true, Enabled = nameof(IsActive),
        Tooltip = "A new environment with all the data, companies and installed extensions of this one, like copying production to a sandbox.")]
    public void Copy(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context) => PlatformEnvironmentActions.Copy(environment, context);

    public bool IsActive(PlatformEnvironment environment) => environment.State == EnvironmentState.Active;
}

internal static class PlatformEnvironmentColumns
{
    public static void Add(ListBuilder<PlatformEnvironment> list)
    {
        list.Column(e => e.Name).Width(200);
        list.Column(e => e.CustomerCode).Width(160);
        list.Column(e => e.Type).Width(120);
        list.Column(e => e.State).Control(FieldControl.Badge).Width(120);
        list.Column(e => e.StatusMessage);
        list.Column(e => e.Companies).Width(110);
        list.Column(e => e.CopiedFrom).Width(160);
        list.Column(e => e.ReadyAt).Width(170);
        list.Column(e => e.LicenseStatus).Width(130);
        list.Column(e => e.LicenseGraceUntil).Width(170);
    }
}

internal static class PlatformEnvironmentActions
{
    /// <summary>Checks the environment's licenses right away and reports the result.</summary>
    public static async Task CheckLicensesAsync(PlatformEnvironment environment, ActionContext context, Licensing.LicenseHeartbeat heartbeat, CancellationToken cancellationToken)
    {
        if (!heartbeat.IsEnabled)
            throw new PlatformException(T("No licensing service is configured in this installation."));
        var snapshot = await heartbeat.CheckAsync(environment.Name, cancellationToken);
        if (snapshot.LastError is { } error)
            throw new PlatformException(T("The licensing service did not answer: {0}", error));
        context.Message(T("Licenses checked: {0} product(s).", snapshot.Products.Count));
    }

    /// <summary>To the environment's home page, at its address <c>/{customer}/{environment}/</c>.</summary>
    public static void Open(PlatformEnvironment environment, ActionContext context)
        => context.Hyperlink($"/{Uri.EscapeDataString(environment.CustomerCode)}/{Uri.EscapeDataString(environment.Name)}/");

    /// <summary>A new environment card with the source, customer and sandbox type set; typing the name copies it.</summary>
    public static void Copy(PlatformEnvironment environment, ActionContext context)
        => context.OpenNew<PlatformEnvironmentCard>(new Dictionary<string, object?>
        {
            [nameof(PlatformEnvironment.CopiedFrom)] = environment.Name,
            [nameof(PlatformEnvironment.CustomerCode)] = environment.CustomerCode,
            [nameof(PlatformEnvironment.Type)] = EnvironmentType.Sandbox,
        });
}

/// <summary>
/// The control plane's organizations: platform staff see, create, block and delete all of them; an owner sees their own
/// and can only change the name and contact email.
/// </summary>
public sealed class PlatformCustomerSource(ControlPlaneService control, IAdminCenterAccess access, ICurrentUser user, OrganizationMembers members) : TableSource<PlatformCustomer>
{
    /// <summary>Creating and deleting organizations is for platform staff: an owner only reads and changes their own (no "New" or "Delete").</summary>
    public override TableOperations Operations => Scope.IsStaff
        ? TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete
        : TableOperations.Read | TableOperations.Modify;

    public override bool CanAccess(ICurrentUser user) => PlatformErrors.Allowed(access, user);

    private AdminCenterScope Scope => access.Scope(user);

    public override async Task<IReadOnlyList<PlatformCustomer>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var scope = Scope;
        var environments = (await control.ListEnvironmentsAsync(cancellationToken)).GroupBy(e => e.Environment.CustomerCode).ToDictionary(g => g.Key, g => g.Count());
        return [.. (await control.ListCustomersAsync(cancellationToken)).Where(c => scope.Covers(c.Code)).Select(c => new PlatformCustomer
        {
            Code = c.Code, Name = c.Name, ContactEmail = c.ContactEmail, Environments = environments.GetValueOrDefault(c.Code), Members = members.Of(c.Code).Count,
            ExternalOrganizationId = c.ExternalOrganizationId, Blocked = c.Blocked,
            SystemCreatedAt = c.SystemCreatedAt, SystemModifiedAt = c.SystemModifiedAt,
        })];
    }

    public override Task<PlatformCustomer> InsertAsync(PlatformCustomer row, CancellationToken cancellationToken)
    {
        Scope.RequireStaff();
        return SaveAsync(row, cancellationToken);
    }

    public override async Task<PlatformCustomer> ModifyAsync(PlatformCustomer row, CancellationToken cancellationToken)
    {
        var scope = Scope;
        scope.Require(row.Code);
        if (!scope.IsStaff)
        {
            // An owner only changes the name and contact: the external organization and blocking belong to the platform.
            var current = (await control.ListCustomersAsync(cancellationToken)).FirstOrDefault(c => c.Code == row.Code)
                ?? throw new PlatformException(T("Organization '{0}' does not exist.", row.Code));
            if (current.ExternalOrganizationId != row.ExternalOrganizationId || current.Blocked != row.Blocked)
                scope.RequireStaff();
        }
        return await SaveAsync(row, cancellationToken);
    }

    public override Task DeleteAsync(PlatformCustomer row, CancellationToken cancellationToken)
    {
        Scope.RequireStaff();
        return control.DeleteCustomerAsync(row.Code, cancellationToken);
    }

    /// <summary>A newly written organization takes the code as its name until one is set.</summary>
    private async Task<PlatformCustomer> SaveAsync(PlatformCustomer row, CancellationToken cancellationToken)
    {
        await control.SaveCustomerAsync(row.Code, string.IsNullOrWhiteSpace(row.Name) ? row.Code.Trim() : row.Name, row.ContactEmail, cancellationToken,
            row.ExternalOrganizationId, row.Blocked, setExternalOrganization: true);
        var code = EnvironmentProvisioner.NormalizeCustomerCode(row.Code);
        return (await ReadAsync(TableSourceQuery.All, cancellationToken)).First(c => c.Code == code);
    }
}

/// <summary>
/// The control plane's environments. Inserting enqueues creation (or a copy, with <see cref="PlatformEnvironment.CopiedFrom"/>),
/// deleting enqueues dropping its database; an existing one only changes its time zone. An owner only sees and manages
/// those of their organizations and cannot delete a production environment (the only irreversible operation).
/// </summary>
public sealed class PlatformEnvironmentSource(ControlPlaneService control, IAdminCenterAccess access, ICurrentUser user, Licensing.LicensingState licensing,
    Licensing.LicensingOptions licensingOptions, TimeProvider time, EnvironmentRegistry? registry = null)
    : TableSource<PlatformEnvironment>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => PlatformErrors.Allowed(access, user);

    private AdminCenterScope Scope => access.Scope(user);

    public override async Task<IReadOnlyList<PlatformEnvironment>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var scope = Scope;
        return [.. (await control.ListEnvironmentsAsync(cancellationToken))
            .Where(e => scope.Covers(e.Environment.CustomerCode))
            .Where(e => !query.TryGet<string>(nameof(PlatformEnvironment.CustomerCode), out var customer) || e.Environment.CustomerCode == customer)
            .Select(e => WithLoadState(WithLicense(Row(e.Environment, e.Companies))))];
    }

    /// <summary>
    /// An active environment that could not be loaded in this process, that started with extension warnings or whose
    /// database isolation is weakened, says so in its state: the rest of the platform keeps working and this shows why that
    /// one does not.
    /// </summary>
    private PlatformEnvironment WithLoadState(PlatformEnvironment row)
    {
        if (registry is null || row.State != EnvironmentState.Active) return row;
        if (registry.FailureOf(row.Name) is { } failure)
        {
            row.StatusMessage = $"ERR {T("Not loaded: {0}", failure)}";
            return row;
        }
        var warnings = registry.IsolationWarningsOf(row.Name).Concat(registry.Find(row.Name)?.Issues ?? []).ToList();
        if (warnings.Count > 0)
            row.StatusMessage = $"WARN {string.Join(" ", warnings)}";
        return row;
    }

    public override async Task<PlatformEnvironment> InsertAsync(PlatformEnvironment row, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(row.CustomerCode) && row.CopiedFrom is null)
            throw new FieldValidationException(nameof(PlatformEnvironment.CustomerCode), T("Choose the organization of the environment."));
        if (row.CopiedFrom is { Length: > 0 } copied)
            Scope.Require((await FindAsync(copied, cancellationToken)).CustomerCode);
        else
            Scope.Require(EnvironmentProvisioner.NormalizeCustomerCode(row.CustomerCode));
        var created = row.CopiedFrom is { Length: > 0 } source
            ? await control.RequestCopyAsync(source, row.Name, row.Type, cancellationToken)
            : await control.RequestCreateAsync(row.CustomerCode, row.Name, row.Type, row.FirstCompany, cancellationToken);
        if (!string.IsNullOrWhiteSpace(row.TimeZone))
        {
            await control.SetTimeZoneAsync(created.Name, row.TimeZone, cancellationToken);
            created.TimeZone = row.TimeZone.Trim();
        }
        return Row(created, 0);
    }

    /// <summary>An existing environment only changes its time zone; name, organization and type do not change (the card does not allow it).</summary>
    public override async Task<PlatformEnvironment> ModifyAsync(PlatformEnvironment row, CancellationToken cancellationToken)
    {
        Scope.Require((await FindAsync(row.Name, cancellationToken)).CustomerCode);
        await control.SetTimeZoneAsync(row.Name, row.TimeZone, cancellationToken);
        return (await ReadAsync(TableSourceQuery.All, cancellationToken)).First(e => e.Name == row.Name);
    }

    /// <summary>The base license status and grace period, if there is a license checker.</summary>
    private PlatformEnvironment WithLicense(PlatformEnvironment row)
    {
        if (!licensing.Enabled || row.State != EnvironmentState.Active) return row;
        var snapshot = licensing.License(row.Name);
        row.LicenseCheckedAt = snapshot.CheckedAt;
        row.LicenseError = snapshot.LastError;
        row.LicenseGraceUntil = snapshot.GraceUntil;
        if (!string.IsNullOrWhiteSpace(licensingOptions.BaseProduct) && snapshot.CheckedAt is not null)
            row.LicenseStatus = snapshot.StatusOf(licensingOptions.BaseProduct, time.GetUtcNow()).ToString();
        return row;
    }

    public override async Task DeleteAsync(PlatformEnvironment row, CancellationToken cancellationToken)
    {
        var scope = Scope;
        var environment = await FindAsync(row.Name, cancellationToken);
        scope.Require(environment.CustomerCode);
        if (environment.Type == EnvironmentType.Production && !scope.IsStaff)
            throw new PermissionDeniedException(T("Only platform staff can delete a production environment. ({0})", AdminCenterErrors.ProductionDelete));
        await control.RequestDeleteAsync(row.Name, cancellationToken);
    }

    private async Task<TenantEnvironment> FindAsync(string name, CancellationToken cancellationToken)
        => (await control.ListEnvironmentsAsync(cancellationToken)).FirstOrDefault(e => e.Environment.Name == name)?.Environment
            ?? throw new PlatformException(T("Environment '{0}' does not exist.", name));

    private static PlatformEnvironment Row(TenantEnvironment environment, int companies) => new()
    {
        Name = environment.Name, CustomerCode = environment.CustomerCode, Type = environment.Type, State = environment.State,
        Companies = environment.State == EnvironmentState.Active ? companies : 0, DatabaseName = environment.DatabaseName,
        CopiedFrom = environment.CopiedFrom, FirstCompany = string.Empty, StatusMessage = environment.StatusMessage, ReadyAt = environment.ReadyAt,
        TimeZone = environment.TimeZone,
        SystemCreatedAt = environment.SystemCreatedAt, SystemModifiedAt = environment.SystemModifiedAt,
    };
}
