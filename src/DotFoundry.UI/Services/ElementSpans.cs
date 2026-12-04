namespace DotFoundry.UI.Services;

/// <summary>
/// Las utilidades de Tailwind de una celda de fila (<c>c.Row(...)</c>, 25/11/2026): en pantallas estrechas todo el ancho y a
/// partir de <c>lg</c> sus columnas de 12. Van escritas enteras para que la compilación de Tailwind las encuentre.
/// </summary>
public static class ElementSpans
{
    private static readonly string[] Classes =
    [
        "col-span-12 lg:col-span-1", "col-span-12 lg:col-span-2", "col-span-12 lg:col-span-3", "col-span-12 lg:col-span-4",
        "col-span-12 lg:col-span-5", "col-span-12 lg:col-span-6", "col-span-12 lg:col-span-7", "col-span-12 lg:col-span-8",
        "col-span-12 lg:col-span-9", "col-span-12 lg:col-span-10", "col-span-12 lg:col-span-11", "col-span-12 lg:col-span-12",
    ];

    public static string Class(int span) => Classes[Math.Clamp(span, 1, 12) - 1];
}
