using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.ControlPlane;
using DotFoundry.Runtime.Email;
using DotFoundry.Runtime.Extensions.Development;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Tells every super administrator by email when a developer token is issued: a token lets the command line install code
/// in a sandbox, so an unexpected one is worth revoking at once. Without an instance email account nothing is sent.
/// </summary>
public sealed class DeveloperTokenEmails(IServiceScopeFactory scopes, SystemEmailService emails, TimeProvider time, ILogger<DeveloperTokenEmails> logger) : IDeveloperTokenEvents
{
    /// <summary>Code of the email sent when a token is issued.</summary>
    public const string IssuedEmail = "developer-token-issued";

    /// <summary>The template registered with the instance email.</summary>
    public static SystemEmailTemplateDefinition Template() => new(IssuedEmail, "Developer token issued",
        "A developer token was issued on {{InstanceName}}",
        "Hello {{UserName}},\n\n**{{OwnerName}}** allowed `dotnet dotfoundry publish` to install extensions in the sandbox **{{Environment}}** on {{IssuedAt}}. The token lasts until {{ExpiresAt}} and only works from the computer that asked for it.\n\nIf nobody expected it, revoke it on the *Developer tokens* page of the Admin center and change that person's password.",
        ["OwnerName", "Environment", "IssuedAt", "ExpiresAt"], typeof(DeveloperTokenEmails).Assembly);

    public async Task IssuedAsync(DeveloperToken token, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!await emails.IsConfiguredAsync(cancellationToken))
                return;
            await using var scope = scopes.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            foreach (var admin in await users.GetUsersInRoleAsync(SecurityDefaults.AdministratorRole))
            {
                if (string.IsNullOrEmpty(admin.Email) || await users.IsLockedOutAsync(admin))
                    continue;
                var language = admin.Language ?? "en";
                await emails.SendAsync(IssuedEmail, new SystemEmailRecipient(admin.Email, admin.DisplayName, admin.Language), new Dictionary<string, string?>
                {
                    ["OwnerName"] = token.UserName,
                    ["Environment"] = $"{token.CustomerCode}/{token.Environment}",
                    ["IssuedAt"] = SystemEmailService.WithCulture(language, () => time.GetUtcNow().ToString("f", CultureInfo.CurrentUICulture) + " UTC"),
                    ["ExpiresAt"] = SystemEmailService.WithCulture(language, () => token.ExpiresAt.UtcDateTime.ToString("f", CultureInfo.CurrentUICulture) + " UTC"),
                }, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The administrators could not be told about developer token {Token}.", token.SystemId);
        }
    }
}
