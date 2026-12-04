using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Page, Caption("Plan Card")]
public class PlanCard : CardPage<Plan>
{
    protected override void Build(CardBuilder<Plan> card)
    {
        card.Group("Plan", g =>
        {
            g.Description("Plans are shared by every company of the environment.");
            g.Field(p => p.Code);
            g.Field(p => p.Name);
            g.Field(p => p.Interval).Control(FieldControl.ToggleGroup);
            g.Field(p => p.TrialDays).Control(FieldControl.Stepper).Range(0, 90);
            g.Field(p => p.Active).Control(FieldControl.Switch);
            g.Field(p => p.Features).FullWidth();
        });
        card.Group("Pricing (per month)", g =>
        {
            g.Field(p => p.BasePrice).Control(FieldControl.Currency);
            g.Field(p => p.IncludedSeats).Control(FieldControl.Stepper).Range(1, 10_000);
            g.Field(p => p.PricePerSeat).Control(FieldControl.Currency).Help("For every seat above the included ones.");
            g.Field(p => p.ApiCallsIncluded).Control(FieldControl.Number);
            g.Field(p => p.PricePer1000Calls).Control(FieldControl.Currency);
        });
        card.Group("Description", g =>
        {
            g.Columns(1);
            g.Field(p => p.Description).Control(FieldControl.Markdown);
        });
    }
}
