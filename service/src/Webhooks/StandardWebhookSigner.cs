using System.Security.Cryptography;
using System.Text;

namespace Intropy.BusinessIncidentService.Webhooks;

/// <summary>
/// Signs a delivery the Standard Webhooks way (https://www.standardwebhooks.com/): HMAC SHA-256 over <c>&lt;id&gt;.&lt;timestamp&gt;.&lt;body&gt;</c>, keyed with the
/// secret's own UTF-8 bytes, sent as <c>v1,&lt;base64&gt;</c>.
/// </summary>
public static class StandardWebhookSigner
{
    public static string Sign(string secret, string id, long timestamp, string body)
    {
        var key = Encoding.UTF8.GetBytes(secret);
        var content = Encoding.UTF8.GetBytes($"{id}.{timestamp}.{body}");
        return "v1," + Convert.ToBase64String(HMACSHA256.HashData(key, content));
    }
}
