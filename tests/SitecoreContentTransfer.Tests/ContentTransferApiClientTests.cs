using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using SitecoreContentTransfer.Models;
using SitecoreContentTransfer.Services;
using Xunit;

namespace SitecoreContentTransfer.Tests;

public sealed class ContentTransferApiClientTests : IDisposable
{
    private readonly FakeSitecore _sitecore = new();
    private readonly TemporaryFolder _folder = new();
    private readonly ProgressLog _log = [];

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task Copies_the_chunks_and_imports_them_in_the_target()
    {
        var result = await TransferAsync();

        Assert.True(result.Success, result.ErrorMessage);
        const string chunkSet = "chunksets/00000000-0000-0000-0000-000000000000";
        Assert.Equal(
            [
                "POST https://source.example/sitecore/api/content/transfer/v1/transfers",
                "GET https://source.example/sitecore/api/content/transfer/v1/transfers/ID/status",
                $"GET https://source.example/sitecore/api/content/transfer/v1/transfers/ID/{chunkSet}/chunks/0",
                $"PUT https://target.example/sitecore/api/content/transfer/v1/transfers/ID/{chunkSet}/chunks/0?isMedia=true",
                $"GET https://source.example/sitecore/api/content/transfer/v1/transfers/ID/{chunkSet}/chunks/1",
                $"PUT https://target.example/sitecore/api/content/transfer/v1/transfers/ID/{chunkSet}/chunks/1?isMedia=true",
                $"POST https://target.example/sitecore/api/content/transfer/v1/transfers/ID/{chunkSet}/complete",
                "GET https://target.example/sitecore/shell/api/v3/ItemsTransfer/sources/blobs/content.raif",
                "POST https://target.example/sitecore/shell/api/v3/ItemsTransfer/transfers/databases/master/sources?blobName=content.raif",
                "GET https://target.example/sitecore/shell/api/v3/ItemsTransfer/transfers?page=1&pageSize=50"
            ],
            _sitecore.Requests.Select(request => request.Replace(result.TransferId!, "ID")));
        Assert.Equal(2, _sitecore.IssuedTokens);
    }

    [Fact]
    public async Task Gets_a_new_token_when_it_is_rejected_during_the_transfer()
    {
        var expired = false;
        _sitecore.Override = request =>
        {
            if (!expired && FakeSitecore.IsItemTransferStatus(request))
            {
                expired = true;
                _sitecore.ExpireTokens();
            }

            return null;
        };

        var result = await TransferAsync();

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(3, _sitecore.IssuedTokens);
        Assert.True(_log.Mentions("Renewed the target access token"));
    }

    [Fact]
    public async Task Gets_a_new_token_just_before_it_expires()
    {
        // Tokens are renewed one minute before they expire, so here within a second. The fake server
        // accepts every token it issued: these renewals are not caused by a rejected request.
        _sitecore.TokenLifetime = TimeSpan.FromSeconds(61);

        var result = await TransferAsync(delay: TimeSpan.FromSeconds(1.1));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(_log.Mentions("Renewed the source access token"));
        Assert.True(_log.Mentions("Renewed the target access token"));
    }

    [Fact]
    public async Task Does_not_keep_asking_for_tokens_when_the_local_clock_is_wrong()
    {
        _sitecore.TokenLifetime = TimeSpan.FromHours(-1);

        var result = await TransferAsync();

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, _sitecore.IssuedTokens);
    }

    [Fact]
    public async Task Stops_when_the_cli_login_expired_and_was_not_renewed()
    {
        var config = CreateConfig();
        config.Target = CreateCliConnection("cli-token");
        _sitecore.AcceptToken("cli-token");
        _sitecore.Override = request =>
            FakeSitecore.IsItemTransferStatus(request) ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : null;

        var result = await TransferAsync(config);

        Assert.False(result.Success);
        Assert.Contains("401", result.ErrorMessage);
        Assert.True(_log.Mentions("dotnet sitecore cloud login"));
        Assert.Equal(1, ItemTransferStatusRequests);
    }

    [Fact]
    public async Task Continues_when_the_cli_login_was_renewed_in_the_meantime()
    {
        var config = CreateConfig();
        config.Target = CreateCliConnection("old-token");
        _sitecore.AcceptToken("old-token");
        _sitecore.Override = request =>
        {
            if (FakeSitecore.IsItemTransferStatus(request) && request.Headers.Authorization!.Parameter == "old-token")
            {
                CreateCliConnection("new-token");
                _sitecore.AcceptToken("new-token");
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            return null;
        };

        var result = await TransferAsync(config);

        Assert.True(result.Success, result.ErrorMessage);
    }

    [Fact]
    public async Task Survives_temporary_failures_while_waiting()
    {
        _sitecore.Override = request => !FakeSitecore.IsItemTransferStatus(request) ? null : ItemTransferStatusRequests switch
        {
            1 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            2 => throw new HttpRequestException("No connection"),
            3 => new HttpResponseMessage { Content = new StringContent("<html>Maintenance</html>") },
            4 => throw new TaskCanceledException("Timeout", new TimeoutException()),
            _ => null
        };

        var result = await TransferAsync();

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(5, ItemTransferStatusRequests);
    }

    [Fact]
    public async Task Gives_up_after_half_an_hour_without_a_valid_answer()
    {
        _sitecore.Override = request =>
            FakeSitecore.IsItemTransferStatus(request) ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;

        var result = await TransferAsync();

        Assert.False(result.Success);
        Assert.Contains("no valid answer for 30 minutes", result.ErrorMessage);
        Assert.Contains("503", result.ErrorMessage);
        Assert.Equal(30 * 60 / 5, ItemTransferStatusRequests);
        Assert.Equal(29, _log.Count(line => line.Contains("still trying", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Keeps_waiting_for_a_long_import_and_tells_so()
    {
        _sitecore.Override = request => FakeSitecore.IsItemTransferStatus(request) && ItemTransferStatusRequests < 5000
            ? FakeSitecore.Json(new { Transfers = Array.Empty<object>() })
            : null;

        var result = await TransferAsync();

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(_log.Mentions("Still waiting"));
    }

    private int ItemTransferStatusRequests => _sitecore.Requests.Count(
        request => request.EndsWith("/ItemsTransfer/transfers?page=1&pageSize=50", StringComparison.Ordinal));

    private Task<TransferResult> TransferAsync(TransferConfig? config = null, TimeSpan delay = default)
    {
        var httpClient = new HttpClient(_sitecore);
        var client = new ContentTransferApiClient(new TokenService(httpClient), httpClient, delay: (_, _) => Task.Delay(delay));
        return client.StartTransferAsync(config ?? CreateConfig(), _log);
    }

    private static TransferConfig CreateConfig() => new()
    {
        Source = new ConnectionConfig { ClientId = "id", ClientSecret = "secret", Hostname = "https://source.example/" },
        Target = new ConnectionConfig { ClientId = "id", ClientSecret = "secret", Hostname = "https://target.example" },
        Items = [new TransferItemPath { Path = "/sitecore/content/Home" }]
    };

    private ConnectionConfig CreateCliConnection(string token) => new()
    {
        Type = ConnectionType.CliUserJson,
        Hostname = "https://target.example",
        SelectedEndpoint = "dev",
        UserJsonPath = _folder.WriteFile(
            "user.json",
            $$"""{ "endpoints": { "dev": { "host": "https://target.example", "accessToken": "{{token}}" } } }""")
    };
}
