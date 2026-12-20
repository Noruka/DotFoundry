using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace DotFoundry.ControlPlane;

/// <summary>
/// A system email template changed by platform staff in the Admin center, for one language. Only edited templates are
/// stored: without a row, the built-in text of that language is sent.
/// </summary>
[Table("system_email_template", DataPerCompany = false), Caption("System Email Template")]
public class SystemEmailTemplate : TableEntity
{
    [Key, MaxLength(50), Field("code"), Caption("Template")]
    public string Code { get; set; } = string.Empty;

    /// <summary>A platform UI language (<c>en</c>, <c>es</c>).</summary>
    [Key, MaxLength(10), Field("language"), Caption("Language")]
    public string Language { get; set; } = string.Empty;

    [MaxLength(250), Field("subject"), Caption("Subject")]
    public string Subject { get; set; } = string.Empty;

    /// <summary>The body in Markdown with <c>{{Placeholder}}</c> values.</summary>
    [MaxLength(20000), Field("body"), Caption("Body")]
    public string Body { get; set; } = string.Empty;
}
