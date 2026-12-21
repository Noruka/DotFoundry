# Fields and validation

**English** · [Español](../es/sdk/fields.md)

A field is a public read/write property of a table. Its C# type decides the column type and the control the UI renders
it with; attributes add rules that the platform enforces on every save, from the UI, the API or code.

```csharp
public class Customer : TableEntity
{
    [Key, MaxLength(20), NotBlank] public string No { get; set; } = "";
    [MaxLength(100)] public string Name { get; set; } = "";
    [DecimalPlaces(2, 2), MinValue(0), ToolTip("The most the customer may owe before new orders are blocked.")]
    public decimal CreditLimit { get; set; }
    public CustomerKind Kind { get; set; }                      // an enum
    public bool Blocked { get; set; }
    [Caption("E-Mail"), MaxLength(80)] public string? Email { get; set; }
    [Secret, MaxLength(200)] public string? ApiKey { get; set; }
}
```

## Declare a field

- **Name and caption.** The column is the property name in snake_case (`CreditLimit` → `credit_limit`), or the one
  given with `[Field("…")]`; as with tables, renaming a property without `[Field]` renames the column. The caption is
  `[Caption("…")]` or the property name split into words ("Credit Limit"). `[NotMapped]` leaves a property out.
- **Tooltip.** `[ToolTip("…")]` is a short explanation shown when the pointer rests on the field's caption on a card or
  on its column header in a list, on every page that shows the field, and it describes the property in an API page's
  `$metadata`. Like a caption it is a translation key. A page can give its own text with `.ToolTip("…")`
  ([Pages](pages.md#field-tooltips-and-page-about-text)). The analyzer suggests one for every field without it (`DF0580`,
  information only: it never fails a build).
- **Types.** Text (`string`, with `[MaxLength]` for a `varchar`), numbers (`int`, `long`, `short`, `decimal`, `double`,
  `float`), `bool`, dates and times (`DateOnly`, `TimeOnly`, `DateTime`, `DateTimeOffset`), `Guid`, `byte[]`, C# enums
  (also `[Flags]`), [extensible enums](enums.md) and JSON columns ([JSON fields](../data.md#json-fields-jsonb)). A
  nullable type (`string?`, `decimal?`) makes the field optional. Each type has a default control
  ([Controls and layouts](../components.md#default-control)).
- **Defaults.** A new row takes the value the property initializer gives it.
- **Other kinds of field.** A field can point to another table ([Relations](relations.md)), be calculated from
  another table ([FlowFields](flowfields.md)) or from the row itself ([Computed fields](computed-fields.md)), store a
  file ([`[Media]` fields](files.md)) or a user ([User fields](#user-fields-usercode-and-me)).
- **Business rules.** A rule that depends on other fields or tables, and what happens when a field changes, are declared
  field by field with `IValidations<T>` ([Validation rules](validations.md)), or in a subscriber of another extension
  ([Events](events.md#before-validating-a-field-onbeforevalidate-and-validating-from-code)).

## Field properties

`[MaxLength]`, `[NotBlank]`, `[MinValue]`/`[MaxValue]`, `[DecimalPlaces]`, `[BlankZero]` and `[Secret]` (text encrypted in the database,
left out of the API, Excel and the change log; see [Secret fields](../data.md#secret-fields)) are set on the table's
property (or a table extension's). The platform enforces the rule when validating the field and when saving through
any path, including the extension's code, so there is no need to repeat it in a [validation rule](validations.md). Table of
attributes, messages and paths in [data.md, "Field properties"](../data.md#field-properties); sample in
`Acme.Customers/Tables/Customer.Table.cs` (`No`, `CreditLimit`, `DiscountPct`, `MonthlyOrders`).

## Check a field: `TestField`

`TestField` checks a field's value from a hook or on any row (`invoice.TestField(invoice.Status, …)`). It has two forms:

- `TestField(Name)` fails if the field holds its type's default value: null, an empty or blank text, `0`, `false`, the
  default date or time, `Guid.Empty` or an enum value with ordinal 0. Message: "Name must have a value."
- `TestField(Status, DocumentStatus.Open)` fails if the field holds any other value (text is compared exactly, and a
  null text equals `""`). Message: "Status must be equal to 'Open'. Current value is 'Released'."

Both throw `FieldValidationException` for that field, so the card shows the error next to it. The field name is taken
from the expression and the message shows its caption in the user's language. Do not pass the name yourself:
`TestField(Code, nameof(Code))` is analyzer error `DF0135`, because on a text field the second argument is the value it
must have.

```csharp
public override void OnInsert()
{
    TestField(CustomerNo);
    TestField(Status, DocumentStatus.Open);
}
```

## User fields (`[UserCode]`) and `%me`

To relate a record to a user: `[UserCode]` on a text field stores the code of a platform
user (`ICurrentUser.UserCode`, see [security](../security.md#user-code)). The card edits it with a lookup that
searches users by code, name or email; on validation the code is stored in uppercase and one that does not exist is rejected
(`'X' is not a user.`). It also works on a calculated field (a `Lookup` of another table's user field), which is rendered and filtered the
same way.

In a filter, `%me` is the code of the person querying: in lists, views, widgets, actions (`ActionContext.User.UserCode`) and
deletion filters. Without a user (an M2M client, a job), `%me` matches nothing. Sample in Northwind.Helpdesk:

```csharp
[UserCode, MaxLength(50), Field("user_code"), Caption("User")]
public string? UserCode { get; set; }                                   // Agent: the user who works as the agent

[UserCode, MaxLength(50), Field("agent_user"), Caption("Agent User"), Computed]
public string? AgentUser { get; set; }                                  // Ticket: the assigned agent's user
// In Ticket.Computed:
c.Field(x => x.AgentUser).Lookup<Agent>(a => a.UserCode, (x, a) => a.Code == x.AgentCode);

list.View("My tickets", v => v.Where(t => t.Status, Ticket.OpenFilter).Where(t => t.AgentUser, "%me"));
```

`[UserCode]` on something that is not text or together with `[TableRelation]` or `[FlowFilterField]` is `DF0087`. There is no platform "User
Setup" table: each extension stores its per-user configuration in its own table with a `[UserCode]` field
as the key.
