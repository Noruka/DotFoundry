using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Runtime.Reports;

namespace DotFoundry.Reporting;

public static class ReportingServiceCollectionExtensions
{
    /// <summary>
    /// Registers the report engines: PDF (PDFsharp-MigraDoc, MIT, with Inter embedded) and Excel (ClosedXML, MIT), plus the
    /// list Excel workbook. Without them, <see cref="ReportRunner"/> reports that the installation does not generate reports.
    /// </summary>
    public static IServiceCollection AddDotFoundryReporting(this IServiceCollection services)
    {
        services.AddSingleton<IReportRenderer, PdfReportRenderer>();
        services.AddSingleton<IReportRenderer, ExcelReportRenderer>();
        services.AddSingleton<Runtime.Excel.IExcelWorkbook, ExcelListWorkbook>();
        return services;
    }
}
