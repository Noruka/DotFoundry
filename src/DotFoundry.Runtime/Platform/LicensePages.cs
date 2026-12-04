using System.ComponentModel.DataAnnotations;
using DotFoundry.Data;
using DotFoundry.Licensing;
using DotFoundry.Pages;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Platform;

/// <summary>
/// La licencia de una extensión cargada en el entorno (24/11/2026):
/// producto, estado, hasta cuándo y si quien mira ocupa asiento. Tabla virtual sobre <see cref="IEntitlements"/>.
/// </summary>
[Table("extension_license", Type = TableType.Virtual), Caption("Extension License")]
public class ExtensionLicenseEntry : TableEntity
{
    [Key, MaxLength(100), Field("extension_id"), Caption("Extension ID")]
    public string ExtensionId { get; set; } = string.Empty;

    [MaxLength(200), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(100), Field("product"), Caption("Product")]
    public string? Product { get; set; }

    [Field("status"), Caption("Status")]
    public LicenseStatus Status { get; set; }

    [Field("valid_until"), Caption("Valid until")]
    public DateTimeOffset? ValidUntil { get; set; }

    [Field("has_seat"), Caption("Seat")]
    public bool HasSeat { get; set; }

    [MaxLength(500), Field("modules"), Caption("Modules")]
    public string? Modules { get; set; }
}

/// <summary>Las licencias de las extensiones del entorno. Sin licenciador, todas salen como libres.</summary>
[Page(UsageCategory.Administration), Caption("Extension licenses")]
public class ExtensionLicenseList : ListPage<ExtensionLicenseEntry>
{
    protected override void Build(ListBuilder<ExtensionLicenseEntry> list)
    {
        list.Column(e => e.Name);
        list.Column(e => e.ExtensionId).Width(220);
        list.Column(e => e.Product).Width(160);
        list.Column(e => e.Status).Control(FieldControl.Badge).Width(130);
        list.Column(e => e.ValidUntil).Width(170);
        list.Column(e => e.HasSeat).Width(90);
        list.Column(e => e.Modules).Width(220);
        list.OrderBy(e => e.Name);
    }
}

/// <summary>Una fila por extensión del modelo del entorno de la sesión, con la licencia que ve quien pregunta.</summary>
public sealed class ExtensionLicenseSource(IMetadataModelProvider models, IEntitlements entitlements) : TableSource<ExtensionLicenseEntry>
{
    public override Task<IReadOnlyList<ExtensionLicenseEntry>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ExtensionLicenseEntry>>([.. models.Current.Extensions.Select(e =>
        {
            var license = entitlements.Of(e.Id);
            return new ExtensionLicenseEntry
            {
                ExtensionId = e.Id, Name = e.Name, Product = license.Product, Status = license.Status, ValidUntil = license.ValidUntil,
                HasSeat = license.HasSeat, Modules = license.Modules.Count == 0 ? null : string.Join(", ", license.Modules),
            };
        })]);
}
