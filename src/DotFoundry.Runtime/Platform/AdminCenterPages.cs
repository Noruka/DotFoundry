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

    /// <summary>The organization's id at the identity provider (Oidc mode with an organizations claim).</summary>
    [Field("external_organization_id"), Caption("External organization")]
    public Guid? ExternalOrganizationId { get; set; }

    /// <summary>A blocked customer only lets platform administrators into its environments.</summary>
    [Field("blocked"), Caption("Blocked")]
    public bool Blocked { get; set; }

    /// <summary>The organization's plan when quotas are on; empty means the default plan.</summary>
    [MaxLength(20), Field("plan_code"), Caption("Plan")]
    [TableRelation(typeof(PlatformQuotaPlan), DisplayField = nameof(PlatformQuotaPlan.Name))]
    public string? PlanCode { get; set; }

    /// <summary>Databases plus files of its environments at the last measurement.</summary>
    [Field("storage_used_mb"), Caption("Storage used (MB)")]
    public decimal StorageUsedMb { get; set; }

    [Field("storage_limit_mb"), Caption("Storage limit (MB)")]
    public int StorageLimitMb { get; set; }

    [Field("usage_measured_at"), Caption("Measured")]
    public DateTimeOffset? UsageMeasuredAt { get; set; }

    [Field("over_limit_since"), Caption("Over the limit since")]
    public DateTimeOffset? OverLimitSince { get; set; }

    [Field("read_only"), Caption("Read-only")]
    public bool ReadOnly { get; set; }

    /// <summary>Whether quotas are on in this instance; the quota fields only show then.</summary>
    [Field("quotas_enabled"), Caption("Quotas enabled")]
    public bool QuotasEnabled { get; set; }
}

/// <summary>
/// A customer environment seen from any environment: a virtual table over the control plane's
/// <see cref="TenantEnvironment"/>. Inserting one creates it (or copies it, with <see cref="CopiedFrom"/>) in the
/// background; deleting it drops its database.
/// </summary>
[Table("platform_environment", Type = TableType.Virtual), Caption("Environment")]
public class PlatformEnvironment : TableEntity, ITableRelations<PlatformEnvironment>
{
    public static void Relations(RelationBuilder<PlatformEnvironment> r)
        => r.Field(x => x.FileStore).To<PlatformFileStoreOption>().Where((x, o) => o.Environment == x.Name).Display(o => o.Caption);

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

    /// <summary>Where it runs: in the main instance or in its own container.</summary>
    [Field("hosting"), Caption("Hosting")]
    public EnvironmentHosting Hosting { get; set; }

    [MaxLength(20), Field("tier_code"), Caption("Tier")]
    [TableRelation(typeof(PlatformEnvironmentTier), DisplayField = nameof(PlatformEnvironmentTier.Name))]
    public string? TierCode { get; set; }

    /// <summary>Whether its container keeps running without traffic; empty means only production does.</summary>
    [Field("always_on"), Caption("Always on")]
    public bool? AlwaysOn { get; set; }

    /// <summary>Whether its container is running, as the main instance sees it.</summary>
    [MaxLength(100), Field("container_status"), Caption("Container")]
    public string? ContainerStatus { get; set; }

    /// <summary>Whether this instance can start environment containers; the hosting fields only show then.</summary>
    [Field("containers_available"), Caption("Containers available")]
    public bool ContainersAvailable { get; set; }

    /// <summary>Whether tiers can be chosen here (containers or quotas are on); the tier field only shows then.</summary>
    [Field("tiers_available"), Caption("Tiers available")]
    public bool TiersAvailable { get; set; }

    /// <summary>The store its files go to; empty follows the platform's (File storage page).</summary>
    [MaxLength(250), Field("file_store"), Caption("File store")]
    public string? FileStore { get; set; }

    /// <summary>Its latest file migration: state and how many files it moved.</summary>
    [MaxLength(250), Field("file_migration"), Caption("File migration")]
    public string? FileMigration { get; set; }

    [MaxLength(2000), Field("file_migration_error"), Caption("Last migration error")]
    public string? FileMigrationError { get; set; }

    [Field("file_migration_open"), Caption("Moving files")]
    public bool FileMigrationOpen { get; set; }

    [Field("file_migration_retry"), Caption("Migration can be retried")]
    public bool FileMigrationRetry { get; set; }

    /// <summary>Whether the reader is platform staff: only they see and choose the file store.</summary>
    [Field("manages_files"), Caption("Manages files")]
    public bool ManagesFiles { get; set; }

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
        list.Column(c => c.PlanCode).Width(140);
        list.Column(c => c.StorageUsedMb).Width(170);
        list.Column(c => c.ReadOnly).Width(110);
        list.CardPage<PlatformCustomerCard>();
        list.OrderBy(c => c.Code);
    }

    [PageAction("Environments", Icon = Icon.Server, Area = ActionArea.Related)]
    public void Environments(ActionContext<PlatformCustomer> context) => context.Open<PlatformEnvironmentList>();
}

[Page(DelayedInsert = true), Caption("Organization"), AdminCenterPage]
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
        card.Group("Access", g =>
        {
            g.Field(c => c.ExternalOrganizationId).Help("The organization's id at the identity provider, when people's organizations come from it. Only platform staff change it.");
            g.Field(c => c.Blocked).Help("Nobody but platform staff can work in the environments of a blocked organization. Only platform staff change it.");
        });
        card.Group("Plan and usage", g =>
        {
            g.Visible(c => c.QuotasEnabled);
            g.Field(c => c.PlanCode).Help("What the organization may use. Empty: the instance default (DotFoundry:Quotas:DefaultPlan). Only platform staff change it.");
            g.Field(c => c.StorageUsedMb).ReadOnly();
            g.Field(c => c.StorageLimitMb).ReadOnly();
            g.Field(c => c.UsageMeasuredAt).ReadOnly();
            g.Field(c => c.OverLimitSince).ReadOnly().Help("After the grace period over the limit, its environments become read-only until it goes back under it.");
            g.Field(c => c.ReadOnly).ReadOnly();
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

    [PageAction("Open", Icon = Icon.LogIn, Promoted = true, Permission = "Read", Enabled = nameof(IsActive), Tooltip = "Work in this environment.")]
    public void Open(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context) => PlatformEnvironmentActions.Open(environment, context);

    [PageAction("Copy", Icon = Icon.Copy, Promoted = true, Enabled = nameof(IsActive),
        Tooltip = "A new environment with all the data, companies and installed extensions of this one, like copying production to a sandbox.")]
    public void Copy(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context) => PlatformEnvironmentActions.Copy(environment, context);

    [PageAction("Organizations", Icon = Icon.Building2, Area = ActionArea.Related)]
    public void Customers(ActionContext<PlatformEnvironment> context) => context.Open<PlatformCustomerList>();

    [PageAction("Operations", Icon = Icon.Clock, Area = ActionArea.Navigation)]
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

[Page(DelayedInsert = true), Caption("Environment"), AdminCenterPage]
public class PlatformEnvironmentCard : CardPage<PlatformEnvironment>
{
    protected override void Build(CardBuilder<PlatformEnvironment> card)
    {
        card.Group("General", g =>
        {
            g.Description("The environment is created when you leave the card.");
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
            g.Field(e => e.State).Control(FieldControl.Badge).ReadOnly();
            g.Field(e => e.StatusMessage).ReadOnly();
            g.Field(e => e.DatabaseName).ReadOnly();
            g.Field(e => e.Companies).ReadOnly();
            g.Field(e => e.ReadyAt).ReadOnly();
        });
        card.Group("Hosting", g =>
        {
            g.Visible(e => e.ContainersAvailable || e.Hosting == EnvironmentHosting.Container);
            g.Field(e => e.Hosting).Editable<PlatformEnvironment>(PlatformEnvironment.IsNew)
                .Help("In the main instance, or in its own container that the instance starts with the first request and stops when idle. Use the Move actions to change it later.");
            g.Field(e => e.AlwaysOn).Help("Keep its container running without traffic. Empty: production environments do, sandboxes stop when idle.");
            g.Field(e => e.ContainerStatus).ReadOnly();
        });
        card.Group("Files", g =>
        {
            g.Visible(e => e.ManagesFiles && e.DatabaseName.Length > 0);
            g.Field(e => e.FileStore).Editable<PlatformEnvironment>(e => !e.FileMigrationOpen)
                .Help("Where its files are kept. Empty: the platform's store (File storage page). Only the stores its extensions add are offered; changing it moves the files in the background, and it cannot change again until that finishes or is cancelled.");
            g.Field(e => e.FileMigration).ReadOnly();
            g.Field(e => e.FileMigrationError).ReadOnly().FullWidth();
        });
        card.Group("Size", g =>
        {
            g.Visible(e => e.TiersAvailable);
            g.Field(e => e.TierCode).Help("Its size: database connections, parallel jobs and, in a container, CPU and memory. A container takes a new size when it restarts, right after the change.");
        });
        card.RefreshWhile(e => PlatformEnvironment.InProgress(e) || e.FileMigrationOpen);
    }

    [PageAction("Open", Icon = Icon.LogIn, Promoted = true, Permission = "Read", Enabled = nameof(IsActive), Tooltip = "Work in this environment.")]
    public void Open(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context) => PlatformEnvironmentActions.Open(environment, context);

    [PageAction("Copy", Icon = Icon.Copy, Promoted = true, Enabled = nameof(IsActive),
        Tooltip = "A new environment with all the data, companies and installed extensions of this one, like copying production to a sandbox.")]
    public void Copy(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context) => PlatformEnvironmentActions.Copy(environment, context);

    [PageAction("Move to its own container", Icon = Icon.Container, Visible = nameof(CanMoveToContainer),
        Confirm = "The environment stops in the main instance and starts in its own container. Open sessions reconnect.",
        Tooltip = "Runs the environment in its own container, started by the main instance with the first request.")]
    public Task MoveToContainer(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context, ControlPlaneService control, IAdminCenterAccess access,
        CancellationToken cancellationToken)
        => PlatformEnvironmentActions.MoveAsync(environment, EnvironmentHosting.Container, context, control, access, cancellationToken);

    [PageAction("Move to the main instance", Icon = Icon.Server, Visible = nameof(CanMoveToMainInstance),
        Confirm = "Its container is removed and the environment runs in the main instance again. Open sessions reconnect.",
        Tooltip = "Runs the environment inside the main instance again.")]
    public Task MoveToMainInstance(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context, ControlPlaneService control, IAdminCenterAccess access,
        CancellationToken cancellationToken)
        => PlatformEnvironmentActions.MoveAsync(environment, EnvironmentHosting.InProcess, context, control, access, cancellationToken);

    [PageAction("Cancel file migration", Icon = Icon.CircleStop, Visible = nameof(CanCancelFileMigration), Destructive = true,
        Confirm = "The files already moved stay in the new store and the rest where they were. The store can then be changed again.",
        Tooltip = "Stops moving the environment's files.")]
    public async Task CancelFileMigration(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context, Storage.FileMigrations migrations,
        IAdminCenterAccess access, CancellationToken cancellationToken)
    {
        access.Scope(context.User).RequireStaff();
        await migrations.CancelAsync(environment.Name, cancellationToken);
        context.Message(T("File migration cancelled."));
    }

    [PageAction("Retry file migration", Icon = Icon.RotateCcw, Visible = nameof(CanRetryFileMigration),
        Tooltip = "Moves again the files that are not yet in the environment's store.")]
    public async Task RetryFileMigration(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context, Storage.FileMigrations migrations,
        IAdminCenterAccess access, CancellationToken cancellationToken)
    {
        access.Scope(context.User).RequireStaff();
        await migrations.RetryAsync(environment.Name, cancellationToken);
        context.Message(T("File migration queued."));
    }

    [PageAction("Private network", Icon = Icon.Network, Area = ActionArea.Related, Visible = nameof(ManagesFiles),
        Tooltip = "The internal addresses this environment's extensions may call.")]
    public void PrivateNetwork(PlatformEnvironment environment, ActionContext<PlatformEnvironment> context)
        => context.Hyperlink($"/{AdminCenter.PathSegment}/private-network?Environment={Uri.EscapeDataString(environment.Name)}");

    public bool CanCancelFileMigration(PlatformEnvironment environment) => environment.ManagesFiles && environment.FileMigrationOpen;

    public bool CanRetryFileMigration(PlatformEnvironment environment) => environment.ManagesFiles && environment.FileMigrationRetry && !environment.FileMigrationOpen;

    public bool ManagesFiles(PlatformEnvironment environment) => environment.ManagesFiles;

    public bool IsActive(PlatformEnvironment environment) => environment.State == EnvironmentState.Active;

    public bool CanMoveToContainer(PlatformEnvironment environment)
        => environment.ContainersAvailable && environment.State == EnvironmentState.Active && environment.Hosting == EnvironmentHosting.InProcess;

    public bool CanMoveToMainInstance(PlatformEnvironment environment)
        => environment.State == EnvironmentState.Active && environment.Hosting == EnvironmentHosting.Container;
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
        list.Column(e => e.Hosting).Width(130);
        list.Column(e => e.TierCode).Width(130);
    }
}

internal static class PlatformEnvironmentActions
{
    /// <summary>Queues the move; only platform staff move environments (DF0445).</summary>
    public static async Task MoveAsync(PlatformEnvironment environment, EnvironmentHosting target, ActionContext context, ControlPlaneService control, IAdminCenterAccess access,
        CancellationToken cancellationToken)
    {
        if (!access.Scope(context.User).IsStaff)
            throw new PermissionDeniedException(T("Only platform staff move environments between the main instance and containers. ({0})", Hosting.HostingErrors.MoveNotAllowed));
        await control.RequestMoveAsync(environment.Name, target, cancellationToken);
        context.Message(T("Moving environment {0}. It takes a few seconds.", environment.Name));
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
public sealed class PlatformCustomerSource(ControlPlaneService control, IAdminCenterAccess access, ICurrentUser user, OrganizationMembers members,
    Quotas.QuotaService? quotaService = null, Quotas.QuotaState? quotas = null) : TableSource<PlatformCustomer>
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
        var enabled = quotas?.Enabled == true && quotaService is not null;
        var usage = enabled ? await quotaService!.QuotasAsync(cancellationToken) : new Dictionary<string, CustomerQuota>();
        return [.. (await control.ListCustomersAsync(cancellationToken)).Where(c => scope.Covers(c.Code)).Select(c =>
        {
            var quota = usage.GetValueOrDefault(c.Code);
            return new PlatformCustomer
            {
                Code = c.Code, Name = c.Name, ContactEmail = c.ContactEmail, Environments = environments.GetValueOrDefault(c.Code), Members = members.Of(c.Code).Count,
                ExternalOrganizationId = c.ExternalOrganizationId, Blocked = c.Blocked,
                QuotasEnabled = enabled, PlanCode = quota?.PlanCode,
                StorageUsedMb = quota is null ? 0 : Math.Round((quota.DatabaseBytes + quota.FileBytes) / (1024m * 1024m), 1),
                StorageLimitMb = enabled ? quotas!.PlanOf(c.Code)?.MaxStorageMb ?? 0 : 0,
                UsageMeasuredAt = quota?.MeasuredAt, OverLimitSince = quota?.OverLimitSince, ReadOnly = quota?.ReadOnly == true,
                SystemCreatedAt = c.SystemCreatedAt, SystemModifiedAt = c.SystemModifiedAt,
            };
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
            if (quotas?.Enabled == true && quotaService is not null
                && !string.Equals((await quotaService.QuotasAsync(cancellationToken)).GetValueOrDefault(row.Code)?.PlanCode, Blank(row.PlanCode), StringComparison.OrdinalIgnoreCase))
                scope.RequireStaff();
        }
        return await SaveAsync(row, cancellationToken);
    }

    public override Task DeleteAsync(PlatformCustomer row, CancellationToken cancellationToken)
    {
        Scope.RequireStaff();
        return control.DeleteCustomerAsync(row.Code, cancellationToken);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A newly written organization takes the code as its name until one is set.</summary>
    private async Task<PlatformCustomer> SaveAsync(PlatformCustomer row, CancellationToken cancellationToken)
    {
        await control.SaveCustomerAsync(row.Code, string.IsNullOrWhiteSpace(row.Name) ? row.Code.Trim() : row.Name, row.ContactEmail, cancellationToken,
            row.ExternalOrganizationId, row.Blocked, setExternalOrganization: true);
        var code = EnvironmentProvisioner.NormalizeCustomerCode(row.Code);
        if (quotas?.Enabled == true && quotaService is not null
            && !string.Equals((await quotaService.QuotasAsync(cancellationToken)).GetValueOrDefault(code)?.PlanCode, Blank(row.PlanCode), StringComparison.OrdinalIgnoreCase))
            await quotaService.SetPlanAsync(code, Blank(row.PlanCode), cancellationToken);
        return (await ReadAsync(TableSourceQuery.All, cancellationToken)).First(c => c.Code == code);
    }
}

/// <summary>
/// The control plane's environments. Inserting enqueues creation (or a copy, with <see cref="PlatformEnvironment.CopiedFrom"/>),
/// deleting enqueues dropping its database; an existing one only changes its time zone. An owner only sees and manages
/// those of their organizations and cannot delete a production environment (the only irreversible operation).
/// </summary>
public sealed class PlatformEnvironmentSource(ControlPlaneService control, IAdminCenterAccess access, ICurrentUser user,
    EnvironmentRegistry? registry = null, Hosting.HostingOptions? hosting = null,
    Hosting.ContainerEnvironments? containers = null, Quotas.QuotaOptions? quotas = null, Storage.FileMigrations? migrations = null)
    : TableSource<PlatformEnvironment>
{
    public override TableOperations Operations => TableOperations.Read | TableOperations.Insert | TableOperations.Modify | TableOperations.Delete;

    public override bool CanAccess(ICurrentUser user) => PlatformErrors.Allowed(access, user);

    private AdminCenterScope Scope => access.Scope(user);

    public override async Task<IReadOnlyList<PlatformEnvironment>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
    {
        var scope = Scope;
        var rows = (await control.ListEnvironmentsAsync(cancellationToken))
            .Where(e => scope.Covers(e.Environment.CustomerCode))
            .Where(e => !query.TryGet<string>(nameof(PlatformEnvironment.CustomerCode), out var customer) || e.Environment.CustomerCode == customer)
            .Where(e => !query.TryGet<string>(nameof(PlatformEnvironment.Name), out var name) || e.Environment.Name == name)
            .Select(e => WithHosting(WithLoadState(Row(e.Environment, e.Companies)))).ToList();
        if (scope.IsStaff && migrations is not null)
        {
            var latest = await migrations.LatestByEnvironmentAsync(cancellationToken);
            foreach (var row in rows)
                WithFiles(row, latest.GetValueOrDefault(row.Name));
        }
        else
            foreach (var row in rows)
                row.FileStore = null;
        return rows;
    }

    /// <summary>The file store fields, for platform staff: the latest migration's state and progress.</summary>
    private static void WithFiles(PlatformEnvironment row, FileMigration? migration)
    {
        row.ManagesFiles = true;
        if (migration is null) return;
        var state = migration.Status switch
        {
            FileMigrationStatus.Pending => T("Waiting to start"),
            FileMigrationStatus.Running => T("Moving files"),
            FileMigrationStatus.Completed => T("Completed"),
            FileMigrationStatus.Cancelled => T("Cancelled"),
            _ => T("Failed"),
        };
        row.FileMigration = T("{0}: {1} of {2} files moved, {3} failed", state, migration.Moved, migration.Total, migration.Failed);
        row.FileMigrationError = migration.LastError;
        row.FileMigrationOpen = migration.IsOpen;
        row.FileMigrationRetry = migration.Status is FileMigrationStatus.Failed or FileMigrationStatus.Cancelled;
    }

    /// <summary>Whether containers can be started here and, for a container environment, whether it is running.</summary>
    private PlatformEnvironment WithHosting(PlatformEnvironment row)
    {
        row.ContainersAvailable = hosting?.CanStartContainers == true;
        row.TiersAvailable = row.ContainersAvailable || quotas?.Enabled == true;
        if (row.Hosting == EnvironmentHosting.Container && row.State == EnvironmentState.Active)
            row.ContainerStatus = containers is null ? T("No container provider")
                : containers.StatusOf(row.Name) is (true, var requests) ? T("Running, {0} request(s) in progress", requests)
                : T("Stopped");
        return row;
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
        var hostingChoice = hosting?.CanStartContainers == true ? row.Hosting : (EnvironmentHosting?)null;
        var created = row.CopiedFrom is { Length: > 0 } source
            ? await control.RequestCopyAsync(source, row.Name, row.Type, cancellationToken, hostingChoice)
            : await control.RequestCreateAsync(row.CustomerCode, row.Name, row.Type, row.FirstCompany, cancellationToken, hostingChoice);
        if (row.TierCode is { Length: > 0 } || row.AlwaysOn is not null)
        {
            await control.SetSizeAsync(created.Name, row.TierCode, row.AlwaysOn, Scope.IsStaff, cancellationToken);
            created.TierCode = row.TierCode;
            created.AlwaysOn = row.AlwaysOn;
        }
        if (!string.IsNullOrWhiteSpace(row.TimeZone))
        {
            await control.SetTimeZoneAsync(created.Name, row.TimeZone, cancellationToken);
            created.TimeZone = row.TimeZone.Trim();
        }
        return Row(created, 0);
    }

    /// <summary>
    /// An existing environment only changes its time zone, tier and whether it is always on; name, organization and type do
    /// not change (the card does not allow it).
    /// </summary>
    public override async Task<PlatformEnvironment> ModifyAsync(PlatformEnvironment row, CancellationToken cancellationToken)
    {
        var current = await FindAsync(row.Name, cancellationToken);
        Scope.Require(current.CustomerCode);
        var fileStore = string.IsNullOrWhiteSpace(row.FileStore) ? null : row.FileStore.Trim();
        if (Scope.IsStaff && migrations is not null && fileStore != (string.IsNullOrWhiteSpace(current.FileStore) ? null : current.FileStore))
            await migrations.ChangeEnvironmentStoreAsync(row.Name, fileStore, cancellationToken);
        await control.SetTimeZoneAsync(row.Name, row.TimeZone, cancellationToken);
        if (!string.Equals(current.TierCode, string.IsNullOrWhiteSpace(row.TierCode) ? null : row.TierCode.Trim(), StringComparison.OrdinalIgnoreCase) || current.AlwaysOn != row.AlwaysOn)
            await control.SetSizeAsync(row.Name, row.TierCode, row.AlwaysOn, Scope.IsStaff, cancellationToken);
        return (await ReadAsync(TableSourceQuery.All, cancellationToken)).First(e => e.Name == row.Name);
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
        TimeZone = environment.TimeZone, Hosting = environment.Hosting, TierCode = environment.TierCode, AlwaysOn = environment.AlwaysOn,
        FileStore = environment.FileStore,
        SystemCreatedAt = environment.SystemCreatedAt, SystemModifiedAt = environment.SystemModifiedAt,
    };
}
