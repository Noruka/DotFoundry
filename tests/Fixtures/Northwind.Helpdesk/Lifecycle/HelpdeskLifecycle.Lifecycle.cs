using Northwind.Crm;
using DotFoundry.Extensions;

namespace Northwind.Helpdesk;

public sealed class HelpdeskLifecycle : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context)
    {
        if (!context.Data.Query<SlaPolicy>().Any())
            foreach (var policy in DefaultPolicies()) context.Data.Add(policy);
        if (!context.Data.Query<Agent>().Any())
        {
            context.Data.Add(new Agent { Code = "ADMIN", Name = "Administrator", Email = "admin@dotfoundry.local", UserCode = "ADMIN", Team = SupportTeam.SecondLine });
            context.Data.Add(new Agent { Code = "EVA", Name = "Eva Ruiz", Email = "eva@northwind.example" });
        }
        await context.Data.SaveChangesAsync(context.CancellationToken);

        // Demo tickets only if the CRM seeded its accounts (the CRM installs first because it is a dependency).
        if (context.Data.Query<Ticket>().Any() || !context.Data.Query<Account>().Any(a => a.No == "NW-1010")) return;
        var premium = context.Data.Query<Account>().First(a => a.No == "NW-1010");
        await context.Data.LoadExtensionsAsync(premium, context.CancellationToken);
        premium.Extension<AccountSupport>().SupportTier = SupportTier.Premium;
        premium.Extension<AccountSupport>().SupportEmail = "support@northwind.example";
        premium.Extension<AccountSupport>().SupportAgent = "EVA";
        context.Data.Add(new Ticket { Subject = "Cannot export the monthly report", AccountNo = "NW-1010", Priority = TicketPriority.High, AgentCode = "EVA", Status = TicketStatus.Open, Categories = "reports" });
        context.Data.Add(new Ticket { Subject = "Question about invoices", AccountNo = "CT-2000", Channel = TicketChannel.Portal, Categories = "billing" });
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }

    /// <summary>Version 1.0 had no urgent priority in the basic tier; the upgrade adds it once.</summary>
    public override async Task OnUpgradePerCompanyAsync(UpgradeContext context)
    {
        const string tag = "NW-HELPDESK-URGENT-SLA-2026-10";
        if (await context.HasTagAsync(tag)) return;
        foreach (var policy in DefaultPolicies())
            if (!context.Data.Query<SlaPolicy>().Any(p => p.Tier == policy.Tier && p.Priority == policy.Priority))
                context.Data.Add(policy);
        await context.Data.SaveChangesAsync(context.CancellationToken);
        await context.SetTagAsync(tag);
    }

    /// <summary>Default matrix: the better the tier and the higher the priority, the fewer hours.</summary>
    internal static IEnumerable<SlaPolicy> DefaultPolicies()
    {
        foreach (var tier in Enum.GetValues<SupportTier>())
            foreach (var priority in Enum.GetValues<TicketPriority>())
            {
                var factor = tier switch { SupportTier.Premium => 1, SupportTier.Business => 2, _ => 4 };
                var (response, resolution) = priority switch
                {
                    TicketPriority.Urgent => (1, 4),
                    TicketPriority.High => (2, 12),
                    TicketPriority.Normal => (4, 24),
                    _ => (8, 72),
                };
                yield return new SlaPolicy { Tier = tier, Priority = priority, FirstResponseHours = response * factor, ResolutionHours = resolution * factor };
            }
    }
}
