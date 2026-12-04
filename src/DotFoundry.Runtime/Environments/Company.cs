using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// Una empresa del entorno. Es común a todo el entorno
/// (<c>DataPerCompany = false</c>): la lista de empresas es la misma para todas. El nombre es la clave y lo que llevan las
/// filas de las tablas por empresa en su columna <c>company_name</c>.
/// </summary>
[Table("company", DataPerCompany = false), Caption("Company")]
public class Company : TableEntity
{
    [Key, MaxLength(30), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(100), Field("display_name"), Caption("Display name")]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Si la empresa se puede usar (20/11/2026). Una copia nace <see cref="CompanyStatus.Copying"/> y no se abre ni se elige
    /// hasta quedar <see cref="CompanyStatus.Active"/>; si falla, <see cref="CompanyStatus.Failed"/> con el error en
    /// <see cref="StatusMessage"/>, y se puede borrar.
    /// </summary>
    [Field("status"), Caption("Status")]
    public CompanyStatus Status { get; set; }

    /// <summary>De dónde se copió y cuántas filas, o el error de una copia fallida.</summary>
    [MaxLength(500), Field("status_message"), Caption("Status Message")]
    public string? StatusMessage { get; set; }

    public override void OnInsert()
    {
        TestField(Name, nameof(Name));
        if (string.IsNullOrWhiteSpace(DisplayName)) DisplayName = Name;
    }
}

/// <summary>Estado de una empresa: en uso, copiándose o con la copia fallida.</summary>
public enum CompanyStatus
{
    [Style(FieldStyle.Favorable)] Active,
    [Style(FieldStyle.Ambiguous)] Copying,
    [Style(FieldStyle.Unfavorable)] Failed,
}
