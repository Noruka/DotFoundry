using BlazorBlueprint.Icons.Lucide.Data;
using DotFoundry.Runtime.Branding;

namespace DotFoundry.UI.Branding;

/// <summary>The Lucide icons the shell can draw (<c>LucideIcon</c>).</summary>
public sealed class LucideIconCatalog : IIconCatalog
{
    public bool Exists(string name) => LucideIconData.GetIcon(name) is not null;
}
