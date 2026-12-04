using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// Links that open a page embedded in another application without a session: a card with one record or a filtered
/// diagram. The link is signed (the record and the filter cannot be changed), short-lived
/// (<see cref="EmbedLinkDefaults.Lifetime"/>, at most <see cref="EmbedLinkDefaults.MaxLifetime"/>) and valid only in the
/// environment and company of the requester. It is requested by an API client (a <c>[ServiceEnabled]</c> action or a job
/// acting on its behalf); the embedded page is read-only and sees what that client's roles can read.
/// Resolve it through dependency injection, like <c>IFileStorage</c>.
/// </summary>
public interface IEmbedLinks
{
    /// <summary>The absolute URL of the <typeparamref name="TPage"/> card (<c>PageAccess.Embedded</c>) showing the record.</summary>
    string Create<TPage>(TableEntity record, TimeSpan? lifetime = null) where TPage : PageDefinition;

    /// <summary>
    /// The absolute URL of the <typeparamref name="TPage"/> diagram (<c>PageAccess.Embedded</c>) with these filters, keyed
    /// by property name and using the filter syntax (<c>["DocumentNo"] = "D0001"</c>).
    /// </summary>
    string Create<TPage>(IReadOnlyDictionary<string, string> filters, TimeSpan? lifetime = null) where TPage : PageDefinition;
}

/// <summary>Lifetime of embed links.</summary>
public static class EmbedLinkDefaults
{
    /// <summary>Default lifetime of a link: 10 minutes.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>Maximum lifetime: one hour.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromHours(1);
}
