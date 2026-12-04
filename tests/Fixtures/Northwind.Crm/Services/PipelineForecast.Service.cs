namespace Northwind.Crm;

public sealed class PipelineForecast(TimeProvider clock) : IPipelineForecast
{
    public IReadOnlyList<MonthForecast> NextMonths(IQueryable<Opportunity> opportunities, int months)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var first = new DateOnly(today.Year, today.Month, 1);
        var until = first.AddMonths(months);
        var open = opportunities.Where(o => !o.Closed && o.ExpectedClose != null && o.ExpectedClose < until)
            .Select(o => new { o.ExpectedClose, o.WeightedAmount }).ToList();
        return Enumerable.Range(0, months).Select(i =>
        {
            var month = first.AddMonths(i);
            // Overdue deals (expected close already past) count in the current month.
            var weighted = open.Where(o => i == 0 ? o.ExpectedClose < month.AddMonths(1) : o.ExpectedClose >= month && o.ExpectedClose < month.AddMonths(1))
                .Sum(o => o.WeightedAmount);
            return new MonthForecast(month, weighted);
        }).ToList();
    }
}
