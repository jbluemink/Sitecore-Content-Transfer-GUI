using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SitecoreContentTransfer.Models;

namespace SitecoreContentTransfer.Services;

public class ConfigService
{
    private readonly string _configFilePath;
    private readonly JsonSerializerOptions _jsonOptions;

    // Every change reads, modifies and writes the same file, so changes must not overlap: the auto-save
    // that runs while typing would otherwise undo a preset that is saved at the same moment.
    private readonly SemaphoreSlim _fileLock = new(1, 1);

    /// <param name="configFolder">Folder of the configuration file; defaults to the user's AppData folder.</param>
    public ConfigService(string? configFolder = null)
    {
        configFolder ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SitecoreContentTransfer");

        Directory.CreateDirectory(configFolder);
        _configFilePath = Path.Combine(configFolder, "transferconfig.json");

        _jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };
    }

    public async Task SaveLastUsedConfigAsync(TransferConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        await UpdateConfigAsync(appConfig => appConfig.LastUsed = config);
    }

    public async Task<TransferConfig?> LoadLastUsedConfigAsync()
    {
        var appConfig = await LoadConfigAsync();
        return appConfig.LastUsed;
    }

    public async Task SaveDebugLoggingEnabledAsync(bool isEnabled)
    {
        await UpdateConfigAsync(appConfig => appConfig.DebugLoggingEnabled = isEnabled);
    }

    public async Task<bool> LoadDebugLoggingEnabledAsync()
    {
        var appConfig = await LoadConfigAsync();
        return appConfig.DebugLoggingEnabled;
    }

    public async Task SavePresetAsync(string presetName, TransferConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (string.IsNullOrWhiteSpace(presetName))
        {
            throw new ArgumentException("Preset name cannot be empty.", nameof(presetName));
        }

        await UpdateConfigAsync(appConfig =>
        {
            // Remove existing preset with same name
            appConfig.Presets.RemoveAll(p => p.Name.Equals(presetName, StringComparison.OrdinalIgnoreCase));

            // Add new preset
            appConfig.Presets.Add(new TransferPreset
            {
                Name = presetName,
                Config = config
            });
        });
    }

    public async Task<List<TransferPreset>> LoadPresetsAsync()
    {
        var appConfig = await LoadConfigAsync();
        return appConfig.Presets;
    }

    public async Task DeletePresetAsync(string presetName)
    {
        if (string.IsNullOrWhiteSpace(presetName))
        {
            throw new ArgumentException("Preset name cannot be empty.", nameof(presetName));
        }

        await UpdateConfigAsync(appConfig =>
            appConfig.Presets.RemoveAll(p => p.Name.Equals(presetName, StringComparison.OrdinalIgnoreCase)));
    }

    public string GetConfigFilePath() => _configFilePath;

    private async Task<AppConfig> LoadConfigAsync()
    {
        await _fileLock.WaitAsync();
        try
        {
            return await ReadFileAsync();
        }
        finally
        {
            _fileLock.Release();
        }
    }

    private async Task UpdateConfigAsync(Action<AppConfig> change)
    {
        await _fileLock.WaitAsync();
        try
        {
            var config = await ReadFileAsync();
            change(config);
            await WriteFileAsync(config);
        }
        finally
        {
            _fileLock.Release();
        }
    }

    /// <summary>
    /// Reads the configuration. A file that cannot be read is never treated as an empty configuration,
    /// because the next save would then overwrite all presets.
    /// </summary>
    private async Task<AppConfig> ReadFileAsync()
    {
        if (!File.Exists(_configFilePath))
        {
            return new AppConfig();
        }

        var json = await File.ReadAllTextAsync(_configFilePath);
        try
        {
            return JsonSerializer.Deserialize<AppConfig>(json, _jsonOptions) ?? new AppConfig();
        }
        catch (JsonException ex)
        {
            var damagedFilePath = Path.ChangeExtension(_configFilePath, $".damaged-{DateTime.Now:yyyyMMdd-HHmmssfff}.json");
            File.Move(_configFilePath, damagedFilePath);
            throw new InvalidDataException(
                $"The configuration file is damaged. It is kept as '{damagedFilePath}'; the app continues with an empty configuration.",
                ex);
        }
    }

    /// <summary>Writes to a temporary file first, so an interrupted save cannot damage the existing file.</summary>
    private async Task WriteFileAsync(AppConfig config)
    {
        var temporaryFilePath = _configFilePath + ".tmp";
        await File.WriteAllTextAsync(temporaryFilePath, JsonSerializer.Serialize(config, _jsonOptions));
        File.Move(temporaryFilePath, _configFilePath, overwrite: true);
    }
}
