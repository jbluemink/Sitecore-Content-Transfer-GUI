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
using SitecoreContentTransfer.Models;

namespace SitecoreContentTransfer.Services;

public class ContentTransferApiClient
{
    private const string TransfersPath = "/sitecore/api/content/transfer/v1/transfers";
    private const string ItemsTransferPath = "/sitecore/shell/api/v3/ItemsTransfer";

    private static readonly TimeSpan PollTransferStatusInterval = TimeSpan.FromSeconds(10);
    private const int PollTransferStatusMaxAttempts = 180;
    private static readonly TimeSpan PollBlobStateInterval = TimeSpan.FromSeconds(5);
    private const int PollBlobStateMaxAttempts = 360;
    private static readonly TimeSpan PollItemTransferInterval = TimeSpan.FromSeconds(5);
    private const int PollItemTransferMaxAttempts = 36000;

    // How long status requests may keep failing, without a single valid answer, before the transfer is given up.
    private static readonly TimeSpan MaxPollFailureTime = TimeSpan.FromMinutes(30);

    private readonly HttpClient _httpClient;
    private readonly TokenService _tokenService;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <param name="httpClient">Replaces the default client in tests.</param>
    /// <param name="delay">Replaces the waiting time between status requests in tests.</param>
    public ContentTransferApiClient(
        TokenService tokenService,
        HttpClient? httpClient = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _tokenService = tokenService;
        _httpClient = httpClient ?? new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(30)
        };
        _delay = delay ?? Task.Delay;
    }

    public async Task<TransferResult> StartTransferAsync(
        TransferConfig config,
        IProgress<string>? progress = null,
        bool enableDebugLogging = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        try
        {
            var source = new SitecoreApiSession("source", config.Source, _tokenService, _httpClient, progress);
            await source.ConnectAsync(cancellationToken);

            var target = new SitecoreApiSession("target", config.Target, _tokenService, _httpClient, progress);
            await target.ConnectAsync(cancellationToken);

            progress?.Report($"Source: {source.BaseUrl}");
            progress?.Report($"Target: {target.BaseUrl}");

            var transferId = Guid.NewGuid().ToString("D");

            // Build transfer request for Sitecore Content Transfer API
            var transferRequest = new
            {
                Configuration = new
                {
                    Database = config.Database,
                    DataTrees = config.Items.Select(item => new
                    {
                        ItemPath = item.Path,
                        Scope = item.Mode.ToString(),
                        MergeStrategy = config.MergeStrategy.ToString()
                    }).ToArray()
                },
                TransferId = transferId
            };
            var transferRequestJson = JsonSerializer.Serialize(transferRequest);

            progress?.Report("Starting content transfer...");

            if (enableDebugLogging)
            {
                progress?.Report($"[DEBUG] Transfer endpoint: {source.BaseUrl}{TransfersPath}");
                progress?.Report($"[DEBUG] Source token: {MaskToken(source.AccessToken)}");
                progress?.Report($"[DEBUG] Target token: {MaskToken(target.AccessToken)}");
                progress?.Report($"[DEBUG] Request payload: {transferRequestJson}");
            }

            // POST to content transfer API
            using var response = await source.SendAsync(
                HttpMethod.Post,
                TransfersPath,
                () => new StringContent(transferRequestJson, Encoding.UTF8, "application/json"),
                cancellationToken);
            var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                progress?.Report($"Transfer failed: {response.StatusCode}");

                if (enableDebugLogging)
                {
                    var authHeader = response.Headers.WwwAuthenticate.FirstOrDefault()?.ToString() ?? "<none>";
                    progress?.Report($"[DEBUG] Response reason: {response.ReasonPhrase}");
                    progress?.Report($"[DEBUG] WWW-Authenticate: {authHeader}");
                    progress?.Report($"[DEBUG] Response body: {SafeSnippet(responseContent)}");
                }

                return new TransferResult
                {
                    Success = false,
                    ErrorMessage = $"Transfer request failed: {response.StatusCode} - {responseContent}"
                };
            }

            progress?.Report($"Transfer response: {responseContent}");
            progress?.Report($"Transfer started with ID: {transferId}");

            var finalStatus = await WaitForTransferStatusAsync(
                source,
                transferId,
                progress,
                enableDebugLogging,
                cancellationToken);

            if (!string.Equals(finalStatus.State, "Completed", StringComparison.OrdinalIgnoreCase))
            {
                return new TransferResult
                {
                    Success = false,
                    TransferId = transferId,
                    ErrorMessage = $"Transfer failed: {finalStatus.Message ?? finalStatus.State}"
                };
            }

            if (finalStatus.ChunkSetsMetadata.Count == 0)
            {
                return new TransferResult
                {
                    Success = false,
                    TransferId = transferId,
                    ErrorMessage = "Transfer completed without chunk metadata."
                };
            }

            var importedSources = new List<string>();
            foreach (var chunkSet in finalStatus.ChunkSetsMetadata)
            {
                progress?.Report($"Processing chunk set {chunkSet.ChunkSetId} ({chunkSet.ChunkCount} chunk(s))...");

                for (var chunkId = 0; chunkId < chunkSet.ChunkCount; chunkId++)
                {
                    var chunk = await GetChunkAsync(
                        source,
                        transferId,
                        chunkSet.ChunkSetId,
                        chunkId,
                        cancellationToken);

                    await SaveChunkAsync(
                        target,
                        transferId,
                        chunkSet.ChunkSetId,
                        chunkId,
                        chunk,
                        cancellationToken);
                }

                var completion = await CompleteChunkSetAsync(
                    target,
                    transferId,
                    chunkSet.ChunkSetId,
                    cancellationToken);

                if (string.IsNullOrWhiteSpace(completion.ContentTransferFileName))
                {
                    return new TransferResult
                    {
                        Success = false,
                        TransferId = transferId,
                        ErrorMessage = $"Chunk set '{chunkSet.ChunkSetId}' completed without ContentTransferFileName."
                    };
                }

                importedSources.Add(completion.ContentTransferFileName);
            }

            foreach (var sourceName in importedSources)
            {
                progress?.Report($"Waiting for destination blob source '{sourceName}'...");
                await WaitForBlobUploadedAsync(target, sourceName, progress, enableDebugLogging, cancellationToken);

                progress?.Report($"Starting destination item transfer for '{sourceName}'...");
                var startedSourceName = await StartDestinationItemTransferAsync(
                    target,
                    config.Database,
                    sourceName,
                    cancellationToken);

                progress?.Report($"Waiting for destination item transfer completion for '{startedSourceName}'...");
                await WaitForItemTransferFinishedAsync(
                    target,
                    startedSourceName,
                    progress,
                    enableDebugLogging,
                    cancellationToken);
            }

            return new TransferResult
            {
                Success = true,
                TransferId = transferId,
                Message = "Transfer completed successfully and imported into destination."
            };
        }
        catch (Exception ex)
        {
            progress?.Report($"Error: {ex.Message}");
            if (enableDebugLogging)
            {
                progress?.Report($"[DEBUG] Exception details: {ex}");
            }

            return new TransferResult
            {
                Success = false,
                ErrorMessage = $"Transfer error: {ex.Message}"
            };
        }
    }

    private async Task<ContentTransferStatusSnapshot> WaitForTransferStatusAsync(
        SitecoreApiSession source,
        string transferId,
        IProgress<string>? progress,
        bool enableDebugLogging,
        CancellationToken cancellationToken)
    {
        var snapshot = new ContentTransferStatusSnapshot();

        await PollAsync(
            source,
            $"{TransfersPath}/{transferId}/status",
            "Transfer status",
            PollTransferStatusInterval,
            PollTransferStatusMaxAttempts,
            body =>
            {
                snapshot = ParseContentTransferStatusSnapshot(body);

                if (enableDebugLogging)
                {
                    progress?.Report($"[DEBUG] Status response body: {SafeSnippet(body)}");
                }

                progress?.Report($"Status: {snapshot.State} - {snapshot.Message}");

                return string.Equals(snapshot.State, "Completed", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(snapshot.State, "Failed", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(snapshot.State, "NotFound", StringComparison.OrdinalIgnoreCase);
            },
            progress,
            enableDebugLogging,
            cancellationToken);

        return snapshot;
    }

    private static async Task<ContentTransferChunkSnapshot> GetChunkAsync(
        SitecoreApiSession source,
        string transferId,
        Guid chunkSetId,
        int chunkId,
        CancellationToken cancellationToken)
    {
        using var response = await source.SendAsync(
            HttpMethod.Get,
            $"{TransfersPath}/{transferId}/chunksets/{chunkSetId:D}/chunks/{chunkId}",
            createContent: null,
            cancellationToken);
        var data = await response.Content.ReadAsByteArrayAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var body = Encoding.UTF8.GetString(data);
            throw new InvalidOperationException($"Get chunk failed: {(int)response.StatusCode} ({response.ReasonPhrase}) - {SafeSnippet(body)}");
        }

        var isMedia = TryGetContentDispositionParameter(response.Content.Headers.ContentDisposition, "IsMedia", out var isMediaValue)
            && bool.TryParse(isMediaValue, out var parsed)
            && parsed;

        return new ContentTransferChunkSnapshot
        {
            Data = data,
            IsMedia = isMedia
        };
    }

    private static async Task SaveChunkAsync(
        SitecoreApiSession target,
        string transferId,
        Guid chunkSetId,
        int chunkId,
        ContentTransferChunkSnapshot chunk,
        CancellationToken cancellationToken)
    {
        using var response = await target.SendAsync(
            HttpMethod.Put,
            $"{TransfersPath}/{transferId}/chunksets/{chunkSetId:D}/chunks/{chunkId}?isMedia={chunk.IsMedia.ToString().ToLowerInvariant()}",
            () =>
            {
                var content = new ByteArrayContent(chunk.Data);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                return content;
            },
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var detail = $"Save chunk failed: {(int)response.StatusCode} ({response.ReasonPhrase}) - {SafeSnippet(body)}";
            if (body.Contains("Azure Blob Storage container name is invalid", StringComparison.OrdinalIgnoreCase))
            {
                detail += " | Destination CM storage configuration is invalid. Verify the Content Transfer blob container name in local Sitecore config (lowercase, 3-63 chars, letters/numbers/hyphen, no leading or trailing hyphen).";
            }

            throw new InvalidOperationException(detail);
        }
    }

    private static async Task<DestinationChunkCompletionResponse> CompleteChunkSetAsync(
        SitecoreApiSession target,
        string transferId,
        Guid chunkSetId,
        CancellationToken cancellationToken)
    {
        using var response = await target.SendAsync(
            HttpMethod.Post,
            $"{TransfersPath}/{transferId}/chunksets/{chunkSetId:D}/complete",
            createContent: null,
            cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Complete chunk set failed: {(int)response.StatusCode} ({response.ReasonPhrase}) - {SafeSnippet(body)}");
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return new DestinationChunkCompletionResponse();
        }

        return JsonSerializer.Deserialize<DestinationChunkCompletionResponse>(body) ?? new DestinationChunkCompletionResponse();
    }

    private async Task WaitForBlobUploadedAsync(
        SitecoreApiSession target,
        string blobName,
        IProgress<string>? progress,
        bool enableDebugLogging,
        CancellationToken cancellationToken)
    {
        await PollAsync(
            target,
            $"{ItemsTransferPath}/sources/blobs/{Uri.EscapeDataString(blobName)}",
            $"Blob source '{blobName}'",
            PollBlobStateInterval,
            PollBlobStateMaxAttempts,
            body =>
            {
                var blobState = ParseBlobDetails(body);
                progress?.Report($"Blob state: {blobState.BlobState}");

                if (string.Equals(blobState.BlobState, "Error", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(blobState.BlobState, "TransferredWithErrors", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(blobState.BlobState, "Discarded", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Blob source '{blobName}' ended in state '{blobState.BlobState}'. Error: {blobState.Error}");
                }

                return string.Equals(blobState.BlobState, "Uploaded", StringComparison.OrdinalIgnoreCase);
            },
            progress,
            enableDebugLogging,
            cancellationToken);
    }

    private static async Task<string> StartDestinationItemTransferAsync(
        SitecoreApiSession target,
        string database,
        string blobName,
        CancellationToken cancellationToken)
    {
        using var response = await target.SendAsync(
            HttpMethod.Post,
            $"{ItemsTransferPath}/transfers/databases/{Uri.EscapeDataString(database)}/sources?blobName={Uri.EscapeDataString(blobName)}",
            createContent: null,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException($"Start item transfer failed: {(int)response.StatusCode} ({response.ReasonPhrase}) - {SafeSnippet(body)}");
        }

        var location = response.Headers.Location?.ToString() ?? string.Empty;
        var sourceName = GetLastPathSegment(location);
        return string.IsNullOrWhiteSpace(sourceName) ? blobName : sourceName;
    }

    private async Task WaitForItemTransferFinishedAsync(
        SitecoreApiSession target,
        string sourceName,
        IProgress<string>? progress,
        bool enableDebugLogging,
        CancellationToken cancellationToken)
    {
        var answersWithoutTransfer = 0;

        await PollAsync(
            target,
            $"{ItemsTransferPath}/transfers?page=1&pageSize=50",
            $"Destination item transfer '{sourceName}'",
            PollItemTransferInterval,
            PollItemTransferMaxAttempts,
            body =>
            {
                var transfer = ParseItemTransferBySourceName(body, sourceName);
                if (transfer == null)
                {
                    // Tell it once a minute, so that waiting does not look like hanging.
                    if (++answersWithoutTransfer % 12 == 0)
                    {
                        progress?.Report($"Still waiting: '{sourceName}' is not in the target's list of item transfers yet.");
                    }

                    return false;
                }

                progress?.Report($"Destination item transfer state: {transfer.TransferState}");

                if (enableDebugLogging && string.Equals(transfer.TransferState, "Unknown", StringComparison.OrdinalIgnoreCase))
                {
                    progress?.Report($"[DEBUG] Item transfer poll body: {SafeSnippet(body)}");
                }

                if (string.Equals(transfer.TransferState, "Failed", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(transfer.TransferState, "Discarded", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Destination item transfer failed with state '{transfer.TransferState}'.");
                }

                return string.Equals(transfer.TransferState, "Finished", StringComparison.OrdinalIgnoreCase);
            },
            progress,
            enableDebugLogging,
            cancellationToken);
    }

    /// <summary>
    /// Repeats a status request until <paramref name="isFinished"/> accepts the answer. A busy CM regularly
    /// answers with an error, so failed requests are repeated. But a rejected login, or a long period
    /// without any valid answer, ends the transfer: waiting on would only look like a transfer that is running.
    /// </summary>
    private async Task PollAsync(
        SitecoreApiSession session,
        string path,
        string subject,
        TimeSpan interval,
        int maxAttempts,
        Func<string, bool> isFinished,
        IProgress<string>? progress,
        bool enableDebugLogging,
        CancellationToken cancellationToken)
    {
        if (enableDebugLogging)
        {
            progress?.Report($"[DEBUG] Status endpoint: {session.BaseUrl}{path}");
        }

        var failingFor = TimeSpan.Zero;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            await _delay(interval, cancellationToken);

            string failure;
            try
            {
                using var response = await session.SendAsync(HttpMethod.Get, path, createContent: null, cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    if (isFinished(body))
                    {
                        return;
                    }

                    failingFor = TimeSpan.Zero;
                    continue;
                }

                failure = $"{(int)response.StatusCode} ({response.ReasonPhrase}) - {SafeSnippet(body)}";

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new InvalidOperationException($"{subject}: no access. {failure}");
                }
            }
            catch (Exception ex) when (IsTemporaryFailure(ex))
            {
                failure = ex.Message;
            }

            if (enableDebugLogging)
            {
                progress?.Report($"[DEBUG] {subject}: status request failed: {failure}");
            }

            failingFor += interval;
            if (failingFor >= MaxPollFailureTime)
            {
                throw new TimeoutException($"{subject}: no valid answer for {MaxPollFailureTime.TotalMinutes:0} minutes. Last answer: {failure}");
            }

            if (failingFor.Ticks % TimeSpan.TicksPerMinute == 0)
            {
                progress?.Report($"{subject}: no valid answer for {failingFor.TotalMinutes:0} min, still trying. Last answer: {failure}");
            }
        }

        throw new TimeoutException($"{subject} did not finish in time.");
    }

    /// <summary>Network trouble, a request that timed out, or an answer that is not JSON (such as a maintenance page).</summary>
    private static bool IsTemporaryFailure(Exception exception)
    {
        return exception is HttpRequestException or JsonException or TaskCanceledException { InnerException: TimeoutException }
            || exception.InnerException is HttpRequestException;
    }

    private static BlobDetailsSnapshot ParseBlobDetails(string body)
    {
        var result = new BlobDetailsSnapshot();

        if (string.IsNullOrWhiteSpace(body))
        {
            return result;
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        if (TryGetPropertyIgnoreCase(root, "blobState", out var stateElement))
        {
            result.BlobState = ParseStateValue(stateElement);
        }

        if (TryGetPropertyIgnoreCase(root, "error", out var errorElement)
            && errorElement.ValueKind == JsonValueKind.String)
        {
            result.Error = errorElement.GetString();
        }

        return result;
    }

    private static ItemTransferSummary? ParseItemTransferBySourceName(string body, string sourceName)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        if (!TryGetPropertyIgnoreCase(root, "transfers", out var transfersElement)
            || transfersElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var transferElement in transfersElement.EnumerateArray())
        {
            if (!TryGetPropertyIgnoreCase(transferElement, "sourceName", out var sourceElement)
                || sourceElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var currentSourceName = sourceElement.GetString() ?? string.Empty;
            if (!string.Equals(currentSourceName, sourceName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var transferState = "Unknown";
            if (TryGetPropertyIgnoreCase(transferElement, "transferState", out var stateElement))
            {
                transferState = ParseStateValue(stateElement);
            }

            return new ItemTransferSummary
            {
                SourceName = currentSourceName,
                TransferState = transferState
            };
        }

        return null;
    }

    private static string ParseStateValue(JsonElement stateElement)
    {
        if (stateElement.ValueKind == JsonValueKind.String)
        {
            return stateElement.GetString() ?? "Unknown";
        }

        if (stateElement.ValueKind == JsonValueKind.Number && stateElement.TryGetInt32(out var value))
        {
            return value switch
            {
                0 => "Unknown",
                1 => "InProgress",
                2 => "Finished",
                3 => "Failed",
                4 => "Queued",
                5 => "Discarded",
                6 => "Uploaded",
                7 => "Initializing",
                8 => "Error",
                9 => "Consumed",
                10 => "Transferred",
                11 => "TransferredWithErrors",
                _ => "Unknown"
            };
        }

        return "Unknown";
    }

    private static bool TryGetContentDispositionParameter(ContentDispositionHeaderValue? contentDisposition, string name, out string value)
    {
        value = string.Empty;
        if (contentDisposition == null)
        {
            return false;
        }

        var parameter = contentDisposition.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (parameter == null || string.IsNullOrWhiteSpace(parameter.Value))
        {
            return false;
        }

        value = parameter.Value.Trim('"');
        return true;
    }

    private static string GetLastPathSegment(string location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            return string.Empty;
        }

        var parts = location.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? string.Empty : parts[^1];
    }

    private static string ExtractTransferState(string? statusContent, out string? message)
    {
        message = null;

        if (string.IsNullOrWhiteSpace(statusContent))
        {
            return "Unknown";
        }

        try
        {
            using var doc = JsonDocument.Parse(statusContent);
            var root = doc.RootElement;

            if (TryGetPropertyIgnoreCase(root, "message", out var messageElement)
                && messageElement.ValueKind == JsonValueKind.String)
            {
                message = messageElement.GetString();
            }

            if (TryGetPropertyIgnoreCase(root, "status", out var statusElement)
                && statusElement.ValueKind == JsonValueKind.String)
            {
                return statusElement.GetString() ?? "Unknown";
            }

            if (TryGetPropertyIgnoreCase(root, "state", out var stateElement))
            {
                if (stateElement.ValueKind == JsonValueKind.String)
                {
                    return stateElement.GetString() ?? "Unknown";
                }

                if (stateElement.ValueKind == JsonValueKind.Number && stateElement.TryGetInt32(out var numericState))
                {
                    return numericState switch
                    {
                        0 => "Running",
                        1 => "Completed",
                        2 => "Failed",
                        3 => "NotFound",
                        _ => "Unknown"
                    };
                }
            }
        }
        catch
        {
            // ignored, Unknown will be returned
        }

        return "Unknown";
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string propertyName, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static ContentTransferStatusSnapshot ParseContentTransferStatusSnapshot(string statusContent)
    {
        var snapshot = new ContentTransferStatusSnapshot();

        if (string.IsNullOrWhiteSpace(statusContent))
        {
            return snapshot;
        }

        try
        {
            using var doc = JsonDocument.Parse(statusContent);
            var root = doc.RootElement;

            snapshot.State = ExtractTransferState(statusContent, out var message);
            snapshot.Message = message;

            if (TryGetPropertyIgnoreCase(root, "chunkSetsMetadata", out var chunkSetsElement)
                && chunkSetsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var chunkSetElement in chunkSetsElement.EnumerateArray())
                {
                    if (!TryGetPropertyIgnoreCase(chunkSetElement, "chunkSetId", out var chunkSetIdElement)
                        || chunkSetIdElement.ValueKind != JsonValueKind.String
                        || !Guid.TryParse(chunkSetIdElement.GetString(), out var chunkSetId))
                    {
                        continue;
                    }

                    var chunkCount = 0;
                    if (TryGetPropertyIgnoreCase(chunkSetElement, "chunkCount", out var chunkCountElement)
                        && chunkCountElement.ValueKind == JsonValueKind.Number)
                    {
                        chunkCount = chunkCountElement.GetInt32();
                    }

                    snapshot.ChunkSetsMetadata.Add(new ChunkSetMetadataSnapshot
                    {
                        ChunkSetId = chunkSetId,
                        ChunkCount = chunkCount
                    });
                }
            }
        }
        catch
        {
            // ignored, defaults are returned
        }

        return snapshot;
    }

    private static string MaskToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return "<empty>";
        }

        if (token.Length <= 12)
        {
            return "***";
        }

        return $"{token[..6]}...{token[^6..]} (len={token.Length})";
    }

    private static string SafeSnippet(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return "<empty>";
        }

        var oneLine = content.Replace("\r", " ").Replace("\n", " ").Trim();
        return oneLine.Length <= 500 ? oneLine : oneLine[..500] + "...";
    }
}

public class TransferResult
{
    public bool Success { get; set; }
    public string? TransferId { get; set; }
    public string? Message { get; set; }
    public string? ErrorMessage { get; set; }
}

public class TransferApiResponse
{
    [System.Text.Json.Serialization.JsonPropertyName("transferId")]
    public string? TransferId { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("status")]
    public string? Status { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("message")]
    public string? Message { get; set; }
}

public class TransferStatusResponse
{
    [System.Text.Json.Serialization.JsonPropertyName("status")]
    public string? Status { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("message")]
    public string? Message { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("progress")]
    public int? Progress { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("state")]
    public string? State { get; set; }
}

internal sealed class ContentTransferStatusSnapshot
{
    public string State { get; set; } = "Unknown";

    public string? Message { get; set; }

    public List<ChunkSetMetadataSnapshot> ChunkSetsMetadata { get; set; } = [];
}

internal sealed class ChunkSetMetadataSnapshot
{
    public Guid ChunkSetId { get; set; }

    public int ChunkCount { get; set; }
}

internal sealed class DestinationChunkCompletionResponse
{
    public string ContentTransferFileName { get; set; } = string.Empty;
}

internal sealed class BlobDetailsSnapshot
{
    public string BlobState { get; set; } = "Unknown";

    public string? Error { get; set; }
}

internal sealed class ItemTransferSummary
{
    public string SourceName { get; set; } = string.Empty;

    public string TransferState { get; set; } = "Unknown";
}

internal sealed class ContentTransferChunkSnapshot
{
    public byte[] Data { get; set; } = Array.Empty<byte>();

    public bool IsMedia { get; set; }
}
