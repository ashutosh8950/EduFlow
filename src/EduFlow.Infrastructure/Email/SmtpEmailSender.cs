using EduFlow.Application.Services;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace EduFlow.Infrastructure.Email;

public sealed class SmtpEmailSender(EmailOptions options) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        var mimeMessage = new MimeMessage();
        mimeMessage.From.Add(new MailboxAddress(options.Smtp.FromName, options.Smtp.FromAddress));
        mimeMessage.To.Add(MailboxAddress.Parse(message.To));
        mimeMessage.Subject = message.Subject;
        var body = new BodyBuilder { TextBody = message.TextBody, HtmlBody = message.HtmlBody };
        mimeMessage.Body = body.ToMessageBody();

        using var client = new SmtpClient
        {
            Timeout = 15_000
        };
        var secureSocketOptions = options.Smtp.UseStartTls
            ? SecureSocketOptions.StartTls
            : SecureSocketOptions.Auto;
        await client.ConnectAsync(options.Smtp.Host, options.Smtp.Port, secureSocketOptions, cancellationToken);
        if (!string.IsNullOrWhiteSpace(options.Smtp.Username))
        {
            await client.AuthenticateAsync(options.Smtp.Username, options.Smtp.Password ?? string.Empty, cancellationToken);
        }

        await client.SendAsync(mimeMessage, cancellationToken);
        await client.DisconnectAsync(true, cancellationToken);
    }
}
