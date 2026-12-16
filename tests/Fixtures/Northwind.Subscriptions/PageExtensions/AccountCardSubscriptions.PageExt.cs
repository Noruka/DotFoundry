using Northwind.Crm;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Subscriptions;

[ExtendsPage(typeof(AccountCard))]
public class AccountCardSubscriptions : PageExtension<Account>
{
    protected override void Build(PageExtensionBuilder<Account> page)
        => page.AddPart<AccountSubscriptionsPart>().Caption("Subscriptions").Link<Subscription>(s => s.AccountNo, a => a.No);

    [PageAction("Start trial", Icon = Icon.Sparkles, Area = ActionArea.Process, Permission = "northwind_subscriptions.subscription:Insert")]
    public void StartTrial(Account account, ActionContext<Account> context, IBillingEngine billing, TimeProvider clock)
    {
        var plan = context.Data.Query<Plan>().Where(p => p.Active).OrderBy(p => p.BasePrice).FirstOrDefault()
            ?? throw new PlatformException(T("There are no active plans."));
        var subscription = billing.StartTrial(context.Data, account.No, plan, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        context.Message(T("{0} trial started for {1} until {2:d}.", plan.Name, account.Name, subscription.TrialEndsOn));
    }
}
