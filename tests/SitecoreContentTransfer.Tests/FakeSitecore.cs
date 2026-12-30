using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SitecoreContentTransfer.Tests;

/// <summary>
/// Answers like the Sitecore login service and the Content Transfer and Item Transfer APIs, and records
/// every request. One instance plays both the source and the target environment.
/// </summary>
internal sealed class FakeSitecore : HttpMessageHandler
{
    private const string TransfersPath = "/sitecore/api/content/transfer/v1/transfers";
    private const string ItemsTransferPath = "/sitecore/shell/api/v3/ItemsTransfer";
    private const string BlobName = "content.raif";

    private readonly HashSet<string> _acceptedTokens = [];
    private string? _transferId;

    /// <summary>All requests except those for a token, as "METHOD url".</summary>
    public List<string> Requests { get; } = [];

    public int IssuedTokens { get; private set; }

    public TimeSpan TokenLifetime { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Gives a different answer to a request; return null for the normal answer.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?>? Override { get; set; }

    public static bool IsItemTransferStatus(HttpRequestMessage request) =>
        request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == $"{ItemsTransferPath}/transfers";

    public void AcceptToken(string token) => _acceptedTokens.Add(token);

    public void ExpireTokens() => _acceptedTokens.Clear();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Answer(request));
    }

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/oauth/token")
        {
            return Json(new { access_token = IssueToken(), expires_in = (int)TokenLifetime.TotalSeconds, token_type = "Bearer" });
        }

        Requests.Add($"{request.Method} {request.RequestUri}");

        if (Override?.Invoke(request) is { } answer)
        {
            return answer;
        }

        if (!_acceptedTokens.Contains(request.Headers.Authorization?.Parameter ?? string.Empty))
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("token expired") };
        }

        if (path == "/sitecore/api/authoring/graphql/v1")
        {
            return Json(new { data = new { } });
        }

        if (path == TransfersPath)
        {
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
            _transferId = body.RootElement.GetProperty("TransferId").GetString();
            return Json(new { });
        }

        if (path.EndsWith("/status", StringComparison.Ordinal))
        {
            return _transferId != null && path.Contains(_transferId, StringComparison.Ordinal)
                ? Json(new { State = "Completed", ChunkSetsMetadata = new[] { new { ChunkSetId = Guid.Empty, ChunkCount = 2 } } })
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (path.Contains("/chunks/", StringComparison.Ordinal) && request.Method == HttpMethod.Get)
        {
            var chunk = new HttpResponseMessage { Content = new ByteArrayContent([1, 2, 3]) };
            chunk.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                Parameters = { new NameValueHeaderValue("IsMedia", "true") }
            };
            return chunk;
        }

        if (path.EndsWith("/complete", StringComparison.Ordinal))
        {
            return Json(new { ContentTransferFileName = BlobName });
        }

        if (path.StartsWith($"{ItemsTransferPath}/sources/blobs/", StringComparison.Ordinal))
        {
            return Json(new { BlobState = "Uploaded" });
        }

        if (path == $"{ItemsTransferPath}/transfers")
        {
            return Json(new { Transfers = new[] { new { SourceName = BlobName, TransferState = "Finished" } } });
        }

        // Storing a chunk and starting the import.
        return new HttpResponseMessage(HttpStatusCode.OK);
    }

    private string IssueToken()
    {
        IssuedTokens++;
        var token = CreateJwt(DateTimeOffset.UtcNow + TokenLifetime, IssuedTokens);
        _acceptedTokens.Add(token);
        return token;
    }

    public static string CreateJwt(DateTimeOffset expires, int number = 0)
    {
        var claims = JsonSerializer.SerializeToUtf8Bytes(new { exp = expires.ToUnixTimeSeconds(), number });
        return $"header.{Convert.ToBase64String(claims).TrimEnd('=').Replace('+', '-').Replace('/', '_')}.signature";
    }

    public static HttpResponseMessage Json(object content) =>
        new() { Content = new StringContent(JsonSerializer.Serialize(content), Encoding.UTF8, "application/json") };
}

/// <summary>Collects progress messages at once; <see cref="Progress{T}"/> would deliver them later on another thread.</summary>
internal sealed class ProgressLog : List<string>, IProgress<string>
{
    public void Report(string value) => Add(value);

    public bool Mentions(string text) => this.Any(line => line.Contains(text, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A folder that is removed again after the test.</summary>
internal sealed class TemporaryFolder : IDisposable
{
    public string Path { get; } = System.IO.Directory.CreateTempSubdirectory("sitecore-content-transfer-").FullName;

    public string WriteFile(string name, string content)
    {
        var filePath = System.IO.Path.Combine(Path, name);
        System.IO.File.WriteAllText(filePath, content);
        return filePath;
    }

    public void Dispose() => System.IO.Directory.Delete(Path, recursive: true);
}
