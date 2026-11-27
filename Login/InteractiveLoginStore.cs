using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SitecoreContentTransfer.Login;

/// <summary>
/// Persists the tokens obtained via the interactive (device code) login in this app's own
/// user.json-formatted file, one endpoint per connection panel (e.g. "source" / "target"),
/// so source and destination can be signed in to different organizations.
/// The file uses the Sitecore CLI user.json format, so it can also be picked in "CLI user.json" mode.
/// </summary>
public static class InteractiveLoginStore
{
    // Refresh the access token a bit before it actually expires, to avoid races with in-flight requests.
    private static readonly TimeSpan TokenExpiryBuffer = TimeSpan.FromSeconds(60);
    private static readonly SemaphoreSlim Lock = new(1, 1);
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SitecoreContentTransfer",
        "interactive-user.json");

    public static EnvironmentConfiguration? Get(string endpointName)
    {
        var userJson = Read();
        return userJson.Endpoints.TryGetValue(endpointName, out var config) ? config : null;
    }

    public static void Save(string endpointName, EnvironmentConfiguration config)
    {
        Lock.Wait();
        try
        {
            var userJson = Read();
            userJson.Endpoints[endpointName] = config;
            if (string.IsNullOrWhiteSpace(userJson.DefaultEndpoint))
            {
                userJson.DefaultEndpoint = endpointName;
            }
            Write(userJson);
        }
        finally
        {
            Lock.Release();
        }
    }

    public static void Remove(string endpointName)
    {
        Lock.Wait();
        try
        {
            var userJson = Read();
            if (userJson.Endpoints.Remove(endpointName))
            {
                if (string.Equals(userJson.DefaultEndpoint, endpointName, StringComparison.Ordinal))
                {
                    userJson.DefaultEndpoint = string.Empty;
                }
                Write(userJson);
            }
        }
        finally
        {
            Lock.Release();
        }
    }

    public static void UpdateHost(string endpointName, string host)
    {
        var config = Get(endpointName);
        if (config == null || string.Equals(config.Host, host, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        config.Host = host;
        Save(endpointName, config);
    }

    public static DateTime? GetExpiresAtUtc(EnvironmentConfiguration config) =>
        config.LastUpdated.HasValue && config.ExpiresIn.HasValue
            ? DateTime.SpecifyKind(config.LastUpdated.Value, DateTimeKind.Utc).AddSeconds(config.ExpiresIn.Value)
            : null;

    /// <summary>
    /// Returns a valid access token for the given endpoint, transparently refreshing (and persisting)
    /// it when it is expired or about to expire.
    /// </summary>
    public static async Task<string> GetValidAccessTokenAsync(string endpointName, CancellationToken cancellationToken = default)
    {
        await Lock.WaitAsync(cancellationToken);
        try
        {
            var userJson = Read();
            if (!userJson.Endpoints.TryGetValue(endpointName, out var config) || string.IsNullOrWhiteSpace(config.AccessToken))
            {
                throw new InvalidOperationException("Not signed in. Use 'Sign in with browser' first.");
            }

            var expiresAt = GetExpiresAtUtc(config);
            if (expiresAt.HasValue && DateTime.UtcNow + TokenExpiryBuffer >= expiresAt.Value)
            {
                await DeviceCodeLogin.RefreshAsync(config, cancellationToken);
                userJson.Endpoints[endpointName] = config;
                Write(userJson);
            }

            return config.AccessToken;
        }
        finally
        {
            Lock.Release();
        }
    }

    private static UserJson Read()
    {
        if (!File.Exists(FilePath))
        {
            return new UserJson();
        }

        using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var json = reader.ReadToEnd();
        return string.IsNullOrWhiteSpace(json)
            ? new UserJson()
            : JsonSerializer.Deserialize<UserJson>(json) ?? new UserJson();
    }

    private static void Write(UserJson userJson)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }
        File.WriteAllText(FilePath, JsonSerializer.Serialize(userJson, WriteOptions));
    }
}
