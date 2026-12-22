using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

/// <summary>
/// The environment's companies as a platform page, *Companies*. Creating a company runs the extensions' per-company install
/// steps; deleting it deletes its rows in every per-company table (<see cref="CompanySource"/>). "Open" switches the
/// session to that company.
/// </summary>
[Page(UsageCategory.Administration), Caption("Companies")]
public class CompanyList : ListPage<Company>
{
    protected override void Build(ListBuilder<Company> list)
    {
        list.Column(c => c.Name).Width(220);
        list.Column(c => c.DisplayName);
        list.Column(c => c.Status).Control(FieldControl.Badge).Width(130);
        list.Column(c => c.StatusMessage);
        list.CardPage<CompanyCard>();
        list.OrderBy(c => c.Name);
        // A copy in progress reloads itself until it finishes.
        list.RefreshWhile(c => c.Status == CompanyStatus.Copying);
    }

    [PageAction("Open", Icon = Icon.LogIn, Promoted = true, Permission = "Read", Tooltip = "Work in this company.", Enabled = nameof(IsActive))]
    public void Open(Company company, ActionContext<Company> context) => CompanyActions.Open(company, context);

    [PageAction("Copy", Icon = Icon.Copy, Promoted = true, Tooltip = "Create a new company with all the data of this one.", Enabled = nameof(IsActive))]
    public Task Copy(Company company, CopyCompanyOptions options, CompanyCopier copier, ActionContext<Company> context) => CompanyActions.CopyAsync(company, options, copier, context);

    public bool IsActive(Company company) => CompanyActions.IsActive(company);
}

[Page(DelayedInsert = true), Caption("Company")]
public class CompanyCard : CardPage<Company>
{
    protected override void Build(CardBuilder<Company> card)
    {
        card.Group("General", g =>
        {
            g.Field(c => c.Name);
            g.Field(c => c.DisplayName);
            g.Field(c => c.Status).Control(FieldControl.Badge).ReadOnly();
            g.Field(c => c.StatusMessage).ReadOnly();
        });
        card.NewDialog();
    }

    [PageAction("Open", Icon = Icon.LogIn, Promoted = true, Permission = "Read", Tooltip = "Work in this company.", Enabled = nameof(IsActive))]
    public void Open(Company company, ActionContext<Company> context) => CompanyActions.Open(company, context);

    [PageAction("Copy", Icon = Icon.Copy, Promoted = true, Tooltip = "Create a new company with all the data of this one.", Enabled = nameof(IsActive))]
    public Task Copy(Company company, CopyCompanyOptions options, CompanyCopier copier, ActionContext<Company> context) => CompanyActions.CopyAsync(company, options, copier, context);

    public bool IsActive(Company company) => CompanyActions.IsActive(company);
}

/// <summary>What "Copy" asks for: the new company's name (same rules as "New") and its display name.</summary>
[Table("copy_company_options", Type = TableType.Virtual), Caption("Copy Company")]
public class CopyCompanyOptions : TableEntity
{
    [MaxLength(30), Field("new_name"), Caption("New Company Name")]
    public string NewName { get; set; } = string.Empty;

    [MaxLength(100), Field("display_name"), Caption("Display name")]
    public string DisplayName { get; set; } = string.Empty;
}

internal static class CompanyActions
{
    /// <summary>To the environment's home page with <c>?company=</c>: the environment address stores the company and reloads.</summary>
    public static void Open(Company company, ActionContext context) => context.Hyperlink("?company=" + Uri.EscapeDataString(company.Name));

    public static bool IsActive(Company company) => company.Status == CompanyStatus.Active;

    /// <summary>Records the copy and enqueues it; the list shows the new company as "Copying" until it finishes.</summary>
    public static async Task CopyAsync(Company company, CopyCompanyOptions options, CompanyCopier copier, ActionContext context)
    {
        if (string.IsNullOrWhiteSpace(options.NewName))
            throw new PlatformException(T("Give the name of the new company."));
        var created = await copier.StartAsync(company.Name, options.NewName, options.DisplayName, context.CancellationToken);
        context.Message(created.Status == CompanyStatus.Copying
            ? T("Company '{0}' is being copied from '{1}'. It can be used when its status is Active.", created.Name, company.Name)
            : T("Company '{0}' copied from '{1}'.", created.Name, company.Name));
    }
}

/// <summary>Every company write goes through <see cref="CompanyService"/> (per-company install, data deletion, and the change notice the company picker listens to).</summary>
public sealed class CompanySource(CompanyService companies) : TableSource<Company>
{
    public override async Task<Company> InsertAsync(Company row, CancellationToken cancellationToken)
        => await companies.CreateAsync(row.Name, row.DisplayName, cancellationToken);

    public override Task<Company> ModifyAsync(Company row, CancellationToken cancellationToken)
        => companies.RenameAsync(row.Name, row.DisplayName, cancellationToken);

    public override Task DeleteAsync(Company row, CancellationToken cancellationToken) => companies.DeleteAsync(row.Name, cancellationToken);
}
