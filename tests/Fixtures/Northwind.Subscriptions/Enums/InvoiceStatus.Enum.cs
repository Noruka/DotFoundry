using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

public enum InvoiceStatus
{
    [Style(FieldStyle.Subordinate)] Draft,
    [Style(FieldStyle.Attention)] Issued,
    [Style(FieldStyle.Favorable)] Paid,
    [Style(FieldStyle.Unfavorable)] Void,
}
