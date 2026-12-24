using BlazorBlueprint.Components;

namespace DotFoundry.UI.Shared;

/// <summary>The animations shared by the pages, so that everything enters and leaves at the same pace.</summary>
public static class Motion
{
    /// <summary>Tailwind classes that fade an element in when it is added to the page.</summary>
    public const string FadeIn = "transition-opacity duration-200 ease-out starting:opacity-0 motion-reduce:transition-none";

    /// <summary>
    /// Makes a <c>DialogService</c> dialog fade out on closing; without an exit animation it disappears at once.
    /// </summary>
    public static DialogOpenOptions WithExit(this DialogOpenOptions options)
    {
        options.ExitPreset = MotionPreset.Scale;
        return options;
    }
}
