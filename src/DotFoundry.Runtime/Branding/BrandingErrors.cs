namespace DotFoundry.Runtime.Branding;

/// <summary>Instance branding error codes (DF0400–DF0409). Not metadata compiler errors.</summary>
public static class BrandingErrors
{
    /// <summary>A branding value is not valid: an icon that does not exist, a color that is not #rrggbb or a bad file address.</summary>
    public const string InvalidBranding = "DF0400";

    /// <summary>The theme variables cannot be read or contain something other than custom properties with plain values.</summary>
    public const string InvalidThemeVariables = "DF0401";
}

/// <summary>A branding value that cannot be saved; the message carries the code.</summary>
public sealed class BrandingException(string code, string message) : DotFoundry.Tables.PlatformException($"{message} ({code})")
{
    public string Code { get; } = code;
}
