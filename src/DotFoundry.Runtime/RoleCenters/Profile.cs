using System.ComponentModel.DataAnnotations;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.RoleCenters;

/// <summary>
/// Profile: a code and the Role Center (home page) it opens. Rows are created from the <c>[Profile]</c> attributes of
/// the installed Role Centers, and the administrator then edits them from the profile list.
/// </summary>
[Table("profile", DataPerCompany = false), Caption("Profile")]
public class Profile : TableEntity
{
    [Key, MaxLength(30)]
    [Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("caption"), Caption("Caption")]
    public string Caption { get; set; } = string.Empty;

    /// <summary>Full type name of the Role Center, chosen among the installed ones (<see cref="RoleCenterPage"/>).</summary>
    [MaxLength(300)]
    [Field("role_center"), Caption("Role Center")]
    [TableRelation(typeof(RoleCenterPage), DisplayField = nameof(RoleCenterPage.Caption), ShowKey = false)]
    public string RoleCenter { get; set; } = string.Empty;

    /// <summary>Profile of users who have none assigned.</summary>
    [Field("is_default"), Caption("Default")]
    public bool IsDefault { get; set; }

    public override void OnInsert()
    {
        TestField(Code, nameof(Code));
        TestField(RoleCenter, nameof(RoleCenter));
        Code = Code.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(Caption)) Caption = Code;
    }

    public override void OnModify()
    {
        TestField(RoleCenter, nameof(RoleCenter));
        if (string.IsNullOrWhiteSpace(Caption)) Caption = Code;
    }
}

/// <summary>
/// A Role Center page of the environment's model, from any installed extension: what a profile can open. Its key is the
/// page's full type name, the value stored in <see cref="Profile.RoleCenter"/>.
/// </summary>
[Table("role_center_page", Type = TableType.Virtual), Caption("Role Center Page")]
public class RoleCenterPage : TableEntity
{
    [Key, MaxLength(300), Field("name"), Caption("Page")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(250), Field("caption"), Caption("Caption")]
    public string Caption { get; set; } = string.Empty;

    [MaxLength(200), Field("extension_name"), Caption("Extension")]
    public string ExtensionName { get; set; } = string.Empty;
}

/// <summary>The Role Centers of the current model, by caption.</summary>
public sealed class RoleCenterPageSource(IMetadataModelProvider models) : TableSource<RoleCenterPage>
{
    public override Task<IReadOnlyList<RoleCenterPage>> ReadAsync(TableSourceQuery query, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<RoleCenterPage>>([.. models.Current.RoleCenters
            .Select(r => new RoleCenterPage { Name = r.Name, Caption = r.Caption, ExtensionName = r.Extension.Name })
            .OrderBy(r => r.Caption, StringComparer.CurrentCultureIgnoreCase)]);
}

/// <summary>The profile assigned to each user; without a row, the default profile.</summary>
[Table("user_profile", DataPerCompany = false), Caption("User Profile")]
public class UserProfile : TableEntity
{
    [Key]
    [Field("user_id"), Caption("User")]
    public Guid UserId { get; set; }

    [MaxLength(30)]
    [Field("profile_code"), Caption("Profile")]
    public string ProfileCode { get; set; } = string.Empty;
}

/// <summary>
/// The widget layout a user has made on a Role Center (widgets added, removed, moved or resized). Without a row, the Role
/// Center's default layout is used. <see cref="Layout"/> is JSON (<see cref="WidgetSlot"/>).
/// </summary>
[Table("role_center_layout", DataPerCompany = false), Caption("Role Center Layout"), NoChangeLog]
public class RoleCenterUserLayout : TableEntity
{
    [Field("user_id"), Caption("User")]
    public Guid UserId { get; set; }

    [MaxLength(300)]
    [Field("role_center"), Caption("Role Center")]
    public string RoleCenter { get; set; } = string.Empty;

    [Field("layout"), Caption("Layout")]
    public string Layout { get; set; } = "[]";
}

/// <summary>A widget in a user's layout: its name and position (column and row, from 1).</summary>
public sealed record WidgetSlot(string Widget, int Column, int Row, int ColumnSpan, int RowSpan);

[Page(UsageCategory.Administration), Caption("Profiles")]
public class ProfileList : ListPage<Profile>
{
    protected override void Build(ListBuilder<Profile> list)
    {
        list.Column(p => p.Code).Width(160);
        list.Column(p => p.Caption);
        list.Column(p => p.RoleCenter);
        list.Column(p => p.IsDefault).Width(100);
        list.CardPage<ProfileCard>();
        list.OrderBy(p => p.Code);
        list.Paging(PagingMode.Pages, 20);
    }
}

[Page(DelayedInsert = true), Caption("Profile Card")]
public class ProfileCard : CardPage<Profile>
{
    protected override void Build(CardBuilder<Profile> card)
    {
        card.Group("General", g =>
        {
            g.Field(p => p.Code);
            g.Field(p => p.Caption);
            g.Field(p => p.RoleCenter);
            g.Field(p => p.IsDefault);
        });
    }
}
