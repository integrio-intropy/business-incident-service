using Intropy.BusinessIncidentService.Webhooks;

namespace Intropy.BusinessIncidentService.Test.Webhooks;

public class StandardWebhookSignerTests
{
    [Fact]
    public void Sign_MatchesHmacOverIdTimestampAndBody()
    {
        // printf '%s.%s.%s' msg_1 1700000000 '{"a":1}' \
        //   | openssl dgst -sha256 -hmac local-development-business-incidents -binary | base64
        var signature = StandardWebhookSigner.Sign(
            "local-development-business-incidents", "msg_1", 1700000000, """{"a":1}""");

        Assert.Equal("v1,ahl9ykIwoxZvuh0muj4xobfWz2baT2N2SPKhfDkQkO4=", signature);
    }
}
