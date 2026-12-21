using Borderland.Dreams.Interfaces;

namespace Borderland.Dreams.E2E.Tests.Infrastructure;

public sealed record RecordedEmail(string To, string Subject, string? HtmlBody, string? Tag);

public sealed class FakeEmailSender : IEmailSenderService
{
    private readonly Lock _lock = new();
    private readonly List<RecordedEmail> _sentEmails = [];

    public bool CanSend { get; set; } = true;

    public IReadOnlyList<RecordedEmail> SentEmails
    {
        get
        {
            lock (_lock)
            {
                return _sentEmails.ToArray();
            }
        }
    }

    public Task SendEmailAsync(string to, string subject, string htmlBody, string? tag = null)
    {
        lock (_lock)
        {
            _sentEmails.Add(new RecordedEmail(to, subject, htmlBody, tag));
        }

        return Task.CompletedTask;
    }

    public Task SendEmailInBatchesAsync(IReadOnlyCollection<OutboundEmail> emails, string? tag = null)
    {
        lock (_lock)
        {
            foreach (var email in emails)
            {
                _sentEmails.Add(new RecordedEmail(email.To, email.Subject, email.HtmlBody, tag));
            }
        }

        return Task.CompletedTask;
    }

    public bool CanSendEmail() => CanSend;

    public void Clear()
    {
        lock (_lock)
        {
            _sentEmails.Clear();
        }
    }
}
