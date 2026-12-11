using System.Net;
using Intropy.BusinessIncidentService.Configuration;
using Intropy.BusinessIncidentService.Webhooks;
using Microsoft.Extensions.Options;

namespace Intropy.BusinessIncidentService.Test.Webhooks;

public class WebhookSenderTests
{
    private const string Secret = "local-development-business-incidents";
    private const string Body = """{"type":"triggered"}""";
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1700000000);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Receiver(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Request = request;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return answer(request);
        }
    }

    private static WebhookSender Sender(HttpMessageHandler handler,
        string? url = "https://pharos.example/webhooks/business-incidents",
        string type = SubscriberTypes.Webhook) =>
        new(new HttpClient(handler),
            Options.Create(new SubscriberOptions { Type = type, Webhook = new WebhookOptions { Url = url, Secret = Secret } }),
            new FixedTime(Now));

    [Fact]
    public async Task Send_PostsTheBodySignedWithStandardWebhookHeaders()
    {
        var receiver = new Receiver(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        var result = await Sender(receiver).Send("delivery-1", Body);

        Assert.Equal(DeliveryOutcome.Delivered, result.Outcome);
        var request = receiver.Request!;
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://pharos.example/webhooks/business-incidents", request.RequestUri!.ToString());
        Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
        Assert.Equal(Body, receiver.Body);
        Assert.Equal("delivery-1", request.Headers.GetValues("webhook-id").Single());
        Assert.Equal("1700000000", request.Headers.GetValues("webhook-timestamp").Single());
        Assert.Equal(StandardWebhookSigner.Sign(Secret, "delivery-1", 1700000000, Body),
            request.Headers.GetValues("webhook-signature").Single());
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, DeliveryOutcome.Delivered)]
    [InlineData(HttpStatusCode.OK, DeliveryOutcome.Delivered)]
    [InlineData(HttpStatusCode.BadRequest, DeliveryOutcome.Rejected)]
    [InlineData(HttpStatusCode.Unauthorized, DeliveryOutcome.Rejected)]
    [InlineData(HttpStatusCode.NotFound, DeliveryOutcome.Retry)]
    [InlineData(HttpStatusCode.TooManyRequests, DeliveryOutcome.Retry)]
    [InlineData(HttpStatusCode.InternalServerError, DeliveryOutcome.Retry)]
    [InlineData(HttpStatusCode.ServiceUnavailable, DeliveryOutcome.Retry)]
    public async Task Send_FollowsWhatTheSubscriberAnswers(HttpStatusCode status, DeliveryOutcome expected)
    {
        var receiver = new Receiver(_ => new HttpResponseMessage(status) { Content = new StringContent("why") });

        var result = await Sender(receiver).Send("delivery-1", Body);

        Assert.Equal(expected, result.Outcome);
        if (expected != DeliveryOutcome.Delivered)
            Assert.Contains("why", result.Error);
    }

    [Fact]
    public async Task Send_SubscriberUnreachable_IsTriedAgain()
    {
        var receiver = new Receiver(_ => throw new HttpRequestException("connection refused"));

        var result = await Sender(receiver).Send("delivery-1", Body);

        Assert.Equal(DeliveryOutcome.Retry, result.Outcome);
    }

    [Fact]
    public async Task Send_ConnectionFailsAnyOtherWay_IsTriedAgain()
    {
        var receiver = new Receiver(_ => throw new System.Net.Sockets.SocketException(22));

        var result = await Sender(receiver).Send("delivery-1", Body);

        Assert.Equal(DeliveryOutcome.Retry, result.Outcome);
    }

    [Fact]
    public async Task Send_SubscriberIsTheNotificationQueue_SendsNothing()
    {
        var receiver = new Receiver(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        var result = await Sender(receiver, type: SubscriberTypes.Notifications).Send("delivery-1", Body);

        Assert.Equal(DeliveryOutcome.Retry, result.Outcome);
        Assert.Null(receiver.Request);
    }

    [Fact]
    public async Task Send_NotConfigured_SendsNothing()
    {
        var receiver = new Receiver(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        var result = await Sender(receiver, url: null).Send("delivery-1", Body);

        Assert.Equal(DeliveryOutcome.Retry, result.Outcome);
        Assert.Null(receiver.Request);
    }

    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 60)]
    [InlineData(3, 120)]
    [InlineData(8, 3600)]
    [InlineData(9, 3600)]
    public void Backoff_DoublesFrom30SecondsUpToAnHour(int attempts, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), WebhookSender.Backoff(attempts));
    }
}
