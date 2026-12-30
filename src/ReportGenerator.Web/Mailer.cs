using System.Net;
using System.Net.Mail;
using System.Text;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>שליחה של קובץ מתוזמן. OnlyWithRows: אם הדוח ריק, לא נשלח דבר.</summary>
public sealed record MailSettings(IReadOnlyList<string> To, string? Subject = null, string? Text = null, bool OnlyWithRows = false);

/// <summary>שולח דרך שרת ה-SMTP שהוגדר תחת Smtp בקובץ ההגדרות.</summary>
public sealed class Mailer(IConfiguration config)
{
    public const int MaxRecipients = 50;
    public bool Enabled => !string.IsNullOrWhiteSpace(config["Smtp:Host"]) && !string.IsNullOrWhiteSpace(config["Smtp:From"]);

    public IReadOnlyList<MailAddress> Check(MailSettings mail)
    {
        if (!Enabled) throw new ReportException("שליחת מייל לא הוגדרה בשרת. מנהל מגדיר אותה תחת Smtp בקובץ ההגדרות.");
        if (mail.To is not { Count: > 0 }) throw new ReportException("יש להזין לפחות כתובת מייל אחת.");
        if (mail.To.Count > MaxRecipients) throw new ReportException($"אפשר לשלוח עד {MaxRecipients} כתובות.");
        var domains = config.GetSection("Smtp:AllowedDomains").Get<string[]>() ?? [];
        return mail.To.Select(to =>
        {
            // רק כתובת פשוטה: בלי שם תצוגה, ובלי כמה כתובות בשורה אחת
            if (!MailAddress.TryCreate(to?.Trim(), out var address) || address.Address != to!.Trim() || !address.Host.Contains('.')) throw new ReportException($"כתובת המייל {to} לא תקינה.");
            if (domains.Length > 0 && !domains.Any(d => d.TrimStart('@').Equals(address.Host, StringComparison.OrdinalIgnoreCase))) throw new ReportException($"אי אפשר לשלוח ל-{address.Address}. בשרת הזה מותר לשלוח רק לכתובות של {string.Join(", ", domains)}.");
            return address;
        }).DistinctBy(a => a.Address.ToLowerInvariant()).ToList();
    }

    /// <param name="name">שם הקובץ המצורף.</param>
    /// <returns>false אם הקובץ גדול מהמותר, ואז נשלחה הודעה בלעדיו.</returns>
    public async Task<bool> SendAsync(MailSettings mail, string title, string body, string name, LetterFile file, CancellationToken ct)
    {
        var to = Check(mail); var limit = config.GetValue("Smtp:MaxMegabytes", 15); var fits = file.Content.LongLength <= limit * 1024L * 1024L;
        using var message = new MailMessage { From = new MailAddress(config["Smtp:From"]!), SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8, HeadersEncoding = Encoding.UTF8 };
        foreach (var a in to) message.To.Add(a);
        var subject = string.IsNullOrWhiteSpace(mail.Subject) ? title : mail.Subject; message.Subject = string.Join(' ', subject.Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        message.Body = (string.IsNullOrWhiteSpace(mail.Text) ? "" : mail.Text.Trim() + "\r\n\r\n") + body + (fits ? "" : $"\r\nהקובץ גדול מ-{limit} מגה-בייט ולכן לא צורף. אפשר להוריד אותו מהמחולל, במסך התזמון.");
        if (fits) message.Attachments.Add(new Attachment(new MemoryStream(file.Content), name, file.ContentType) { NameEncoding = Encoding.UTF8 });

        using var client = new SmtpClient(config["Smtp:Host"], config.GetValue("Smtp:Port", 587)) { EnableSsl = config.GetValue("Smtp:Ssl", true) };
        if (config["Smtp:User"] is { Length: > 0 } user) client.Credentials = new NetworkCredential(user, config["Smtp:Password"]);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct); time.CancelAfter(TimeSpan.FromMinutes(2));
        try { await client.SendMailAsync(message, time.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ReportException("שרת המייל לא ענה."); }
        catch (SmtpException e) { throw new ReportException(e.InnerException is null ? e.Message : $"{e.Message} {e.InnerException.Message}"); }
        return fits;
    }
}
