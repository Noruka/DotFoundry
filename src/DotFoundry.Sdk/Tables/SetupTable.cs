using System.ComponentModel.DataAnnotations;

namespace DotFoundry.Tables;

/// <summary>
/// Single-row setup table (an extension's sales setup, for example): the key is <see cref="PrimaryKey"/>, always
/// empty, and the row is created with the C# default values the first time it is read
/// (<see cref="IDataContext.SetupAsync{TSetup}"/>) or its page is opened (<c>SetupPage&lt;T&gt;</c>). Per company
/// unless <c>[Table(…, DataPerCompany = false)]</c>. Declares no other <c>[Key]</c> fields (<c>DF0080</c>).
/// </summary>
public abstract class SetupTable : TableEntity
{
    /// <summary>The key of the single row: always the empty string.</summary>
    [Key, MaxLength(10)]
    [Field("primary_key"), Caption("Primary Key")]
    public string PrimaryKey { get; set; } = string.Empty;

    public override void OnInsert() => PrimaryKey = string.Empty;
}
