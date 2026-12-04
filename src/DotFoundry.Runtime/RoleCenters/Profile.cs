using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.RoleCenters;

/// <summary>
/// Perfil: un código y el Role Center (página de inicio) que abre. Las filas nacen de los
/// <c>[Profile]</c> de los Role Centers instalados y después el administrador las edita desde la lista de perfiles.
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

    /// <summary>Nombre completo del tipo del Role Center.</summary>
    [MaxLength(300)]
    [Field("role_center"), Caption("Role Center")]
    public string RoleCenter { get; set; } = string.Empty;

    /// <summary>Perfil de los usuarios que no tienen ninguno asignado.</summary>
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

/// <summary>Qué perfil tiene asignado cada usuario; sin fila, el perfil por defecto.</summary>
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
/// La disposición de widgets que un usuario se ha hecho en un Role Center (añadidos, quitados, movidos o redimensionados).
/// Sin fila, se usa la disposición por defecto del Role Center. <see cref="Layout"/> es JSON (<see cref="WidgetSlot"/>).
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

/// <summary>Un widget en la disposición de un usuario: su nombre y dónde está (columna y fila desde 1).</summary>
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

[Page, Caption("Profile Card")]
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
