using System.Net;
using System.Text;
using Intropy.BusinessIncidentService.Configuration;
using Microsoft.Extensions.Options;

namespace Intropy.BusinessIncidentService.Webhooks;

public enum DeliveryOutcome
{
    /// <summary>The subscriber kept it (2xx; Pharos also answers 204 for one it had already kept).</summary>
    Delivered,

    /// <summary>Refused for good (400: malformed, 401: signature or clock). Never retried.</summary>
    Rejected,

    /// <summary>Down, unreachable or any other answer: tried again later with the same webhook-id.</summary>
    Retry
}

public sealed record DeliveryResult(DeliveryOutcome Outcome, string? Error = null);

public class WebhookSender(HttpClient http, IOptions<SubscriberOptions> options, TimeProvider time)
{
    public const string HttpClientName = "webhook";

    /// <param name="webhookId">The same on every attempt of one delivery, so the subscriber can keep it once.</param>
    public async Task<DeliveryResult> Send(string webhookId, string body, CancellationToken ct = default)
    {
        var config = options.Value.Webhook;
        if (!options.Value.UsesWebhook || string.IsNullOrEmpty(config.Url) || string.IsNullOrEmpty(config.Secret))
            return new DeliveryResult(DeliveryOutcome.Retry, "The webhook is not configured");

        var timestamp = time.GetUtcNow().ToUnixTimeSeconds();
        using var request = new HttpRequestMessage(HttpMethod.Post, config.Url);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Add("webhook-id", webhookId);
        request.Headers.Add("webhook-timestamp", timestamp.ToString());
        request.Headers.Add("webhook-signature", StandardWebhookSigner.Sign(config.Secret, webhookId, timestamp, body));

        try
        {
            using var response = await http.SendAsync(request, ct);
            return Classify(response.StatusCode, await ReadError(response, ct));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Unreachable, reset, timed out: whatever it was, one delivery's failure is tried
            // again later and never stops the others.
            return new DeliveryResult(DeliveryOutcome.Retry, ex.Message);
        }
    }

    public static DeliveryResult Classify(HttpStatusCode status, string? error = null)
    {
        var code = (int)status;
        if (code is >= 200 and < 300)
            return new DeliveryResult(DeliveryOutcome.Delivered);

        var message = $"{code} {status}" + (string.IsNullOrWhiteSpace(error) ? "" : $": {error}");
        return status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
            ? new DeliveryResult(DeliveryOutcome.Rejected, message)
            : new DeliveryResult(DeliveryOutcome.Retry, message);
    }

    /// <summary>How long to wait before attempt <paramref name="attempts"/> + 1: 30 s doubling, at most an hour.</summary>
    public static TimeSpan Backoff(int attempts)
    {
        var seconds = 30 * Math.Pow(2, Math.Max(0, attempts - 1));
        return TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.FromHours(1).TotalSeconds));
    }

    private static async Task<string?> ReadError(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return null;
        var text = await response.Content.ReadAsStringAsync(ct);
        return text.Length > 500 ? text[..500] : text.Trim();
    }
}
