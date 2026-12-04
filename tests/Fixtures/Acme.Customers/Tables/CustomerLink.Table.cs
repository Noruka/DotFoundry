using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Customers;

/// <summary>
/// A relationship between two customers: the links table of the diagram sample. Each row is an arrow from
/// <see cref="FromNo"/> to <see cref="ToNo"/> in <see cref="CustomerNetworkDiagram"/>; both fields have
/// <see cref="TableRelationAttribute"/>, so they are foreign keys and the card picks them from a drop-down.
/// </summary>
[Table("customer_link"), Caption("Customer Link")]
public class CustomerLink : TableEntity
{
    [MaxLength(20)]
    [Field("from_no"), Caption("From Customer")]
    [TableRelation(typeof(Customer), DisplayField = nameof(Customer.Name), OnDelete = RelationDelete.Cascade)]
    public string FromNo { get; set; } = string.Empty;

    [MaxLength(20)]
    [Field("to_no"), Caption("To Customer")]
    [TableRelation(typeof(Customer), DisplayField = nameof(Customer.Name), OnDelete = RelationDelete.Cascade)]
    public string ToNo { get; set; } = string.Empty;

    [Field("kind"), Caption("Kind")]
    public CustomerLinkKind Kind { get; set; } = CustomerLinkKind.Partner;

    [MaxLength(100)]
    [Field("description"), Caption("Description")]
    public string? Description { get; set; }

    public override void OnInsert()
    {
        TestField(FromNo, nameof(FromNo));
        TestField(ToNo, nameof(ToNo));
        if (FromNo == ToNo)
            throw new PlatformException(T("A customer cannot be linked to itself."));
    }

    public override void OnModify()
    {
        if (FromNo == ToNo)
            throw new PlatformException(T("A customer cannot be linked to itself."));
    }
}
