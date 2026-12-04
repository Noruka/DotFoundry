using System.ComponentModel.DataAnnotations;

namespace DotFoundry.Tables;

/// <summary>
/// Tabla de configuración de una sola fila (la configuración de ventas de una extensión, por ejemplo):
/// la clave es <see cref="PrimaryKey"/>, siempre vacía, y la fila se crea sola con los valores por defecto de C# la primera
/// vez que se lee (<see cref="IDataContext.SetupAsync{TSetup}"/>) o se abre su página (<c>SetupPage&lt;T&gt;</c>). Por empresa
/// salvo <c>[Table(…, DataPerCompany = false)]</c>. No declara más campos <c>[Key]</c> (<c>DF0080</c>).
/// </summary>
public abstract class SetupTable : TableEntity
{
    /// <summary>La clave de la única fila: siempre el texto vacío.</summary>
    [Key, MaxLength(10)]
    [Field("primary_key"), Caption("Primary Key")]
    public string PrimaryKey { get; set; } = string.Empty;

    public override void OnInsert() => PrimaryKey = string.Empty;
}
