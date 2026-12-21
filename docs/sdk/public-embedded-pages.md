# Public and embedded pages

**English** · [Español](../es/sdk/public-embedded-pages.md)

Pages are normally opened by a signed-in user inside the application. Two options open them to the outside: a
**public** page needs no session (a sign-up form, a catalog), and an **embedded** page is shown inside another
application through a signed, short-lived link.

## Public pages

A card or a list can be opened without a session, like the portal of a SaaS app:

```csharp
[Page(Access = PageAccess.Public), Caption("Open a ticket")]
public class PublicTicketForm : CardPage<Ticket>
{
    protected override void Build(CardBuilder<Ticket> card) => card.Group("Your request", g =>
    {
        g.Field(t => t.Subject).FullWidth();
        g.Field(t => t.AccountNo).Help("Your customer number, as it appears on your invoices.");
        g.Field(t => t.Description).Control(FieldControl.Textarea).FullWidth();
    });
}

[Page(Access = PageAccess.Public), Caption("Our services")]
public class PublicServiceList : ListPage<Service>
{
    protected override void Build(ListBuilder<Service> list)
    {
        list.Column(s => s.Name);
        list.Column(s => s.Price).Format("N2");
        list.SourceTableView(v => v.Where(s => s.Online, "Yes"));
    }
}

[PermissionSet("NW-HELPDESK-PUBLIC", "Northwind Helpdesk: public ticket form")]
public sealed class PublicTicketPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions.Table<Ticket>(TablePermission.Insert).Page<PublicTicketForm>();
}
```

- The address is `/{tenant}/{environment}/public/{caption}` (`/default/production/public/open-a-ticket`), with its own layout
  without the app header. A public page does not show up in Ctrl+K or on the home page unless it also has a usage category.
- A **card** is a sign-up form: the fields of its groups with their control (no calculated, system,
  auto-increment or read-only fields) and "Send", which inserts the row through `TableService` (validations, hooks, events and
  number series as usual) and shows its key as a reference. A **list** is read-only and paginated.
- `SourceTableView` is a fixed filter on the list, with the filter syntax, which the
  visitor neither sees nor can remove; it also works on a normal list.
- The visitor uses the **Anonymous** system role (see [security](../security.md#public-pages-limits)): the page
  only opens if that role can run it and insert into (card) or read (list) its table, so the extension declares the
  permission set and the administrator assigns it. There are per-IP-address limits for page opens and submissions.
- Setup pages, diagram pages and API pages cannot be public, nor can pages with actions, parts,
  FactBoxes or attachments, nor a list with a card, inline editing or `DelayedInsert`: that is `DF0088`.

## Embedded pages

A card or a diagram opens inside another
application in an iframe, without a session, with a signed, short-lived link. The page is declared embeddable and an API client
requests the link with `IEmbedLinks`, through injection, in a `[ServiceEnabled]` action:

```csharp
[Page(Access = PageAccess.Embedded), Caption("Account Card")]
public class AccountCard : CardPage<Account> { … }

[PageAction("Embed link", Permission = "Read"), ServiceEnabled]
public void EmbedLink(Account account, ActionContext<Account> context, IEmbedLinks links)
    => context.Hyperlink(links.Create<AccountCard>(account));            // POST …/DotFoundry.embedLink → {"value": "https://…"}

// A diagram, with filters by property (filter syntax):
links.Create<AccountHierarchy>(new Dictionary<string, string> { ["No"] = "NW-1000|NW-1010" }, TimeSpan.FromMinutes(5));
```

- `PageAccess.Embedded` is still a normal page inside the application; in addition it can be embedded. Only a card (one
  record) or a diagram, and never on a setup table (`DF0326`).
- The link is `https://…/{tenant}/{environment}/embed/{page}?t=…`. The token is encrypted and signed with Data Protection (the keys
  in `DOTFOUNDRY_KEYS_PATH`) and carries the environment, the company, the page, the record or the filters, the client that requested it and its
  roles. It lasts 10 minutes unless stated otherwise, one hour at most. On opening it is redeemed and removed from the address,
  and it opens **once**: request a new link each time the page is shown. Deleting the client or changing its secret,
  roles or environments closes the pages it opened within a minute.
- Only an API client requests it: the embedded page sees what that client's roles allow it to
  read and is **read-only** even if those roles grant more (no actions, no opening rows, no moving nodes).
- The embedded card renders its groups and its parts; it has no FactBoxes, attachments or viewer, because downloading
  files requires a session.
- Who can put it in an iframe is decided by `DotFoundry:Embedding:AllowedOrigins` ([deployment](../deployment.md)).

Sample: the CRM account card and hierarchy, with the `embedLink` and `hierarchyLink` actions of the accounts API.
