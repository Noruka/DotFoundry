namespace DotFoundry.UI.Services;

/// <summary>
/// Tailwind utilities for a row cell (<c>c.Row(...)</c>): full width on narrow screens and, from <c>lg</c>, its span of
/// 12 columns. They are written out in full so the Tailwind build finds them.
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
