using System.Text;
using EduFlow.Application.Services;
using Microsoft.Extensions.Hosting;

namespace EduFlow.Infrastructure.Email;

public sealed class FileEmailSender(IHostEnvironment environment) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(environment.ContentRootPath, "App_Data", "emails");
        Directory.CreateDirectory(directory);
        var fileName = $"{DateTimeOffset.UtcNow:yyyyMMddTHHmmssfffZ}_{Guid.NewGuid():N}.txt";
        var path = Path.Combine(directory, fileName);
        var content = new StringBuilder()
            .AppendLine($"To: {message.To}")
            .AppendLine($"Subject: {message.Subject}")
            .AppendLine()
            .AppendLine(message.TextBody);
        if (!string.IsNullOrWhiteSpace(message.HtmlBody))
        {
            content.AppendLine().AppendLine("HTML:").AppendLine(message.HtmlBody);
        }

        await File.WriteAllTextAsync(path, content.ToString(), cancellationToken);
    }
}
