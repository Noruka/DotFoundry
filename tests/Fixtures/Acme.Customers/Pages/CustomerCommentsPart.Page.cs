using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>A customer's comments inside its card: the new line inherits the customer from the link.</summary>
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
