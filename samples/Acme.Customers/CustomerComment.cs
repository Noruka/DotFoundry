using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>
/// Comentario sobre un cliente: la muestra de un campo autoincremental
/// (<see cref="EntryNo"/>, la clave, que numera PostgreSQL) y de la inserción en línea (las dos páginas de abajo llevan
/// <c>DelayedInsert</c>: «New» añade una línea en el grid en vez de abrir una ficha).
/// </summary>
[Table("customer_comment"), Caption("Customer Comment")]
public class CustomerComment : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [MaxLength(20)]
    [Field("customer_no"), Caption("Customer No.")]
    [TableRelation(typeof(Customer), DisplayField = nameof(Customer.Name), OnDelete = RelationDelete.Cascade)]
    public string CustomerNo { get; set; } = string.Empty;

    [Field("date"), Caption("Date")]
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [MaxLength(250)]
    [Field("comment"), Caption("Comment")]
    public string Comment { get; set; } = string.Empty;

    public override void OnInsert()
    {
        TestField(CustomerNo, nameof(CustomerNo));
        TestField(Comment, nameof(Comment));
    }
}

/// <summary>Todos los comentarios, con inserción en línea: el número de cliente se escribe en la propia línea.</summary>
[Page(UsageCategory.Lists, DelayedInsert = true), Caption("Customer Comments")]
public class CustomerCommentList : ListPage<CustomerComment>
{
    protected override void Build(ListBuilder<CustomerComment> list)
    {
        list.Column(c => c.EntryNo).Width(110);
        list.Column(c => c.CustomerNo).Width(200);
        list.Column(c => c.Date).Width(140);
        list.Column(c => c.Comment);
        list.OrderBy(c => c.EntryNo);
    }
}

/// <summary>Los comentarios de un cliente dentro de su ficha: la línea nueva hereda el cliente del enlace.</summary>
[Page(DelayedInsert = true), Caption("Comments")]
public class CustomerCommentsPart : ListPartPage<CustomerComment>
{
    protected override void Build(ListBuilder<CustomerComment> list)
    {
        list.Column(c => c.EntryNo).Width(110);
        list.Column(c => c.Date).Width(140);
        list.Column(c => c.Comment);
        list.OrderBy(c => c.EntryNo);
        list.Paging(PagingMode.Pages, 10);
    }
}
