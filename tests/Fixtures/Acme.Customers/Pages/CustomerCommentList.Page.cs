using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>All comments, with inline insertion: the customer number is entered on the line itself.</summary>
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
