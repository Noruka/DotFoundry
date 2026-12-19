# Extensible enums

**English** · [Español](../es/sdk/enums.md)

A field with a set of values that other extensions can extend is declared with `ExtensibleEnum<T>`.
It is a sealed class with one
`public static readonly` field per value; the value's name is the field's and the number it is given is its **ordinal**, which is what
is stored in the database:

```csharp
[Implements<ICustomerStatusPolicy>(Default = typeof(InvoicingAllowed), UnknownValue = typeof(InvoicingBlocked))]
public sealed class CustomerStatus : ExtensibleEnum<CustomerStatus>
{
    [Caption("Active"), Style(FieldStyle.Favorable)] public static readonly CustomerStatus Active = Value(0);
    [Caption("On hold"), Style(FieldStyle.Attention)] public static readonly CustomerStatus OnHold = Value(1);
    [Caption("Closed"), Style(FieldStyle.Unfavorable), Implementation<InvoicingBlocked>]
    public static readonly CustomerStatus Closed = Value(2);
}

[Field("status"), Caption("Status")]
public CustomerStatus Status { get; set; } = CustomerStatus.Active;   // required; CustomerStatus? if it can be missing
```

Another extension adds values to it with a static `[ExtendsEnum]` class. Its values show up in the
card, the list, the filters, the kanban and the API of every environment where both are installed:

```csharp
[ExtendsEnum<CustomerStatus>]
public static class FleetCustomerStatus
{
    [Caption("Fleet review"), Style(FieldStyle.Ambiguous), Implementation<InvoicingBlocked>]
    public static readonly CustomerStatus FleetReview = CustomerStatus.Value(50000);
}
```

- **When to use each**: a closed set that nobody else should extend, or a `[Flags]`, is still
  a C# `enum`; what another extension may want to extend is an `ExtensibleEnum`. Every `ExtensibleEnum` can be
  extended.
- **Values**: each value is a single instance, so `==` compares values (also in LINQ: `c.Status == CustomerStatus.Closed`
  is translated to SQL by the ordinal). `[Caption]`, `[Style]` and `[Obsoleted]` go on the field as in an `enum`; an
  obsolete value is still read and shown, but is not offered when choosing.
- **Ordinals**: chosen by whoever declares the value. The only check is that they are not repeated (there are no ranges
  per extension): two values with the same ordinal or the same name in an environment prevent installing the second extension
  (`DF0171`, `DF0172`). Each extension should use high numbers of its own (50000, 50001…) to avoid clashing with others.
- **Unknown values**: if the extension that added a value is uninstalled, its rows keep the ordinal. They are read as
  an unknown value (`IsUnknown`, name and caption = the number), can be filtered by the number and are saved again
  unchanged; the card shows it as one more option that cannot be chosen again.
- **The environment's values in code**: `IEnumValues` (through the constructor or as a parameter of an action, a subscriber or a
  job) provides `All<T>()`, `TryParse<T>(text, out value)` by name, caption or ordinal and `FromOrdinal<T>(n)`. What you should not
  do is a `switch` over the values: it does not know the ones other extensions add.
- **Behavior per value**: `[Implements<IInterface>(Default = …, UnknownValue = …)]` on the class and
  `[Implementation<Class>]` on each value that does not use the `Default`. `IEnumImplementations.Get<IInterface>(value)`
  creates the value's implementation, resolving its constructor with the extension's and the platform's services; an
  unknown value uses `UnknownValue` and, without it, gives an error that explains it. A value with neither an implementation nor a `Default` is
  `DF0174`. Sample: `SalesInvoiceEvents` in Acme asks the customer status policy whether the customer can be invoiced,
  and Fabrikam blocks the invoices of customers in "Fleet review" with its own.
- **Filters and addresses**: a value is written by its name (`?Status=FleetReview`), its caption or its ordinal, with the
  usual filter syntax (`Active|FleetReview`, `<>Closed`).
- **API**: the field is an OData `EnumType` with the environment's values, by name; an unknown ordinal travels as its
  number and cannot be written.
- **Errors**: the class is not sealed, does not derive from `ExtensibleEnum` of itself, or a value is not `public static readonly`
  (`DF0170`); `[ExtendsEnum]` on a class that is not static, on a C# `enum` or on an enum that is not
  installed (`DF0173`); a page that names a value no installed extension declares (`DF0175`). The analyzer
  warns about `DF0170` and `DF0173` while typing.

Details on how it is stored in [data.md, "Enums"](../data.md#enums); walkthrough `tests/e2e/enums.mjs`.
