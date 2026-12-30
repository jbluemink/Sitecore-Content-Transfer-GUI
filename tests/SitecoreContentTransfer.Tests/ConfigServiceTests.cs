using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SitecoreContentTransfer.Models;
using SitecoreContentTransfer.Services;
using Xunit;

namespace SitecoreContentTransfer.Tests;

public sealed class ConfigServiceTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();
    private readonly ConfigService _service;

    public ConfigServiceTests()
    {
        _service = new ConfigService(_folder.Path);
    }

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task A_damaged_file_is_kept_and_reported_instead_of_overwritten()
    {
        const string damaged = "{ \"presets\": [ { \"name\": \"My preset\" }";
        File.WriteAllText(_service.GetConfigFilePath(), damaged);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => _service.SaveLastUsedConfigAsync(new TransferConfig()));

        var keptFile = Assert.Single(Directory.GetFiles(_folder.Path, "*.damaged-*"));
        Assert.Equal(damaged, File.ReadAllText(keptFile));
        Assert.Contains(keptFile, exception.Message);

        // The app can go on with a new file.
        await _service.SaveLastUsedConfigAsync(new TransferConfig { Database = "core" });
        Assert.Equal("core", (await _service.LoadLastUsedConfigAsync())!.Database);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_is_not_overwritten()
    {
        await _service.SavePresetAsync("My preset", new TransferConfig());

        using (File.Open(_service.GetConfigFilePath(), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await Assert.ThrowsAsync<IOException>(() => _service.SaveLastUsedConfigAsync(new TransferConfig()));
        }

        Assert.Equal("My preset", Assert.Single(await _service.LoadPresetsAsync()).Name);
    }

    [Fact]
    public async Task Changes_at_the_same_moment_are_all_saved()
    {
        var saves = Enumerable.Range(1, 20).SelectMany(number => new[]
        {
            Task.Run(() => _service.SavePresetAsync($"Preset {number}", new TransferConfig())),
            Task.Run(() => _service.SaveLastUsedConfigAsync(new TransferConfig()))
        });

        await Task.WhenAll(saves);

        Assert.Equal(20, (await _service.LoadPresetsAsync()).Count);
    }
}
