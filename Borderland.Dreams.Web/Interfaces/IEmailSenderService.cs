namespace Borderland.Dreams.Interfaces;

public record OutboundEmail(string To, string Subject, string? HtmlBody = null);

public interface IEmailSenderService
{
    Task SendEmailAsync(string to, string subject, string htmlBody, string? tag = null);
    Task SendEmailInBatchesAsync(IReadOnlyCollection<OutboundEmail> emails, string? tag = null);
    bool CanSendEmail();
}
