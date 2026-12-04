using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>
/// The customer card with <see cref="CardLayout.Tabs"/>: one tab per group. No category: opened from the card.
/// </summary>
[Page, Caption("Customer (tabs)")]
public class CustomerTabsCard : CardPage<Customer>
{
    protected override void Build(CardBuilder<Customer> card)
    {
        card.Layout(CardLayout.Tabs);
        card.Group("General", g =>
        {
            g.Field(c => c.No);
            g.Field(c => c.Name);
            g.Field(c => c.Status);
            g.Field(c => c.Kind);
            g.Field(c => c.Email).Control(FieldControl.Email);
        });
        card.Group("Commercial", g =>
        {
            g.Field(c => c.Channels);
            g.Field(c => c.Rating).Control(FieldControl.Rating);
            g.Field(c => c.DiscountPct).Control(FieldControl.Stepper).Range(0, 50, 0.5);
            g.Field(c => c.Satisfaction).Control(FieldControl.Progress);
        });
        card.Group("Notes", g =>
        {
            g.Columns(1);
            g.Field(c => c.Notes).Control(FieldControl.Markdown).Help("Markdown here, rich text on the main card: the same column, two editors.");
        });
    }
}
