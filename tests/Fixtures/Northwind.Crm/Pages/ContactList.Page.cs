using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Crm;

[Page(UsageCategory.Lists), Caption("Contacts")]
public class ContactList : ListPage<Contact>
{
    protected override void Build(ListBuilder<Contact> list)
    {
        list.Column(c => c.No).Width(90);
        list.Column(c => c.Name);
        list.Column(c => c.AccountName);
        list.Column(c => c.JobTitle);
        list.Column(c => c.Email).Control(FieldControl.Email);
        list.Column(c => c.Phone).Control(FieldControl.Phone);
        list.Column(c => c.DecisionMaker).Width(120);
        list.FilterField(c => c.OptedOut);
        list.CardPage<ContactCard>();
        list.OrderBy(c => c.Name);
    }

    /// <summary>Opts the selected contacts out of marketing communications (GDPR).</summary>
    [PageAction("Opt out", Icon = Icon.MailX, Confirm = "Stop marketing e-mails to {count} contact(s)?", Group = "Privacy")]
    public void OptOut(IQueryable<Contact> selected)
    {
        foreach (var contact in selected) contact.OptedOut = true;
    }
}
