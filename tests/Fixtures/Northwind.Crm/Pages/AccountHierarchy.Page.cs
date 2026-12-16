using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

/// <summary>Account hierarchy (groups, subsidiaries) as a tree: a diagram with <c>Parent</c> on the same table.</summary>
[Page(UsageCategory.ReportsAndAnalysis, Access = PageAccess.Embedded), Caption("Account Hierarchy")]
public class AccountHierarchy : DiagramPage<Account>
{
    protected override void Build(DiagramBuilder<Account> diagram)
    {
        diagram.Title(a => a.Name);
        diagram.Subtitle(a => a.No);
        diagram.Icon(Icon.Building2);
        diagram.Badge(a => a.Type);
        diagram.Accent(a => a.Type);
        diagram.Field(a => a.City);
        diagram.Field(a => a.OpenPipeline).Format("N0");
        diagram.Parent(a => a.ParentNo);
        diagram.CardPage<AccountCard>();
        diagram.OrderBy(a => a.Name);
        diagram.Direction(DiagramDirection.TopToBottom);
        diagram.NodeSize(DiagramNodeSize.Wide);
        diagram.FactBox<AccountStatisticsFactBox>();
    }
}
