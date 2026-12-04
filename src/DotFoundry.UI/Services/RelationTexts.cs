using System.Collections.Concurrent;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Tables;

namespace DotFoundry.UI.Services;

/// <summary>
/// The display text of a related row, for relations that hide their key (<see cref="TableRelationAttribute.ShowKey"/>).
/// Cached per circuit by table and key: those relations point to small tables of technical keys, so a list asks once
/// per distinct value.
/// </summary>
public sealed class RelationTexts(TableService tables)
{
    private readonly ConcurrentDictionary<(string Table, string Key), Task<string?>> _texts = new();

    /// <summary>Whether the field shows the related row's text instead of its own value.</summary>
    public static bool Applies(FieldMetadata field) => field.Relation is { ShowKey: false, DisplayField: not null };

    /// <summary>The display text of the row the value points to, or null when there is none.</summary>
    public Task<string?> TextAsync(FieldMetadata field, object? value)
    {
        if (!Applies(field) || value is null or "") return Task.FromResult<string?>(null);
        var relation = field.Relation!;
        var key = FieldDisplay.Text(value);
        return _texts.GetOrAdd((relation.Table.Name, key), _ => LoadAsync(field, value));
    }

    /// <summary>Someone who cannot read the related table sees the stored value, as without this.</summary>
    private async Task<string?> LoadAsync(FieldMetadata field, object value)
    {
        try
        {
            var row = await tables.FindRelatedAsync(field, value);
            return row is null ? null : FieldDisplay.Text(field.Relation!.DisplayField!.GetValue(row)) is { Length: > 0 } text ? text : null;
        }
        catch (DotFoundry.Security.PermissionDeniedException)
        {
            return null;
        }
    }
}
