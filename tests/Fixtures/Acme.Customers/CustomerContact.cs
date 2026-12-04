using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>
/// Persona de contacto de un cliente: la tabla «hija» con la que se muestran las subpáginas (un ListPart en la ficha del
/// cliente y en el panel de FactBoxes de la lista). <see cref="CustomerNo"/> es el campo por el que se enlaza con el cliente.
/// </summary>
[Table("customer_contact"), Caption("Customer Contact")]
public class CustomerContact : TableEntity
{
    [MaxLength(20)]
    [Field("customer_no"), Caption("Customer No.")]
    public string CustomerNo { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(80)]
    [Field("email"), Caption("E-Mail")]
    public string? Email { get; set; }

    [MaxLength(30)]
    [Field("phone"), Caption("Phone")]
    public string? Phone { get; set; }

    [Field("primary"), Caption("Primary")]
    public bool Primary { get; set; }

    public override void OnInsert()
    {
        TestField(CustomerNo, nameof(CustomerNo));
        TestField(Name, nameof(Name));
    }
}
