using System.Net;
using System.Text;
using Intropy.BusinessIncidentService.Configuration;
using Intropy.BusinessIncidentService.Outbox;
using Microsoft.Extensions.Options;

namespace Intropy.BusinessIncidentService.Webhooks;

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
        // Only a body the subscriber can't read is given up at once: sending it again won't change
        // it. A 401 is the URL, the secret or the clock, which can be put right (a secret being
        // set up or rotated), so it is tried again like any other failure.
        return status is HttpStatusCode.BadRequest
            ? new DeliveryResult(DeliveryOutcome.Rejected, message)
            : new DeliveryResult(DeliveryOutcome.Retry, message);
    }

    private static async Task<string?> ReadError(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return null;
        var text = await response.Content.ReadAsStringAsync(ct);
        return text.Length > 500 ? text[..500] : text.Trim();
    }
}
