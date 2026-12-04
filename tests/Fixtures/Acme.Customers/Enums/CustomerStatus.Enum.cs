using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>
/// The customer's commercial status: an extensible enum, so another extension can add values (Fabrikam adds
/// "Fleet review"). Each value carries the style used to render it as a badge and its invoicing policy
/// (<c>implements</c>): a value that does not specify one uses <see cref="InvoicingAllowed"/>; a value from an
/// uninstalled extension uses <see cref="InvoicingBlocked"/>.
/// </summary>
[Implements(typeof(ICustomerStatusPolicy), Default = typeof(InvoicingAllowed), UnknownValue = typeof(InvoicingBlocked))]
public sealed class CustomerStatus : ExtensibleEnum<CustomerStatus>
{
    [Caption("Active"), Style(FieldStyle.Favorable)] public static readonly CustomerStatus Active = Value(0);
    [Caption("On hold"), Style(FieldStyle.Attention)] public static readonly CustomerStatus OnHold = Value(1);
    [Caption("Closed"), Style(FieldStyle.Unfavorable), Implementation(typeof(InvoicingBlocked))] public static readonly CustomerStatus Closed = Value(2);
}
