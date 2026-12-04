namespace Northwind.Crm;

/// <summary>Pipeline forecast: the weighted amount of open opportunities per expected closing month.</summary>
public interface IPipelineForecast
{
    IReadOnlyList<MonthForecast> NextMonths(IQueryable<Opportunity> opportunities, int months);
}

public sealed record MonthForecast(DateOnly Month, decimal Weighted);
