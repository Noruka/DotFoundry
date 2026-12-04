using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Environments;

/// <summary>
/// A company of the environment. Shared across the environment (<c>DataPerCompany = false</c>): the company list is the
/// same for all companies. The name is the key and is what rows of per-company tables store in their
/// <c>company_name</c> column.
/// </summary>
[Table("company", DataPerCompany = false), Caption("Company")]
public class Company : TableEntity
{
    [Key, MaxLength(30), Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(100), Field("display_name"), Caption("Display name")]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Whether the company can be used. A copy starts as <see cref="CompanyStatus.Copying"/> and cannot be opened or selected
    /// until it is <see cref="CompanyStatus.Active"/>; if it fails, it becomes <see cref="CompanyStatus.Failed"/> with the error
    /// in <see cref="StatusMessage"/>, and can be deleted.
    /// </summary>
    [Field("status"), Caption("Status")]
    public CompanyStatus Status { get; set; }

    /// <summary>Where it was copied from and how many rows, or the error of a failed copy.</summary>
    [MaxLength(500), Field("status_message"), Caption("Status Message")]
    public string? StatusMessage { get; set; }

    public override void OnInsert()
    {
        TestField(Name, nameof(Name));
        if (string.IsNullOrWhiteSpace(DisplayName)) DisplayName = Name;
    }
}

/// <summary>A company's status: in use, being copied, or failed copy.</summary>
public enum CompanyStatus
{
    [Style(FieldStyle.Favorable)] Active,
    [Style(FieldStyle.Ambiguous)] Copying,
    [Style(FieldStyle.Unfavorable)] Failed,
}
