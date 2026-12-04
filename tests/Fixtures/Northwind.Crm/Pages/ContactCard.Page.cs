using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Page, Caption("Contact Card")]
public class ContactCard : CardPage<Contact>
{
    protected override void Build(CardBuilder<Contact> card)
    {
        card.Group("General", g =>
        {
            g.Field(c => c.No);
            g.Field(c => c.Name);
            g.Field(c => c.AccountNo);
            g.Field(c => c.JobTitle);
            g.Field(c => c.DecisionMaker).Control(FieldControl.Checkbox);
        });
        card.Group("Communication", g =>
        {
            g.Field(c => c.Email).Control(FieldControl.Email);
            g.Field(c => c.Phone).Control(FieldControl.Phone);
            g.Field(c => c.OptedOut).Help("The contact asked not to receive marketing communications.");
        });
    }
}
