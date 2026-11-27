using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SitecoreContentTransfer.Login;

/// <summary>
/// Interactive user login for SitecoreAI using the OAuth2 Device Authorization Grant (RFC 8628),
/// the same flow used by "dotnet sitecore cloud login" (ported from SitecoreCommander).
///
/// Flow:
/// 1. <see cref="RequestDeviceCodeAsync"/>: get a device code + user code.
/// 2. <see cref="TryOpenBrowser"/>: the user signs in, picks the organization and confirms the code.
/// 3. <see cref="PollForTokenAsync"/>: poll the token endpoint until the browser login completes.
/// 4. <see cref="RefreshAsync"/>: renew the access token later with the refresh token.
/// </summary>
public static class DeviceCodeLogin
{
    public const string DefaultAuthority = "https://auth.sitecorecloud.io";
    public const string DefaultAudience = "https://api.sitecorecloud.io";

    // Sitecore's public SitecoreAI CLI/device client (no client secret involved, same as the Sitecore CLI).
    public const string DefaultClientId = "Chi8EwfFnEejksk3Sed9hlalGiM9B2v7";
    public const string DefaultScope = "openid profile email offline_access";

    private static readonly HttpClient HttpClient = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static async Task<DeviceAuthorizationResponse> RequestDeviceCodeAsync(
        string? authority = null,
        string? clientId = null,
        string? audience = null,
        string? scope = null,
        CancellationToken cancellationToken = default)
    {
        authority = NormalizeAuthority(authority);
        clientId = string.IsNullOrWhiteSpace(clientId) ? DefaultClientId : clientId;
        audience = string.IsNullOrWhiteSpace(audience) ? DefaultAudience : audience;
        scope = string.IsNullOrWhiteSpace(scope) ? DefaultScope : scope;

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{authority}/oauth/device/code")
        {
            Content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("client_id", clientId),
                new KeyValuePair<string, string>("scope", scope),
                new KeyValuePair<string, string>("audience", audience)
            })
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await HttpClient.SendAsync(request, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Failed to start the SitecoreAI device code login. HTTP {(int)response.StatusCode} ({response.ReasonPhrase}): {json}",
                null,
                response.StatusCode);
        }

        return JsonSerializer.Deserialize<DeviceAuthorizationResponse>(json, JsonOptions)
            ?? throw new InvalidOperationException("Empty response while requesting a device code.");
    }

    public static async Task<DeviceTokenResponse> PollForTokenAsync(
        DeviceAuthorizationResponse deviceAuth,
        string? authority = null,
        string? clientId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(deviceAuth);
        authority = NormalizeAuthority(authority);
        clientId = string.IsNullOrWhiteSpace(clientId) ? DefaultClientId : clientId;

        var interval = Math.Max(deviceAuth.Interval, 1);
        var deadline = DateTime.UtcNow.AddSeconds(deviceAuth.ExpiresIn > 0 ? deviceAuth.ExpiresIn : 900);

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromSeconds(interval), cancellationToken);

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{authority}/oauth/token")
            {
                Content = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("grant_type", "urn:ietf:params:oauth:grant-type:device_code"),
                    new KeyValuePair<string, string>("device_code", deviceAuth.DeviceCode),
                    new KeyValuePair<string, string>("client_id", clientId)
                })
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var response = await HttpClient.SendAsync(request, cancellationToken);
            var json = await response.Content.ReadAsStringAsync(cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return JsonSerializer.Deserialize<DeviceTokenResponse>(json, JsonOptions)
                    ?? throw new InvalidOperationException("Empty response while polling for the SitecoreAI access token.");
            }

            DeviceTokenErrorResponse? error = null;
            try
            {
                error = JsonSerializer.Deserialize<DeviceTokenErrorResponse>(json, JsonOptions);
            }
            catch (JsonException)
            {
                // Non-JSON error body; handled by the default branch below.
            }

            switch (error?.Error)
            {
                case "authorization_pending":
                    continue;
                case "slow_down":
                    interval += 5;
                    continue;
                case "access_denied":
                    throw new UnauthorizedAccessException("SitecoreAI login was denied or cancelled by the user.");
                case "expired_token":
                    throw new TimeoutException("The SitecoreAI device code expired before login was completed.");
                default:
                    throw new HttpRequestException(
                        $"SitecoreAI device code login failed: {error?.Error ?? "unknown_error"} - {error?.ErrorDescription ?? json}",
                        null,
                        response.StatusCode);
            }
        }

        throw new TimeoutException("The SitecoreAI device code expired before login was completed.");
    }

    /// <summary>
    /// Exchanges the stored refresh token for a new access token and updates <paramref name="config"/> in place.
    /// </summary>
    public static async Task<EnvironmentConfiguration> RefreshAsync(
        EnvironmentConfiguration config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(config.RefreshToken))
        {
            throw new InvalidOperationException("No refresh token available to renew the SitecoreAI login. Please sign in again.");
        }

        var authority = NormalizeAuthority(config.Authority);
        var clientId = string.IsNullOrWhiteSpace(config.ClientId) ? DefaultClientId : config.ClientId;

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{authority}/oauth/token")
        {
            Content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("grant_type", "refresh_token"),
                new KeyValuePair<string, string>("client_id", clientId),
                new KeyValuePair<string, string>("refresh_token", config.RefreshToken)
            })
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await HttpClient.SendAsync(request, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Failed to refresh SitecoreAI access token. HTTP {(int)response.StatusCode} ({response.ReasonPhrase}): {json}",
                null,
                response.StatusCode);
        }

        var token = JsonSerializer.Deserialize<DeviceTokenResponse>(json, JsonOptions)
            ?? throw new InvalidOperationException("Empty response while refreshing the SitecoreAI access token.");

        config.AccessToken = token.AccessToken;
        // Not every refresh response rotates the refresh token; keep the previous one if absent.
        if (!string.IsNullOrWhiteSpace(token.RefreshToken))
        {
            config.RefreshToken = token.RefreshToken;
        }
        config.ExpiresIn = token.ExpiresIn;
        config.LastUpdated = DateTime.UtcNow;

        return config;
    }

    public static bool TryOpenBrowser(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizeAuthority(string? authority) =>
        (string.IsNullOrWhiteSpace(authority) ? DefaultAuthority : authority).TrimEnd('/');
}
