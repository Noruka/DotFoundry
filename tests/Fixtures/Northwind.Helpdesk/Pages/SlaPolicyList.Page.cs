using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

[Page(UsageCategory.Administration, DelayedInsert = true), Caption("SLA Policies")]
public class SlaPolicyList : ListPage<SlaPolicy>
{
    protected override void Build(ListBuilder<SlaPolicy> list)
    {
        list.Column(p => p.Tier).Width(160);
        list.Column(p => p.Priority).Width(160);
        list.Column(p => p.FirstResponseHours).Control(FieldControl.Stepper).Range(1, 720);
        list.Column(p => p.ResolutionHours).Control(FieldControl.Stepper).Range(1, 2160);
        list.OrderBy(p => p.Tier);
    }
}
