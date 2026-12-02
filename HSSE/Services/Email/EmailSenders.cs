using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace HSSE.Services.Email;

public sealed record OutgoingEmail(string To, string Subject, string HtmlBody, string? TextBody);

/// <summary>Envoi réel d'un e-mail (appelé uniquement par la tâche de la boîte d'envoi).</summary>
public interface IEmailSender
{
    /// <summary>Nom affiché dans l'administration (ex. « Journal (démonstration) », « SMTP smtp.office365.com »).</summary>
    string Description { get; }

    Task SendAsync(OutgoingEmail email, CancellationToken ct);
}

/// <summary>Développement / démonstration : l'e-mail est écrit dans les journaux, rien ne part.</summary>
public sealed class LogEmailSender(ILogger<LogEmailSender> logger) : IEmailSender
{
    public string Description => "Journal (démonstration) : aucun e-mail ne quitte le serveur";

    public Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        logger.LogInformation("E-mail (non envoyé, mode journal) à {To} : {Subject}\n{Text}", email.To, email.Subject,
            email.TextBody ?? "(HTML uniquement)");
        return Task.CompletedTask;
    }
}

public sealed class SmtpOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? User { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "docuflow@exemple.sn";
    public string FromName { get; set; } = "DP World DocuFlow";

    /// <summary>StartTls (587), SslOnConnect (465) ou None (relais interne).</summary>
    public string Security { get; set; } = "StartTls";
}

/// <summary>Production : envoi par SMTP (MailKit), paramètres Smtp:* hors du code (variables d'environnement, secrets).</summary>
public sealed class SmtpEmailSender(Microsoft.Extensions.Options.IOptions<SmtpOptions> options) : IEmailSender
{
    private readonly SmtpOptions _options = options.Value;

    public string Description => $"SMTP {_options.Host}:{_options.Port}";

    public async Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(_options.FromName, _options.From));
        message.To.Add(MailboxAddress.Parse(email.To));
        message.Subject = email.Subject;
        message.Body = new BodyBuilder { HtmlBody = email.HtmlBody, TextBody = email.TextBody }.ToMessageBody();

        var security = _options.Security switch
        {
            "SslOnConnect" => SecureSocketOptions.SslOnConnect,
            "None" => SecureSocketOptions.None,
            _ => SecureSocketOptions.StartTls,
        };

        var host = _options.Host ?? throw new InvalidOperationException("Smtp:Host n'est pas renseigné.");
        using var client = new SmtpClient { Timeout = 20_000 };
        await client.ConnectAsync(host, _options.Port, security, ct);
        if (!string.IsNullOrEmpty(_options.User))
        {
            await client.AuthenticateAsync(_options.User, _options.Password ?? string.Empty, ct);
        }
        await client.SendAsync(new MailKit.SendRequest(message), ct);
        await client.DisconnectAsync(true, ct);
    }
}
