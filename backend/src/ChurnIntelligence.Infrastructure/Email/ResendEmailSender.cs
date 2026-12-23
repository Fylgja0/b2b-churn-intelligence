using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using ChurnIntelligence.Application.Abstractions.Email;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChurnIntelligence.Infrastructure.Email;

public sealed class ResendEmailSender(
    HttpClient httpClient,
    IOptions<EmailOptions> emailOptions,
    ILogger<ResendEmailSender> logger) : IEmailSender
{
    public const string HttpClientName = "ResendEmailApi";

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var options = emailOptions.Value;
        if (!options.Enabled)
        {
            throw new InvalidOperationException("Email sending is disabled.");
        }

        if (string.IsNullOrWhiteSpace(options.ResendApiKey) ||
            string.IsNullOrWhiteSpace(options.FromAddress))
        {
            throw new InvalidOperationException("Resend email configuration is incomplete.");
        }

        var from = string.IsNullOrWhiteSpace(options.FromName)
            ? options.FromAddress.Trim()
            : $"{options.FromName.Trim()} <{options.FromAddress.Trim()}>";

        using var request = new HttpRequestMessage(HttpMethod.Post, "emails")
        {
            Content = JsonContent.Create(new ResendSendEmailPayload(
                From: from,
                To: [message.ToEmail.Trim()],
                Subject: message.Subject,
                Html: message.HtmlBody,
                Text: message.TextBody))
        };

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ResendApiKey.Trim());

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogError(
                "Resend email API request failed with HTTP status {StatusCode}.",
                (int)response.StatusCode);

            throw new InvalidOperationException(
                $"Email provider rejected the request with HTTP status {(int)response.StatusCode}.");
        }
    }

    private sealed record ResendSendEmailPayload(
        [property: JsonPropertyName("from")] string From,
        [property: JsonPropertyName("to")] string[] To,
        [property: JsonPropertyName("subject")] string Subject,
        [property: JsonPropertyName("html")] string Html,
        [property: JsonPropertyName("text")] string Text);
}
