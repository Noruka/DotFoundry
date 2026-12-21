using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Security.Model;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Security.Services;

/// <summary>Errors of the instance's sign-in settings.</summary>
public static class SignInSettingsErrors
{
    /// <summary>The external provider's token does not say a second factor was used (<c>amr</c>).</summary>
    public const string ProviderMfaMissing = "DF0558";
}

/// <summary>
/// The sign-in settings (<see cref="SignInSettings"/>) as everyone reads them: cached for 30 seconds, so a change made
/// in the Admin center reaches the other instances of a cluster within that time. Singleton.
/// </summary>
public sealed class SignInSettingsService(IServiceScopeFactory scopes, TimeProvider time)
{
    public const int MinResetMinutes = 5;
    public const int MaxResetMinutes = 240;
    public const int MinWelcomeHours = 1;
    public const int MaxWelcomeHours = 168;
    public const int MaxCredentialDays = 1825;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);
    private (SignInSettings Settings, DateTimeOffset ReadAt)? _cached;

    public async Task<SignInSettings> GetAsync(CancellationToken cancellationToken = default)
    {
        if (_cached is { } cached && time.GetUtcNow() - cached.ReadAt < CacheLifetime)
            return cached.Settings;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetService<SecurityDbContext>();
        var settings = db is null ? new SignInSettings()
            : await db.SignInSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == SignInSettings.SingleId, cancellationToken) ?? new SignInSettings();
        _cached = (settings, time.GetUtcNow());
        return settings;
    }

    /// <summary>Changes and stores the settings; out-of-range values are field errors.</summary>
    public async Task<SignInSettings> SaveAsync(Action<SignInSettings> change, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SecurityDbContext>();
        var settings = await db.SignInSettings.FirstOrDefaultAsync(s => s.Id == SignInSettings.SingleId, cancellationToken);
        if (settings is null)
        {
            settings = new SignInSettings();
            db.SignInSettings.Add(settings);
        }
        change(settings);
        Validate(settings);
        await db.SaveChangesAsync(cancellationToken);
        _cached = (settings, time.GetUtcNow());
        return settings;
    }

    public void Forget() => _cached = null;

    private static void Validate(SignInSettings settings)
    {
        Range(nameof(SignInSettings.ResetLinkMinutes), settings.ResetLinkMinutes, MinResetMinutes, MaxResetMinutes);
        Range(nameof(SignInSettings.WelcomeLinkHours), settings.WelcomeLinkHours, MinWelcomeHours, MaxWelcomeHours);
        Range(nameof(SignInSettings.MaxCredentialDays), settings.MaxCredentialDays, 1, MaxCredentialDays);
        settings.AcceptedAmr = string.Join(", ", settings.AcceptedAmrValues);
        if (settings.RequireProviderMfa && settings.AcceptedAmrValues.Count == 0)
            throw new FieldValidationException(nameof(SignInSettings.AcceptedAmr), T("List at least one method that counts as a second factor."));
    }

    private static void Range(string field, int value, int min, int max)
    {
        if (value < min || value > max)
            throw new FieldValidationException(field, T("The value must be between {0} and {1}.", min, max));
    }
}
