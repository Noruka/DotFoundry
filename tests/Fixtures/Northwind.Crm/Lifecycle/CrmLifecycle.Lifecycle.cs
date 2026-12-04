using DotFoundry.Extensions;
using DotFoundry.Tables;

namespace Northwind.Crm;

public sealed class CrmLifecycle(INumberSeries numbers) : ExtensionLifecycle
{
    public override async Task OnInstallPerCompanyAsync(LifecycleContext context)
    {
        if (context.Data.Query<Account>().Any()) return;
        // The demo data comes with explicit numbers, so the series allow manual numbers.
        await numbers.EnsureAsync("NW-ACC", "Northwind accounts", "NW-5000", manualNos: true);
        await numbers.EnsureAsync("NW-OPP", "Northwind opportunities", "OPP-00001", manualNos: true);
        var setup = await context.Data.SetupAsync<CrmSetup>();
        setup.AccountNos = "NW-ACC";
        setup.OpportunityNos = "NW-OPP";
        await context.Data.SaveChangesAsync(context.CancellationToken);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Account[] accounts =
        [
            new() { No = "NW-1000", Name = "Northwind Group", Type = AccountType.Customer, Industry = Industry.Retail, City = "Seattle", Country = "US", Owner = "Ana", Employees = 4200, AnnualRevenue = 120_000_000, Rating = 5 },
            new() { No = "NW-1010", Name = "Northwind Traders Europe", Type = AccountType.Customer, Industry = Industry.Retail, City = "Madrid", Country = "ES", ParentNo = "NW-1000", Owner = "Ana", Employees = 640, Rating = 4 },
            new() { No = "NW-1020", Name = "Northwind Logistics", Type = AccountType.Partner, Industry = Industry.Manufacturing, City = "Lyon", Country = "FR", ParentNo = "NW-1000", Owner = "Luis", Employees = 310, Rating = 3 },
            new() { No = "CT-2000", Name = "Contoso Health", Type = AccountType.Prospect, Industry = Industry.Healthcare, City = "Boston", Country = "US", Owner = "Luis", Employees = 1500, Rating = 3, Tags = "hospital,enterprise" },
            new() { No = "FB-3000", Name = "Fabrikam Schools", Type = AccountType.Prospect, Industry = Industry.Education, City = "Dublin", Country = "IE", Owner = "Ana", Employees = 90, Rating = 2 },
        ];
        foreach (var account in accounts) context.Data.Add(account);
        context.Data.Add(new Contact { Name = "Maria Garcia", AccountNo = "NW-1010", JobTitle = "CIO", Email = "maria@northwind.example", DecisionMaker = true });
        context.Data.Add(new Contact { Name = "Tom Baker", AccountNo = "CT-2000", JobTitle = "IT Manager", Email = "tom@contoso.example" });
        var deals = new[]
        {
            new Opportunity { No = "NW-1010-001", Title = "Store analytics rollout", AccountNo = "NW-1010", Amount = 48_000, ExpectedClose = today.AddDays(20), Owner = "Ana" },
            new Opportunity { No = "CT-2000-001", Title = "Patient portal", AccountNo = "CT-2000", Amount = 95_000, ExpectedClose = today.AddDays(45), Owner = "Luis" },
            new Opportunity { No = "FB-3000-001", Title = "Classroom licences", AccountNo = "FB-3000", Amount = 12_000, ExpectedClose = today.AddDays(-5), Owner = "Ana" },
        };
        deals[0].MoveTo(OpportunityStage.Negotiation, today);
        deals[1].MoveTo(OpportunityStage.Proposal, today);
        deals[2].MoveTo(OpportunityStage.Qualified, today);
        foreach (var deal in deals) context.Data.Add(deal);
        context.Data.Add(new Activity { AccountNo = "NW-1010", OpportunityNo = "NW-1010-001", Type = ActivityType.Meeting, Subject = "Kick-off with the CIO", Date = today.AddDays(-3), Done = true, Owner = "Ana" });
        context.Data.Add(new Activity { AccountNo = "CT-2000", Type = ActivityType.Call, Subject = "Follow up on the proposal", Date = today.AddDays(2), Owner = "Luis" });
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}
