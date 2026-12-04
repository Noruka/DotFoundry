using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Runtime.Reports;

namespace DotFoundry.Reporting;

public static class ReportingServiceCollectionExtensions
{
    /// <summary>
    /// Registra los motores de informes (13/11/2026): PDF (PDFsharp-MigraDoc, MIT, con Inter incrustada) y Excel (ClosedXML,
    /// MIT), y el libro de Excel de las listas. Sin ellos, <see cref="ReportRunner"/> responde que la instalación no genera informes.
    /// </summary>
    public static IServiceCollection AddDotFoundryReporting(this IServiceCollection services)
    {
        services.AddSingleton<IReportRenderer, PdfReportRenderer>();
        services.AddSingleton<IReportRenderer, ExcelReportRenderer>();
        // Exportar e importar Excel desde las listas (20/11/2026).
        services.AddSingleton<Runtime.Excel.IExcelWorkbook, ExcelListWorkbook>();
        return services;
    }
}
