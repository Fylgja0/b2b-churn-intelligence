using ChurnIntelligence.Application.Abstractions.Email;

namespace ChurnIntelligence.Infrastructure.Email;

public sealed class DisabledEmailSender : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException("Email sending is disabled in this environment.");
    }
}
