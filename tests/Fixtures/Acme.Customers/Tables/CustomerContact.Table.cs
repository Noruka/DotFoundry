using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>
/// A customer's contact person: the "child" table used to show subpages (a ListPart on the customer card and in the
/// list's FactBox pane). <see cref="CustomerNo"/> is the field that links to the customer.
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
