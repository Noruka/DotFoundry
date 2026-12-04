using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Platform;

/// <summary>
/// Empresas del entorno como página de la plataforma (15/10/2026), *Companies*. Crear una
/// empresa corre los pasos de instalación por empresa de las extensiones; borrarla borra sus filas en todas las tablas
/// por empresa (<see cref="CompanySource"/>). «Open» cambia la sesión a esa empresa.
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
        // Una copia en curso se relee sola hasta que termina (20/11/2026).
        list.RefreshWhile(c => c.Status == CompanyStatus.Copying);
    }

    [PageAction("Open", Icon = "log-in", Promoted = true, Permission = "Read", Tooltip = "Work in this company.", Enabled = nameof(IsActive))]
    public void Open(Company company, ActionContext<Company> context) => CompanyActions.Open(company, context);

    [PageAction("Copy", Icon = "copy", Promoted = true, Tooltip = "Create a new company with all the data of this one.", Enabled = nameof(IsActive))]
    public Task Copy(Company company, CopyCompanyOptions options, CompanyCopier copier, ActionContext<Company> context) => CompanyActions.CopyAsync(company, options, copier, context);

    public bool IsActive(Company company) => CompanyActions.IsActive(company);
}

[Page, Caption("Company")]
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
    }

    [PageAction("Open", Icon = "log-in", Promoted = true, Permission = "Read", Tooltip = "Work in this company.", Enabled = nameof(IsActive))]
    public void Open(Company company, ActionContext<Company> context) => CompanyActions.Open(company, context);

    [PageAction("Copy", Icon = "copy", Promoted = true, Tooltip = "Create a new company with all the data of this one.", Enabled = nameof(IsActive))]
    public Task Copy(Company company, CopyCompanyOptions options, CompanyCopier copier, ActionContext<Company> context) => CompanyActions.CopyAsync(company, options, copier, context);

    public bool IsActive(Company company) => CompanyActions.IsActive(company);
}

/// <summary>Lo que pide «Copy»: el nombre de la empresa nueva (las mismas reglas que «New») y su nombre visible.</summary>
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
    /// <summary>A la página de inicio del entorno con <c>?company=</c>: la dirección del entorno guarda la empresa y recarga.</summary>
    public static void Open(Company company, ActionContext context) => context.Hyperlink("?company=" + Uri.EscapeDataString(company.Name));

    public static bool IsActive(Company company) => company.Status == CompanyStatus.Active;

    /// <summary>Registra la copia y la encola; la lista muestra la empresa nueva en «Copying» hasta que termina.</summary>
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

/// <summary>Crear y borrar empresas pasa por <see cref="CompanyService"/> (instalación por empresa, borrado de sus datos); cambiar el nombre visible, por EF Core.</summary>
public sealed class CompanySource(CompanyService companies) : TableSource<Company>
{
    public override async Task<Company> InsertAsync(Company row, CancellationToken cancellationToken)
        => await companies.CreateAsync(row.Name, row.DisplayName, cancellationToken);

    public override Task DeleteAsync(Company row, CancellationToken cancellationToken) => companies.DeleteAsync(row.Name, cancellationToken);
}
