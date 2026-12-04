using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

/// <summary>
/// What "Mark as lost" asks for before closing: the action options, a virtual table with no source that the UI shows in a
/// dialog and the API receives as parameters (<c>DotFoundry.markLost</c> with <c>{"closedOn": "…"}</c>).
/// </summary>
[Table("lose_options", Type = TableType.Virtual), Caption("Mark as Lost")]
public class LoseOptions : TableEntity
{
    [Field("closed_on"), Caption("Closed On")]
    public DateOnly ClosedOn { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(ClosedOn) && ClosedOn > DateOnly.FromDateTime(DateTime.UtcNow))
            throw new FieldValidationException(nameof(ClosedOn), T("The close date cannot be in the future."));
    }
}
