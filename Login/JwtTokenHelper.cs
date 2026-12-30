using System;
using System.Text.Json;

namespace SitecoreContentTransfer.Login;

public static class JwtTokenHelper
{
    public static string? GetTenantNameFromJwt(string jwtToken)
    {
        return ReadPayload(jwtToken) is { } payload
            && payload.TryGetProperty("https://auth.sitecorecloud.io/claims/tenant_name", out var tenantName)
            && tenantName.ValueKind == JsonValueKind.String
                ? tenantName.GetString()
                : null;
    }

    public static string GetInstanceUrlFromJwt(string accessToken)
    {
        string? tenant = GetTenantNameFromJwt(accessToken);
        return $"https://xmc-{tenant ?? string.Empty}.sitecorecloud.io/";
    }

    /// <summary>Returns when the token expires, or null when the token does not tell.</summary>
    public static DateTime? GetExpiresAtUtc(string jwtToken)
    {
        return ReadPayload(jwtToken) is { } payload
            && payload.TryGetProperty("exp", out var expires)
            && expires.ValueKind == JsonValueKind.Number
            && expires.TryGetInt64(out var unixSeconds)
            && unixSeconds > 0
            && unixSeconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
                ? DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime
                : null;
    }

    /// <summary>Returns the claims of the token, or null when it is not a readable JWT.</summary>
    private static JsonElement? ReadPayload(string jwtToken)
    {
        if (string.IsNullOrWhiteSpace(jwtToken))
            return null;

        var parts = jwtToken.Split('.');
        if (parts.Length < 2)
            return null;

        // JWT payload is second part, base64url encoded
        string payload = parts[1];
        // Base64url to base64
        payload = payload.Replace('-', '+').Replace('_', '/');
        switch (payload.Length % 4)
        {
            case 2: payload += "=="; break;
            case 3: payload += "="; break;
        }

        try
        {
            using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch
        {
            // error while decoding
            return null;
        }
    }
}
