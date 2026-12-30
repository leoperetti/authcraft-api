using System.Security.Cryptography;
using System.Text;

namespace Infrastructure.Payments;

public static class MercadoPagoWebhookSignature
{
    public static string Diagnose(
        string secret, string resourceId, string requestId, string signatureHeader,
        TimeSpan? maximumAge = null, DateTimeOffset? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(secret)) return "missing_secret";
        if (string.IsNullOrWhiteSpace(resourceId)) return "missing_resource_id";
        if (string.IsNullOrWhiteSpace(requestId)) return "missing_request_id";
        if (string.IsNullOrWhiteSpace(signatureHeader)) return "missing_signature_header";

        if (!TryParse(signatureHeader, out var parts)) return "invalid_signature_header";
        if (!parts.TryGetValue("ts", out var timestamp) ||
            !parts.TryGetValue("v1", out var signature) ||
            !long.TryParse(timestamp, out var unixTimestamp))
        {
            return "missing_timestamp_or_v1";
        }

        if (maximumAge.HasValue)
        {
            DateTimeOffset signedAt;
            try
            {
                signedAt = DateTimeOffset.FromUnixTimeSeconds(unixTimestamp);
            }
            catch (ArgumentOutOfRangeException)
            {
                return "invalid_timestamp";
            }
            var age = (utcNow ?? DateTimeOffset.UtcNow) - signedAt;
            if (age > maximumAge || age < -maximumAge)
            {
                return "expired_timestamp";
            }
        }

        var expected = Compute(secret, resourceId, requestId, timestamp);
        var expectedWithoutRequestId = Compute(secret, resourceId, null, timestamp);
        return Matches(expected, signature) || Matches(expectedWithoutRequestId, signature)
            ? "valid"
            : "signature_mismatch";
    }

    public static bool Verify(
        string secret, string resourceId, string requestId, string signatureHeader,
        TimeSpan? maximumAge = null, DateTimeOffset? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(secret) ||
            string.IsNullOrWhiteSpace(resourceId) ||
            string.IsNullOrWhiteSpace(requestId) ||
            string.IsNullOrWhiteSpace(signatureHeader))
        {
            return false;
        }

        if (!TryParse(signatureHeader, out var parts)) return false;
        if (!parts.TryGetValue("ts", out var timestamp) ||
            !parts.TryGetValue("v1", out var signature) ||
            !long.TryParse(timestamp, out var unixTimestamp))
        {
            return false;
        }

        if (maximumAge.HasValue)
        {
            DateTimeOffset signedAt;
            try
            {
                signedAt = DateTimeOffset.FromUnixTimeSeconds(unixTimestamp);
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
            var age = (utcNow ?? DateTimeOffset.UtcNow) - signedAt;
            if (age > maximumAge || age < -maximumAge)
            {
                return false;
            }
        }

        var expected = Compute(secret, resourceId, requestId, timestamp);
        var expectedWithoutRequestId = Compute(secret, resourceId, null, timestamp);
        return Matches(expected, signature) || Matches(expectedWithoutRequestId, signature);
    }

    public static string Compute(
        string secret, string resourceId, string? requestId, string timestamp)
    {
        var manifest = requestId is null or ""
            ? $"id:{resourceId.ToLowerInvariant()};ts:{timestamp};"
            : $"id:{resourceId.ToLowerInvariant()};request-id:{requestId};ts:{timestamp};";
        var bytes = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(manifest));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static bool Matches(string expected, string signature)
        => CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(signature.ToLowerInvariant()));

    private static bool TryParse(
        string signatureHeader, out Dictionary<string, string> parts)
    {
        try
        {
            parts = signatureHeader
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(item => item.Split('=', 2, StringSplitOptions.TrimEntries))
                .Where(item => item.Length == 2)
                .GroupBy(item => item[0], StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() == 1)
                .Select(group => group.Single())
                .ToDictionary(item => item[0], item => item[1], StringComparer.OrdinalIgnoreCase);
            return true;
        }
        catch (ArgumentException)
        {
            parts = [];
            return false;
        }
    }
}
