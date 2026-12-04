using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Helpdesk;

/// <summary>
/// Public ticket form (<c>PageAccess.Public</c>): opens with no sign-in at
/// <c>/{tenant}/{environment}/public/open-a-ticket</c> under the Anonymous role, which needs the NW-HELPDESK-PUBLIC
/// permission set. The account number is typed as text (the visitor cannot read accounts) and the foreign key checks it.
/// </summary>
[Page(Access = PageAccess.Public), Caption("Open a ticket")]
public class PublicTicketForm : CardPage<Ticket>
{
    protected override void Build(CardBuilder<Ticket> card)
    {
        card.Group("Your request", g =>
        {
            g.Field(t => t.Subject).FullWidth().Placeholder("A short summary of the problem");
            g.Field(t => t.AccountNo).Help("Your customer number, as it appears on your invoices.");
            g.Field(t => t.Priority).Control(FieldControl.ToggleGroup);
            g.Field(t => t.Description).Control(FieldControl.Textarea).FullWidth().Placeholder("What happened, and how to reproduce it…");
        });
    }
}
