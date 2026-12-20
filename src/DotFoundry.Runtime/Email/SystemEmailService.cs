using System.Globalization;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Branding;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Email;

/// <summary>Instance email codes (range <c>DF0550</c>–<c>DF0559</c>, shared with account recovery and sign-in).</summary>
public static class SystemEmailErrors
{
    /// <summary>A system email is sent but the instance has no enabled email account (Admin center, Instance Email).</summary>
    public const string NotConfigured = "DF0550";

    /// <summary>A system email template uses a placeholder it does not have, or its subject or body is empty.</summary>
    public const string InvalidTemplate = "DF0551";
}

/// <summary>
/// A system email the platform sends (password reset, welcome…): its code, what it is for, the built-in English subject
/// and body (translated through <paramref name="Texts"/>' translation files) and the placeholders it fills in besides the
/// common ones (<see cref="SystemEmailService.CommonPlaceholders"/>). Registered as a singleton by the area that sends it.
/// </summary>
public sealed record SystemEmailTemplateDefinition(string Code, string Name, string Subject, string Body, IReadOnlyList<string> Placeholders, Assembly Texts)
{
    /// <summary>Every placeholder the template may use.</summary>
    public IReadOnlyList<string> AllPlaceholders => [.. SystemEmailService.CommonPlaceholders, .. Placeholders];
}

/// <summary>Who receives a system email and in which language (<c>null</c>: English).</summary>
public sealed record SystemEmailRecipient(string Address, string? Name, string? Language);

/// <summary>A template's subject and body in one language, and whether staff changed them.</summary>
public sealed record SystemEmailText(SystemEmailTemplateDefinition Template, string Language, string Subject, string Body, bool Customized, DateTimeOffset? ModifiedAt);

/// <summary>
/// The instance's own email: system emails (password reset, welcome…) go out through the instance email account, an
/// <see cref="EmailAccount"/> with code <see cref="AccountCode"/> in the control plane, set up by platform staff in the
/// Admin center. They use the same outbox and background sender as the environments' emails. Each template can be
/// changed per language; the email is drawn in a fixed layout with the instance's name and color. Singleton.
/// </summary>
public sealed class SystemEmailService(EnvironmentRegistry registry, IServiceScopeFactory scopes, IEnumerable<SystemEmailTemplateDefinition> templates,
    InstanceBrandingService branding, TimeProvider time, IServiceProvider services, ILogger<SystemEmailService> logger)
{
    /// <summary>The code of the instance email account in the control plane.</summary>
    public const string AccountCode = "SYSTEM";

    /// <summary>Placeholders every template can use.</summary>
    public static readonly IReadOnlyList<string> CommonPlaceholders = ["InstanceName", "InstanceUrl", "UserName", "UserEmail"];

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);

    private readonly IReadOnlyList<SystemEmailTemplateDefinition> _templates = [.. templates.DistinctBy(t => t.Code).OrderBy(t => t.Code, StringComparer.Ordinal)];
    private (bool Configured, DateTimeOffset ReadAt)? _configured;
    private Uri? _seenAddress;

    /// <summary>The instance's name, as emails show it.</summary>
    public string InstanceName => branding.Current.AppName;

    /// <summary>The templates registered in this host.</summary>
    public IReadOnlyList<SystemEmailTemplateDefinition> Templates => _templates;

    public SystemEmailTemplateDefinition Template(string code)
        => _templates.FirstOrDefault(t => t.Code == code) ?? throw new PlatformException(T("There is no system email template {0}.", code));

    /// <summary>
    /// The instance's address for links in emails: <c>DotFoundry:PublicUrl</c>. Without it there is none, except in
    /// development, where it is the address of the first request: a <c>Host</c> header is chosen by whoever sends the
    /// request, so in production it would let anyone point someone else's reset link at their own server.
    /// </summary>
    public Uri? BaseAddress => services.GetService<PublicAddressOptions>()?.Url
        ?? (services.GetService<IHostEnvironment>()?.IsDevelopment() == true ? _seenAddress : null);

    /// <summary>Remembers the address requests arrive at, for links in development without <c>DotFoundry:PublicUrl</c>.</summary>
    public void Seen(Uri address) => _seenAddress ??= address;

    /// <summary>Whether the instance email account exists, is enabled and has a valid sender.</summary>
    public async Task<bool> IsConfiguredAsync(CancellationToken cancellationToken = default)
    {
        if (_configured is { } cached && time.GetUtcNow() - cached.ReadAt < CacheLifetime)
            return cached.Configured;
        bool configured;
        try
        {
            await using var control = await ControlAsync(cancellationToken);
            var context = control.Db;
            configured = await context.Set<EmailAccount>().AsNoTracking()
                .Where(a => a.Code == AccountCode && a.Enabled).Select(a => a.FromAddress).FirstOrDefaultAsync(cancellationToken) is { } from && EmailAddresses.IsValid(from);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not read the instance email account.");
            configured = false;
        }
        _configured = (configured, time.GetUtcNow());
        return configured;
    }

    /// <summary>
    /// Queues a system email in the instance outbox and wakes the sender. Throws <c>DF0550</c> without an instance email
    /// account.
    /// </summary>
    public async Task<int> SendAsync(string code, SystemEmailRecipient recipient, IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default)
    {
        if (!await IsConfiguredAsync(cancellationToken))
            throw new EmailException(SystemEmailErrors.NotConfigured, T("The instance has no email account: platform staff set it up in the Admin center, Instance Email."));
        if (!EmailAddresses.IsValid(recipient.Address))
            throw new EmailException(EmailErrors.InvalidAddress, T("'{0}' is not a valid email address.", recipient.Address));
        var text = await TextAsync(code, recipient.Language, cancellationToken);
        var (subject, html) = Render(text, WithCommon(values, recipient));
        await using var control = await ControlAsync(cancellationToken);
        var context = control.Db;
        var now = time.GetUtcNow();
        var entry = new EmailOutboxEntry
        {
            AccountCode = AccountCode,
            Status = EmailStatus.Queued,
            To = EmailAddresses.Join(EmailAddresses.Parse([recipient.Address])),
            Subject = subject.Length > 250 ? subject[..250] : subject,
            Body = html,
            BodyFormat = EmailBodyFormat.Html,
            NextAttemptAt = now,
            QueuedAt = now,
            QueuedBy = code.Length > 50 ? code[..50] : code,
        };
        context.Add(entry);
        await context.SaveChangesAsync(cancellationToken);
        services.GetService<EmailDispatcher>()?.Wake();
        return entry.EntryNo;
    }

    /// <summary>The subject and HTML body of a text with its values (the common ones already added).</summary>
    public (string Subject, string Html) Render(SystemEmailText text, IReadOnlyDictionary<string, string?> values)
    {
        var current = branding.Current;
        var footer = WithCulture(text.Language, () => T("{0} sent this email automatically. Do not reply to it.", current.AppName));
        return (SystemEmailRenderer.Subject(text.Subject, values), SystemEmailRenderer.Html(text.Body, values, current.AppName, current.IconBackground, footer));
    }

    /// <summary>The values plus the common ones: the instance's name and address and the recipient.</summary>
    public IReadOnlyDictionary<string, string?> WithCommon(IReadOnlyDictionary<string, string?> values, SystemEmailRecipient recipient)
    {
        var all = new Dictionary<string, string?>(values, StringComparer.Ordinal)
        {
            ["InstanceName"] = branding.Current.AppName,
            ["InstanceUrl"] = BaseAddress?.AbsoluteUri,
            ["UserEmail"] = recipient.Address,
        };
        all.TryAdd("UserName", string.IsNullOrWhiteSpace(recipient.Name) ? recipient.Address : recipient.Name);
        return all;
    }

    /// <summary>The text that is sent for a template in a language: staff's version, or the built-in one translated.</summary>
    public async Task<SystemEmailText> TextAsync(string code, string? language, CancellationToken cancellationToken = default)
    {
        var template = Template(code);
        var lang = Language(language);
        await using var control = await ControlAsync(cancellationToken);
        var context = control.Db;
        var saved = await context.Set<SystemEmailTemplate>().AsNoTracking().FirstOrDefaultAsync(t => t.Code == code && t.Language == lang, cancellationToken);
        return saved is null ? BuiltIn(template, lang) : new SystemEmailText(template, lang, saved.Subject, saved.Body, true, saved.SystemModifiedAt);
    }

    /// <summary>Every template in every platform language.</summary>
    public async Task<IReadOnlyList<SystemEmailText>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var control = await ControlAsync(cancellationToken);
        var context = control.Db;
        var saved = await context.Set<SystemEmailTemplate>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. from template in _templates
                   from language in PlatformLanguages
                   let own = saved.FirstOrDefault(s => s.Code == template.Code && s.Language == language)
                   select own is null ? BuiltIn(template, language) : new SystemEmailText(template, language, own.Subject, own.Body, true, own.SystemModifiedAt)];
    }

    /// <summary>The built-in text of a template, in the language.</summary>
    public static SystemEmailText BuiltIn(SystemEmailTemplateDefinition template, string language)
        => WithCulture(language, () => new SystemEmailText(template, language, Of(template.Texts, template.Subject), Of(template.Texts, template.Body), false, null));

    /// <summary>Saves staff's version of a template in a language; throws <c>DF0551</c> if it is not valid.</summary>
    public async Task SaveAsync(string code, string language, string subject, string body, CancellationToken cancellationToken = default)
    {
        var template = Template(code);
        var lang = Language(language);
        Validate(template, subject, body);
        await using var control = await ControlAsync(cancellationToken);
        var context = control.Db;
        var row = await context.Set<SystemEmailTemplate>().FirstOrDefaultAsync(t => t.Code == code && t.Language == lang, cancellationToken);
        if (row is null)
        {
            row = new SystemEmailTemplate { Code = code, Language = lang };
            context.Add(row);
        }
        row.Subject = subject.Trim();
        row.Body = body.Trim();
        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Goes back to the built-in text of the template in that language.</summary>
    public async Task RestoreAsync(string code, string language, CancellationToken cancellationToken = default)
    {
        var lang = Language(language);
        await using var control = await ControlAsync(cancellationToken);
        var context = control.Db;
        await context.Set<SystemEmailTemplate>().Where(t => t.Code == code && t.Language == lang).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>Checks the subject and body: not empty, and only placeholders the template has.</summary>
    public static void Validate(SystemEmailTemplateDefinition template, string? subject, string? body)
    {
        if (string.IsNullOrWhiteSpace(subject))
            throw new FieldValidationException(nameof(SystemEmailTemplate.Subject), T("The subject cannot be empty. ({0})", SystemEmailErrors.InvalidTemplate));
        if (string.IsNullOrWhiteSpace(body))
            throw new FieldValidationException(nameof(SystemEmailTemplate.Body), T("The body cannot be empty. ({0})", SystemEmailErrors.InvalidTemplate));
        var allowed = template.AllPlaceholders.ToHashSet(StringComparer.Ordinal);
        foreach (var (field, text) in new[] { (nameof(SystemEmailTemplate.Subject), subject), (nameof(SystemEmailTemplate.Body), body) })
            if (SystemEmailRenderer.PlaceholdersOf(text).FirstOrDefault(p => !allowed.Contains(p)) is { } unknown)
                throw new FieldValidationException(field, T("{{{0}}} is not a placeholder of this template. It can use: {1}. ({2})",
                    unknown, string.Join(", ", template.AllPlaceholders.Select(p => "{{" + p + "}}")), SystemEmailErrors.InvalidTemplate));
    }

    /// <summary>Sample values to try a template: each placeholder shows its own name, the addresses point at the instance.</summary>
    public IReadOnlyDictionary<string, string?> SampleValues(SystemEmailTemplateDefinition template)
    {
        var address = BaseAddress?.AbsoluteUri ?? "https://example.com/";
        return template.Placeholders.ToDictionary(p => p, p => (string?)(SystemEmailRenderer.AddressPlaceholders.Contains(p) ? address : $"[{p}]"), StringComparer.Ordinal);
    }

    // ---- The instance outbox ----

    /// <summary>The newest emails of the instance outbox (at most <paramref name="take"/>).</summary>
    public async Task<IReadOnlyList<EmailOutboxEntry>> OutboxAsync(CancellationToken cancellationToken = default, int take = 500)
    {
        await using var control = await ControlAsync(cancellationToken);
        return await control.Db.Set<EmailOutboxEntry>().AsNoTracking().Where(e => e.AccountCode == AccountCode)
            .OrderByDescending(e => e.EntryNo).Take(take).ToListAsync(cancellationToken);
    }

    /// <summary>Queues failed or cancelled emails again, with their attempts back to zero; returns how many.</summary>
    public async Task<int> RetryAsync(IReadOnlyCollection<int> entries, CancellationToken cancellationToken = default)
    {
        await using var control = await ControlAsync(cancellationToken);
        var now = time.GetUtcNow();
        var count = await control.Db.Set<EmailOutboxEntry>()
            .Where(e => entries.Contains(e.EntryNo) && e.AccountCode == AccountCode && (e.Status == EmailStatus.Failed || e.Status == EmailStatus.Cancelled))
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, EmailStatus.Queued).SetProperty(e => e.Attempts, 0)
                .SetProperty(e => e.NextAttemptAt, now).SetProperty(e => e.LastError, (string?)null), cancellationToken);
        if (count > 0) services.GetService<EmailDispatcher>()?.Wake();
        return count;
    }

    /// <summary>Cancels queued emails; returns how many.</summary>
    public async Task<int> CancelAsync(IReadOnlyCollection<int> entries, CancellationToken cancellationToken = default)
    {
        await using var control = await ControlAsync(cancellationToken);
        return await control.Db.Set<EmailOutboxEntry>()
            .Where(e => entries.Contains(e.EntryNo) && e.AccountCode == AccountCode && e.Status == EmailStatus.Queued)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, EmailStatus.Cancelled).SetProperty(e => e.NextAttemptAt, (DateTimeOffset?)null), cancellationToken);
    }

    // ---- The instance email account ----

    /// <summary>The instance email account and the outbox setup of the control plane (null if never saved).</summary>
    public async Task<(EmailAccount? Account, EmailSetup? Setup)> ReadSettingsAsync(CancellationToken cancellationToken = default)
    {
        await using var control = await ControlAsync(cancellationToken);
        var context = control.Db;
        var account = await context.Set<EmailAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Code == AccountCode, cancellationToken);
        var setup = await context.Set<EmailSetup>().AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        return (account, setup);
    }

    /// <summary>Creates or changes the instance email account and the outbox setup.</summary>
    public async Task SaveSettingsAsync(Action<EmailAccount, EmailSetup> change, CancellationToken cancellationToken = default)
    {
        await using (var control = await ControlAsync(cancellationToken))
        {
            var context = control.Db;
            var account = await context.Set<EmailAccount>().FirstOrDefaultAsync(a => a.Code == AccountCode, cancellationToken);
            if (account is null)
            {
                account = new EmailAccount { Code = AccountCode, Name = T("Instance email"), IsDefault = true, Enabled = false };
                context.Add(account);
            }
            var setup = await context.Set<EmailSetup>().FirstOrDefaultAsync(cancellationToken);
            if (setup is null)
            {
                setup = new EmailSetup();
                context.Add(setup);
            }
            change(account, setup);
            if (account.FromAddress.Length > 0 && !EmailAddresses.IsValid(account.FromAddress))
                throw new FieldValidationException(nameof(EmailAccount.FromAddress), T("'{0}' is not a valid email address.", account.FromAddress));
            await context.SaveChangesAsync(cancellationToken);
        }
        _configured = null;
    }

    /// <summary>A context on the control plane database, disposed with its scope.</summary>
    private async Task<ControlContext> ControlAsync(CancellationToken cancellationToken)
    {
        var scope = registry.ControlPlane.CreateScope(scopes);
        try
        {
            return new ControlContext(scope, await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken));
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    private sealed class ControlContext(AsyncServiceScope scope, PlatformDbContext db) : IAsyncDisposable
    {
        public PlatformDbContext Db => db;

        public async ValueTask DisposeAsync()
        {
            await db.DisposeAsync();
            await scope.DisposeAsync();
        }
    }

    /// <summary>A platform language (<c>en</c> if not one).</summary>
    public static string Language(string? language)
    {
        var two = string.IsNullOrWhiteSpace(language) ? "en" : language.Split('-')[0].Trim().ToLowerInvariant();
        return PlatformLanguages.Contains(two) ? two : "en";
    }

    /// <summary>Runs with the UI culture of the language, so translated texts come out in it.</summary>
    public static TResult WithCulture<TResult>(string language, Func<TResult> run)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(Language(language));
            return run();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
