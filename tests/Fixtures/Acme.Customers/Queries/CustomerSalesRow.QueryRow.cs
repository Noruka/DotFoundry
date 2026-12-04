using DotFoundry.Queries;
using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>The "sales by customer and year" row: one column per property, no PostgreSQL table.</summary>
[Caption("Customer Sales")]
public class CustomerSalesRow : QueryRow
{
    [Caption("Customer No.")] public string CustomerNo { get; set; } = string.Empty;
    [Caption("Customer Name")] public string CustomerName { get; set; } = string.Empty;
    [Caption("Year")] public int Year { get; set; }
    [Caption("Amount"), DecimalPlaces(2, 2)] public decimal Amount { get; set; }
    [Caption("Invoices")] public int Invoices { get; set; }

    /// <summary>Filter field: limits the invoices before summing (each customer's sales this year).</summary>
    [Caption("Posting Date Filter")] public DateOnly? PostingDateFilter { get; set; }
}
