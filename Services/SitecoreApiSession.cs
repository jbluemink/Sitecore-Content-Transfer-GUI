using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using SitecoreContentTransfer.Login;
using SitecoreContentTransfer.Models;

namespace SitecoreContentTransfer.Services;

/// <summary>
/// The connection to one side (source or target) of a running transfer. A large transfer can take longer
/// than an access token is valid, so every request goes through <see cref="SendAsync"/>, which gets a new
/// token when the current one is about to expire or is rejected.
/// </summary>
internal sealed class SitecoreApiSession
{
    private static readonly TimeSpan RenewBeforeExpiry = TimeSpan.FromMinutes(1);

    private readonly string _side;
    private readonly ConnectionConfig _config;
    private readonly TokenService _tokenService;
    private readonly HttpClient _httpClient;
    private readonly IProgress<string>? _progress;
    private DateTime? _renewAtUtc;

    /// <param name="side">"source" or "target", used in messages to the user.</param>
    public SitecoreApiSession(
        string side,
        ConnectionConfig config,
        TokenService tokenService,
        HttpClient httpClient,
        IProgress<string>? progress)
    {
        _side = side;
        _config = config;
        _tokenService = tokenService;
        _httpClient = httpClient;
        _progress = progress;
    }

    public string AccessToken { get; private set; } = string.Empty;

    /// <summary>Scheme and host, without a trailing slash.</summary>
    public string BaseUrl { get; private set; } = string.Empty;

    private string LoginHint => _config.Type switch
    {
        ConnectionType.CliUserJson =>
            "The login in user.json has expired: run 'dotnet sitecore cloud login' and start the transfer again.",
        ConnectionType.Interactive =>
            "Sign in with the browser again and restart the transfer.",
        _ =>
            "Check whether the client ID and secret still have access to this environment."
    };

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        _progress?.Report($"Getting {_side} access token...");
        if (!await RenewTokenAsync(cancellationToken))
        {
            throw new InvalidOperationException($"Failed to get {_side} access token.");
        }

        var hostname = string.IsNullOrWhiteSpace(_config.Hostname)
            ? JwtTokenHelper.GetInstanceUrlFromJwt(AccessToken)
            : _config.Hostname;
        BaseUrl = hostname.TrimEnd('/');
    }

    /// <param name="createContent">Creates the request body; called again when the request is repeated with a new token.</param>
    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        Func<HttpContent>? createContent,
        CancellationToken cancellationToken)
    {
        if (_renewAtUtc <= DateTime.UtcNow)
        {
            try
            {
                await RenewTokenAsync(cancellationToken, announce: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Not a problem yet: the current token may still be accepted, and otherwise the 401 below decides.
            }
        }

        var response = await SendOnceAsync(method, path, createContent, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized && await RenewTokenAsync(cancellationToken, announce: true))
        {
            response.Dispose();
            response = await SendOnceAsync(method, path, createContent, cancellationToken);
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            _progress?.Report($"The {_side} environment rejects the access token. {LoginHint}");
        }

        return response;
    }

    private async Task<HttpResponseMessage> SendOnceAsync(
        HttpMethod method,
        string path,
        Func<HttpContent>? createContent,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, BaseUrl + path)
        {
            Content = createContent?.Invoke()
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
        return await _httpClient.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Returns false when there is no other token than the current one, for example because the Sitecore CLI
    /// login in user.json has not been renewed.
    /// </summary>
    private async Task<bool> RenewTokenAsync(CancellationToken cancellationToken, bool announce = false)
    {
        var token = await _tokenService.GetTokenFromConnectionConfigAsync(_config, cancellationToken);
        if (string.IsNullOrWhiteSpace(token) || token == AccessToken)
        {
            return false;
        }

        AccessToken = token;

        // A new token that already looks expired means that the clock of this computer is wrong. Asking for
        // another one before every request would not help then, so only a 401 leads to a new token.
        var renewAtUtc = JwtTokenHelper.GetExpiresAtUtc(token) - RenewBeforeExpiry;
        _renewAtUtc = renewAtUtc > DateTime.UtcNow ? renewAtUtc : null;

        if (announce)
        {
            _progress?.Report($"Renewed the {_side} access token.");
        }

        return true;
    }
}
