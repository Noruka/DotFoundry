# Validation rules

**English** · [Español](../es/sdk/validations.md)

A table declares its business rules field by field, with a typed builder: which values a field accepts and what happens
when it changes. Rules run when the user changes a field (on a card, in an editable list, in a worksheet), when code calls
`data.ValidateAsync`, and again when the row is saved from any path, the API included. When several rules fail, the user
sees every message at once.

```csharp
public class Customer : TableEntity, IValidations<Customer>
{
    [Key, MaxLength(20)] public string No { get; set; } = "";
    [MaxLength(100)] public string Name { get; set; } = "";
    [MaxLength(80)] public string? Email { get; set; }
    [MaxLength(10)] public string Country { get; set; } = "";
    [MaxLength(10)] public string? PostCode { get; set; }
    public decimal CreditLimit { get; set; }
    public decimal DiscountPct { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }

    public static void Validations(ValidationBuilder<Customer> v)
    {
        v.RuleFor(x => x.Name).NotEmpty();
        v.RuleFor(x => x.Email).EmailAddress();
        v.RuleFor(x => x.CreditLimit).InclusiveBetween(0m, 1_000_000m);
        v.RuleFor(x => x.DiscountPct).LessThanOrEqualTo(30m).WithSeverity(Severity.Warning)
            .WithMessage(T("A discount above 30 % needs the sales manager's approval."));
        v.RuleFor(x => x.PostCode).Matches("^[0-9]{5}$").When(x => x.Country == "ES");
        v.RuleFor(x => x.EndDate).Must((x, end) => end is null || x.StartDate is null || end >= x.StartDate)
            .WithMessage(T("The end date cannot be before the start date.")).DependsOn(x => x.StartDate);
        v.RuleFor(x => x.Country).MustAsync(async (x, code, data, ct) => await data.FindAsync<Country>(code) is not null);

        v.OnChange(x => x.Country, x => x.Country = x.Country.ToUpperInvariant());
    }
}
```

`Validations` is static and runs once, when the extension is loaded: it describes the rules, it does not check
anything. The field in every lambda is a property of the table, so a rename is a compile error, not a broken string.

## Rules: `RuleFor`

`RuleFor(x => x.Field)` starts a rule for one stored field, followed by one or more checks. The checks of a rule run in
order and the rule stops at the first one that fails, so `NotEmpty().MaximumLength(30)` reports one message, not two.
Each rule is independent: on save every rule runs and every failure is reported.

| Check | Fails when |
|---|---|
| `NotEmpty()` | The value is null, an empty or blank text, or its type's default (`0`, `false`, `Guid.Empty`, the first enum value) |
| `Empty()` | The value is not empty in that sense |
| `NotNull()` | The value is null |
| `Equal(v)`, `NotEqual(v)` | The value is not / is `v` |
| `GreaterThan(v)`, `GreaterThanOrEqualTo(v)`, `LessThan(v)`, `LessThanOrEqualTo(v)` | The comparison is false |
| `InclusiveBetween(a, b)`, `ExclusiveBetween(a, b)` | The value is outside the range (with or without its limits) |
| `MaximumLength(n)`, `MinimumLength(n)`, `Length(min, max)` | A text is longer or shorter |
| `Matches(pattern)` | A text does not match the regular expression |
| `EmailAddress()` | A text is not an email address |
| `Must(v => …)`, `Must((x, v) => …)` | The predicate returns `false`; the second form also receives the row |
| `MustAsync((x, v, data, ct) => …)` | The asynchronous predicate returns `false`; it can read other tables with `IDataContext` |

A null value passes every check except `NotEmpty` and `NotNull`, so an optional field is only checked when it has a
value. The text checks only apply to `string` fields. The default messages use the field's caption in the user's
language ("Credit Limit must be between 0 and 1000000.").

After the checks, these modifiers shape the rule:

- `When(x => …)` and `Unless(x => …)` decide whether the whole rule runs for that row.
- `WithMessage("…")` replaces the message of the check right before it; `WithMessage(x => …)` builds it from the row.
  Pass the text through `T(…)` so it is translated ([Languages](../languages.md)).
- `WithSeverity(Severity.Warning)` turns the check right before it into a warning: the user sees it as a notice on the
  page, and the value is accepted. On save, warnings never block.
- `DependsOn(x => x.Other, …)` runs the rule again when one of those fields changes, so a rule on `EndDate` that compares
  with `StartDate` is also checked when the start date changes. The error is shown on the field the user changed.

## Reactions: `OnChange`

`OnChange(x => x.Field, …)` runs after a field's new value has passed its rules, to update other fields of the row:
recalculate a price, copy a description, normalize a text. It receives the row, and in its asynchronous form an
`IDataContext` to read other tables:

```csharp
v.OnChange(x => x.ItemNo, async (x, data, ct) =>
{
    var item = await data.GetAsync<Item>(x.ItemNo);
    x.Description = item.Description;
    x.UnitPrice = item.UnitPrice;
});
```

A reaction runs only when that field changes from the UI or from `data.ValidateAsync`; it does not run on save. If a
reaction throws, the change is undone.

## On a field change

When the user changes a field, or code calls `data.ValidateAsync(row, x => x.Field, value)`:

1. The new value is assigned.
2. The `OnBeforeValidate` subscribers run ([Events](events.md#before-validating-a-field-onbeforevalidate-and-validating-from-code)).
3. The rules of that field, and those that depend on it, run: the table's, those of its table extensions and, on a
   page, the page's. Every failure is reported together, under the field.
4. The `OnChange` reactions of the table and of its extensions run.
5. The `OnAfterValidate` subscribers run.
6. On a page, the page's reactions run.

If any step fails, the row goes back to the values it had before the change, the reactions' changes included. The
attribute rules (`[MaxLength]`, `[NotBlank]`, `[MinValue]`…) are checked as before ([Fields](fields.md#field-properties)).

## On save

Before a row is written, from the card, a list, the API, a job or code, the rules run again:

- **New row**: every rule of the table and its extensions.
- **Modified row**: the rules of the fields whose value changed, and those that depend on them. A row saved before a
  rule existed can still be edited without fixing every old value.

All the errors of the save are reported together with those of the field attributes: on the card each one goes under
its field, and the API answers `400` with every error in `details` ([Calling the API, "Errors"](../api.md#10-errors)). Reactions and page
rules do not run on save.

## Checking without saving: `CheckAsync`

`data.CheckAsync(row)` runs every rule of the row's table as on insert and returns a `ValidationResult` instead of
throwing: `IsValid`, `Errors` and `Warnings`, each a `UserError` with its field. Use it before an action that should
only continue with valid rows:

```csharp
var result = await data.CheckAsync(order, cancellationToken);
if (!result.IsValid) throw new CollectedErrorsException(result.Errors);
```

## Table extensions

A table extension declares rules for its own fields in the same way, and adds rules to the base table's fields with
`Base<T>()`. It can only add rules: it cannot remove or replace those of the table.

```csharp
[ExtendsTable<Customer>]
public class CustomerFleet : TableExtension<Customer>, IValidations<CustomerFleet>
{
    public decimal FleetDiscount { get; set; }

    public static void Validations(ValidationBuilder<CustomerFleet> v)
    {
        v.RuleFor(x => x.FleetDiscount).InclusiveBetween(0m, 50m);
        v.Base<Customer>().RuleFor(c => c.Email).NotEmpty().WithMessage(T("Fleet customers need an email address."));
    }
}
```

Rules declared by an extension run with that extension's permissions, as its other code does.

## Page rules: `IPageValidations`

A page can add rules and reactions that only apply when the user edits the row on that page, for example a stricter
check on a simplified entry page. They run after the table's rules and reactions, receive a `PageContext` (the user,
the time, dialogs) and never run from the API, from code or on save:

```csharp
public class QuickCustomerCard : CardPage<Customer>, IPageValidations<Customer>
{
    public static void Validations(ValidationBuilder<Customer> v)
    {
        v.RuleFor(x => x.CreditLimit).LessThanOrEqualTo(5_000m)
            .WithMessage(T("Customers created here start with a credit limit of 5000 or less."));
        v.OnChange(x => x.Country, async (x, page) =>
        {
            if (x.Country != "ES" && !await page.ConfirmAsync(T("Foreign customers need a VAT number. Continue?")))
                throw new PlatformException(T("The country was not changed."));
        });
    }
}
```

A page extension declares them with the same interface on the page extension class. Only pages where the user edits
fields can have them: cards, lists, list parts and worksheets.

## Errors

| Code | When |
|---|---|
| `DF0540` | A rule or reaction names something that is not a stored field of the table, or `Base<T>()` names a table the extension does not extend |
| `DF0541` | A table rule or reaction uses the `PageContext`, which only exists on a page |
| `DF0542` | `RuleFor` without any check |
| `DF0543` | Page rules on a page where fields cannot be edited |

`CommitAsync` inside a rule or a reaction is refused at runtime and reported by the analyzer (`DF0192`).
Full catalog in [Error codes](../errors.md).
