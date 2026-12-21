using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// A compiled field rule or change reaction (<see cref="IValidations{TEntity}"/>, <see cref="Pages.IPageValidations{TEntity}"/>):
/// the field it belongs to, the fields it also depends on and who declared it.
/// </summary>
public sealed class FieldValidation
{
    internal FieldValidation(FieldMetadata field, IReadOnlyList<FieldMetadata> dependsOn, Type declaredBy, ValidationDefinition definition)
    {
        Field = field;
        DependsOn = dependsOn;
        DeclaredBy = declaredBy;
        Definition = definition;
    }

    /// <summary>The field the rule or reaction is declared for.</summary>
    public FieldMetadata Field { get; }

    /// <summary>Other fields whose change also runs the rule (<c>DependsOn</c>).</summary>
    public IReadOnlyList<FieldMetadata> DependsOn { get; }

    /// <summary>The table, table extension, page or page extension that declared it.</summary>
    public Type DeclaredBy { get; }

    /// <summary>A change reaction (<c>OnChange</c>) rather than a rule.</summary>
    public bool IsReaction => Definition.Reaction is not null;

    /// <summary>It reads other tables (<c>MustAsync</c>, an <c>OnChange</c> with data access) or uses the page context.</summary>
    public bool NeedsData => Definition.Needs != ValidationNeeds.None;

    /// <summary>A check of the rule is a warning (<see cref="Severity.Warning"/>), which is shown to the user.</summary>
    public bool HasWarnings => Definition.HasWarnings;

    /// <summary>The names of the rule's checks, in order (<c>NotEmpty</c>, <c>Must</c>…); empty for a reaction.</summary>
    public IReadOnlyList<string> Checks => [.. Definition.Checks.Select(c => c.Name)];

    internal ValidationDefinition Definition { get; }

    /// <summary>Whether a change of <paramref name="changed"/> runs it: its own field, or one it depends on (rules only).</summary>
    public bool RunsOn(FieldMetadata changed) => Field == changed || (!IsReaction && DependsOn.Contains(changed));
}
