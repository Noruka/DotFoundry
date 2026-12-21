using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using DotFoundry.Runtime.Email;
using DotFoundry.Runtime.Environments;
using DotFoundry.Security.Model;

namespace DotFoundry.Security.Services;

/// <summary>
/// Every day, announces by email the API client credentials that expire within
/// <see cref="ApiClientService.ExpiryNotice"/>: to the owners of the client's organization, or to the platform
/// administrators for a platform client. Each credential is announced once. Without the instance email nothing is sent
/// and the credentials stay pending, so they are announced once it is configured.
/// </summary>
public sealed class ApiCredentialExpiryNotices(IServiceScopeFactory scopes, SystemEmailService emails, TimeProvider time, ILogger<ApiCredentialExpiryNotices> logger)
{
    public const string RecurringJobId = "dotfoundry:api-credential-expiry";
    public const string TemplateCode = "ApiCredentialExpiring";

    public static SystemEmailTemplateDefinition Template() => new(TemplateCode, "API credential expiring",
        "An API credential of {{ClientName}} expires on {{ExpiresOn}}",
        "Hello {{UserName}},\n\nThe credential **{{CredentialName}}** of the API client **{{ClientName}}** expires on {{ExpiresOn}}. After that date its secret no longer gets tokens.\n\nTo replace it without downtime, open the client in the {{InstanceName}} admin center, choose *New credential*, deploy the new secret and then revoke the old one.",
        ["ClientName", "CredentialName", "ExpiresOn"], typeof(ApiCredentialExpiryNotices).Assembly);

    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken cancellationToken) => await SendAsync(cancellationToken);

    /// <summary>Sends the pending notices; returns how many credentials were announced.</summary>
    public async Task<int> SendAsync(CancellationToken cancellationToken = default)
    {
        if (!await emails.IsConfiguredAsync(cancellationToken)) return 0;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SecurityDbContext>();
        var now = time.GetUtcNow();
        var limit = now + ApiClientService.ExpiryNotice;
        var due = await db.ApiClientCredentials
            .Where(c => c.RevokedAt == null && c.ExpiryNoticeSentAt == null && c.ExpiresAt != null && c.ExpiresAt > now && c.ExpiresAt <= limit)
            .ToListAsync(cancellationToken);
        if (due.Count == 0) return 0;
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var clients = scope.ServiceProvider.GetRequiredService<ApiClientService>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var members = scope.ServiceProvider.GetRequiredService<OrganizationMembers>();
        var sent = 0;
        foreach (var credential in due)
        {
            var application = await applications.FindByIdAsync(credential.ApplicationId.ToString(), cancellationToken);
            if (application is null) continue;
            var organization = await clients.OrganizationOfAsync(application, cancellationToken);
            var recipients = organization is null
                ? (await users.GetUsersInRoleAsync(SecurityDefaults.AdministratorRole)).ToList()
                : await OwnersAsync(users, members, organization);
            var clientName = await applications.GetDisplayNameAsync(application, cancellationToken) ?? string.Empty;
            foreach (var user in recipients.Where(u => !string.IsNullOrEmpty(u.Email)).DistinctBy(u => u.Id))
            {
                try
                {
                    await emails.SendAsync(TemplateCode, new SystemEmailRecipient(user.Email!, user.DisplayName, user.Language), new Dictionary<string, string?>
                    {
                        ["ClientName"] = clientName,
                        ["CredentialName"] = credential.Name,
                        ["ExpiresOn"] = SystemEmailService.WithCulture(user.Language ?? "en", () => credential.ExpiresAt!.Value.ToString("D", CultureInfo.CurrentUICulture)),
                    }, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "The expiry notice of API credential {Credential} could not be queued for user {User}.", credential.Id, user.Id);
                }
            }
            credential.ExpiryNoticeSentAt = now;
            sent++;
        }
        await db.SaveChangesAsync(cancellationToken);
        return sent;
    }

    private static async Task<List<AppUser>> OwnersAsync(UserManager<AppUser> users, OrganizationMembers members, string organization)
    {
        var owners = new List<AppUser>();
        foreach (var member in members.Of(organization).Where(m => m.Role == DotFoundry.ControlPlane.OrganizationRole.Owner))
            if (await users.FindByIdAsync(member.UserId.ToString()) is { } user)
                owners.Add(user);
        return owners;
    }
}
