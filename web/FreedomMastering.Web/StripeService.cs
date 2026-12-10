using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FreedomMastering.Web;

public static class StripeService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static async Task<(string SessionId, string CheckoutUrl)> CreateSubscriptionCheckoutAsync(
        string stripeSecretKey,
        string priceId,
        string planLabel,
        string customerEmail,
        string successUrl,
        string cancelUrl)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("mode", "subscription"),
            new("line_items[0][price]", priceId),
            new("line_items[0][quantity]", "1"),
            new("success_url", successUrl),
            new("cancel_url", cancelUrl),
            new("metadata[plan]", planLabel),
            new("metadata[max_devices]", "2"),
            new("subscription_data[metadata][plan]", planLabel),
        };

        if (!string.IsNullOrWhiteSpace(customerEmail))
            form.Add(new("customer_email", customerEmail.Trim()));

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.stripe.com/v1/checkout/sessions")
        {
            Content = new FormUrlEncodedContent(form),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", stripeSecretKey);

        using var res = await Http.SendAsync(req);
        var body = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException($"Stripe error ({(int)res.StatusCode}): {body}");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        return (root.GetProperty("id").GetString()!, root.GetProperty("url").GetString()!);
    }

    public static bool VerifyWebhookSignature(string payload, string? stripeSignatureHeader, string webhookSecret)
    {
        if (string.IsNullOrWhiteSpace(stripeSignatureHeader) || string.IsNullOrWhiteSpace(webhookSecret))
            return false;

        string? timestamp = null;
        var signatures = new List<string>();
        foreach (var part in stripeSignatureHeader.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            if (kv[0] == "t") timestamp = kv[1];
            else if (kv[0] == "v1") signatures.Add(kv[1]);
        }
        if (timestamp is null || signatures.Count == 0) return false;

        var signedPayload = $"{timestamp}.{payload}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(webhookSecret));
        var computed = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(signedPayload))).ToLowerInvariant();
        var computedBytes = Encoding.UTF8.GetBytes(computed);

        foreach (var sig in signatures)
        {
            var sigBytes = Encoding.UTF8.GetBytes(sig.ToLowerInvariant());
            if (sigBytes.Length == computedBytes.Length &&
                CryptographicOperations.FixedTimeEquals(sigBytes, computedBytes))
                return true;
        }
        return false;
    }
}
