using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Email;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Storage;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Email;

/// <summary>
/// <see cref="IEmail"/> sobre la unidad de trabajo de quien encola (la acción, el suscriptor o el job): el correo es una fila
/// de <see cref="EmailOutboxEntry"/> en su transacción, con los adjuntos copiados al almacenamiento del entorno. Al
/// confirmarse, despierta el envío en segundo plano para que no espere a la siguiente pasada. La bandeja es de la plataforma:
/// encolar no pide permisos de tabla a quien actúa.
/// </summary>
public sealed class EmailService(PlatformDbContext db, IServiceProvider services) : IEmail
{
    public async Task<int> EnqueueAsync(EmailMessage message, string? account = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (db.Metadata.FindTable(typeof(EmailOutboxEntry)) is null)
            throw new InvalidOperationException("The email tables are not installed in this environment.");
        var options = services.GetService<EmailOptions>() ?? new EmailOptions();
        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;

        var mailbox = await AccountAsync(db, account, cancellationToken);
        var to = EmailAddresses.Parse(message.To);
        var cc = EmailAddresses.Parse(message.Cc);
        var bcc = EmailAddresses.Parse(message.Bcc);
        if (to.Count + cc.Count + bcc.Count == 0)
            throw new EmailException(EmailErrors.InvalidAddress, T("The email has no recipients."));
        var replyTo = string.IsNullOrWhiteSpace(message.ReplyTo) ? null : EmailAddresses.Parse([message.ReplyTo]) switch
        {
            [var single] => single,
            _ => throw new EmailException(EmailErrors.InvalidAddress, T("Reply To takes a single address.")),
        };

        string? sourceTable = null, sourceKey = null;
        Guid? sourceRecord = null;
        if (message.Source is { } source && db.Metadata.FindTable(source.GetType()) is { } table)
        {
            var target = table.Extends ?? table;
            sourceTable = target.QualifiedName;
            sourceRecord = source.SystemId == Guid.Empty ? null : source.SystemId;
            sourceKey = Truncate(ChangeLogCapture.PrimaryKeyText(target, source), 250);
        }

        var user = services.GetService<ICurrentUser>();
        var now = time.GetUtcNow();
        var entry = new EmailOutboxEntry
        {
            AccountCode = mailbox,
            Status = EmailStatus.Queued,
            To = EmailAddresses.Join(to),
            Cc = cc.Count == 0 ? null : EmailAddresses.Join(cc),
            Bcc = bcc.Count == 0 ? null : EmailAddresses.Join(bcc),
            ReplyTo = replyTo?.ToString(),
            Subject = Truncate(message.Subject.ReplaceLineEndings(" "), 250),
            Body = message.IsHtml ? EmailHtml.Sanitize(message.Body) : message.Body,
            BodyFormat = message.IsHtml ? EmailBodyFormat.Html : EmailBodyFormat.Text,
            NextAttemptAt = now,
            QueuedAt = now,
            QueuedBy = user?.UserCode ?? user?.DisplayName,
            Company = db.CurrentCompany,
            SourceTable = sourceTable,
            SourceRecord = sourceRecord,
            SourceKey = sourceKey,
            AttachmentCount = message.Attachments.Count,
        };
        if (entry.To.Length > 2048 || entry.Cc?.Length > 2048 || entry.Bcc?.Length > 2048)
            throw new EmailException(EmailErrors.InvalidAddress, T("There are too many recipients for one email."));
        db.Add(entry);
        await db.SaveChangesAsync(cancellationToken);

        if (message.Attachments.Count > 0)
            await AttachAsync(entry, message.Attachments, options, cancellationToken);

        if (services.GetService<EmailDispatcher>() is { } dispatcher)
            db.OnCommitted(dispatcher.Wake);
        return entry.EntryNo;
    }

    public async Task<CultureInfo> CultureOfAsync(string userCode, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(userCode) && services.GetService<IUserDirectory>() is { } directory
            && await directory.FindAsync(userCode, cancellationToken) is { Language: { Length: > 0 } language })
        {
            try { return CultureInfo.GetCultureInfo(language); }
            catch (CultureNotFoundException) { }
        }
        return CultureInfo.GetCultureInfo("en");
    }

    /// <summary>
    /// El código del buzón: el indicado o el de por defecto, existente y habilitado. No lee las credenciales: encolar no
    /// necesita descifrarlas.
    /// </summary>
    public static async Task<string> AccountAsync(PlatformDbContext db, string? code, CancellationToken cancellationToken)
    {
        var accounts = db.Set<EmailAccount>().AsNoTracking();
        (string Code, bool Enabled)? account;
        if (string.IsNullOrWhiteSpace(code))
        {
            account = await accounts.Where(a => a.IsDefault).OrderBy(a => a.Code).Select(a => new ValueTuple<string, bool>(a.Code, a.Enabled)).FirstOrDefaultAsync(cancellationToken) is { Item1: not null } found ? found : null;
            if (account is null)
                throw new EmailException(EmailErrors.NoAccount, T("No email account was given and the environment has no default email account. Set one up in Email Accounts."));
        }
        else
        {
            var trimmed = code.Trim();
            account = await accounts.Where(a => a.Code == trimmed).Select(a => new ValueTuple<string, bool>(a.Code, a.Enabled)).FirstOrDefaultAsync(cancellationToken) is { Item1: not null } found ? found : null;
            if (account is null)
                throw new EmailException(EmailErrors.AccountNotAvailable, T("The email account {0} does not exist.", trimmed));
        }
        if (!account.Value.Enabled)
            throw new EmailException(EmailErrors.AccountNotAvailable, T("The email account {0} is disabled.", account.Value.Code));
        return account.Value.Code;
    }

    private async Task AttachAsync(EmailOutboxEntry entry, IReadOnlyList<EmailAttachment> attachments, EmailOptions options, CancellationToken cancellationToken)
    {
        var blobs = services.GetRequiredService<IBlobStore>();
        var storage = services.GetService<StorageOptions>() ?? new StorageOptions();
        var database = db.Database.GetDbConnection().Database;
        var table = db.Metadata.FindTable(typeof(EmailOutboxAttachment))!;
        var field = table.FindField(nameof(EmailOutboxAttachment.File))!.Key;
        long total = 0;
        var line = 0;
        foreach (var attachment in attachments)
        {
            Stream content;
            string fileName;
            string? contentType;
            if (attachment.FileId is { } id)
            {
                var file = await db.Set<StoredFile>().AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, cancellationToken)
                    ?? throw new PlatformException(T("The file {0} to attach does not exist.", id));
                content = await blobs.OpenReadAsync(FileStorage.KeyOf(database, file.Id), cancellationToken)
                    ?? throw new PlatformException(T("The content of '{0}' is missing from the storage.", file.FileName));
                fileName = attachment.FileName ?? file.FileName;
                contentType = file.ContentType;
                if (total + file.Size > options.MaxAttachmentBytes)
                {
                    await content.DisposeAsync();
                    throw TooLarge(options);
                }
            }
            else
            {
                content = attachment.Content!;
                fileName = attachment.FileName ?? "attachment";
                contentType = attachment.ContentType;
            }

            var row = new StoredFile { TableName = table.QualifiedName, FieldName = field };
            var remaining = options.MaxAttachmentBytes - total;
            await using (content)
            {
                try
                {
                    await FileStorage.UploadAsync(blobs, Math.Min(storage.MaxFileSize, remaining), database, row, fileName, contentType, content, cancellationToken);
                }
                catch (PlatformException) when (remaining < storage.MaxFileSize)
                {
                    // Lo que pasa del límite es el total de los adjuntos, no el tamaño máximo de un archivo.
                    throw TooLarge(options);
                }
            }
            total += row.Size;
            db.Add(row);
            db.Add(new EmailOutboxAttachment
            {
                EntryNo = entry.EntryNo,
                LineNo = ++line * 10000,
                File = row.Id,
                FileName = row.FileName,
                ContentType = row.ContentType,
                ContentId = attachment.ContentId,
                Size = row.Size,
            });
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private static EmailException TooLarge(EmailOptions options)
        => new(EmailErrors.AttachmentsTooLarge, T("The attachments of the email add up to more than {0} MB.", options.MaxAttachmentBytes / (1024 * 1024)));

    private static string Truncate(string text, int length) => text.Length > length ? text[..length] : text;
}
