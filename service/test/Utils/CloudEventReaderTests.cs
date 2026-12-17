using System.Text;
using Intropy.BusinessIncidentService.Utils;
using Microsoft.AspNetCore.Http;

namespace Intropy.BusinessIncidentService.Test.Utils;

public class CloudEventReaderTests
{
    private static HttpRequest Request(string body)
    {
        var context = new DefaultHttpContext();
        context.Request.ContentType = "application/cloudevents+json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        return context.Request;
    }

    private const string Event = """
        {
          "specversion": "1.0",
          "type": "io.intropy.business_incident.triggered",
          "source": "urn:entrovia:message-broker",
          "subject": "order-processing",
          "id": "order-1",
          "time": "2026-11-22T14:05:00Z",
          "datacontenttype": "application/json",
          "batchid": "run-7",
          "data": { "description": "Order 88231 was rejected" }
        }
        """;

    [Fact]
    public async Task Read_KeepsTheProducersBatchId()
    {
        var (cloudEvent, error) = await CloudEventReader.Read(Request(Event));

        Assert.Null(error);
        Assert.Equal("run-7", CloudEventReader.BatchId(cloudEvent!));
        Assert.Equal("order-1", cloudEvent!.Id);
    }

    [Fact]
    public async Task Read_NoBatchId_IsNull()
    {
        var (cloudEvent, _) = await CloudEventReader.Read(Request(Event.Replace("\"batchid\": \"run-7\",", "")));

        Assert.Null(CloudEventReader.BatchId(cloudEvent!));
    }

    [Fact]
    public async Task Read_NotACloudEvent_SaysWhy()
    {
        var (cloudEvent, error) = await CloudEventReader.Read(Request("""{"hello": "world"}"""));

        Assert.Null(cloudEvent);
        Assert.NotNull(error);
    }
}
