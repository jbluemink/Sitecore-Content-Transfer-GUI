using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SitecoreContentTransfer.Models;
using SitecoreContentTransfer.Services;
using SitecoreContentTransfer.ViewModels;
using Xunit;

namespace SitecoreContentTransfer.Tests;

public sealed class MainViewModelTests : IDisposable
{
    private readonly FakeSitecore _sitecore = new();
    private readonly TemporaryFolder _folder = new();
    private readonly ConfigService _configService;
    private readonly List<string> _questions = [];
    private readonly MainViewModel _main;
    private bool _answer;

    public MainViewModelTests()
    {
        SynchronizationContext.SetSynchronizationContext(new ImmediateSynchronizationContext());

        var httpClient = new HttpClient(_sitecore);
        var tokenService = new TokenService(httpClient);
        var validator = new ConnectionValidator(tokenService, httpClient);
        _configService = new ConfigService(_folder.Path);
        _main = new MainViewModel(
            _configService,
            new ContentTransferApiClient(tokenService, httpClient, delay: (_, _) => Task.CompletedTask),
            new ConnectionViewModel(validator, "source") { ClientId = "id", ClientSecret = "secret", Hostname = "https://source.example" },
            new ConnectionViewModel(validator, "target") { ClientId = "id", ClientSecret = "secret", Hostname = "https://target.example" },
            (_, message) =>
            {
                _questions.Add(message);
                return Task.FromResult(_answer);
            });
    }

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task Overriding_a_tree_does_not_start_without_confirmation()
    {
        await TestConnectionsAsync();
        _main.MergeStrategy = MergeStrategy.OverrideExistingTree;

        await _main.StartTransferCommand.ExecuteAsync(null);

        var question = Assert.Single(_questions);
        Assert.Contains("https://target.example", question);
        Assert.Contains("/sitecore/content/Home", question);
        Assert.Equal(0, StartedTransfers);
        Assert.Contains("Transfer cancelled", _main.TransferLog);
    }

    [Fact]
    public async Task Overriding_a_tree_starts_after_confirmation()
    {
        await TestConnectionsAsync();
        _main.MergeStrategy = MergeStrategy.OverrideExistingTree;
        _answer = true;

        await _main.StartTransferCommand.ExecuteAsync(null);

        Assert.Single(_questions);
        Assert.Equal(1, StartedTransfers);
        Assert.Contains("this will delete existing items", _main.TransferLog);
        Assert.Contains("Transfer completed successfully", _main.TransferLog);
    }

    [Fact]
    public async Task The_confirmation_stays_short_with_many_paths()
    {
        await TestConnectionsAsync();
        _main.MergeStrategy = MergeStrategy.OverrideExistingTree;
        _main.ItemPaths.Clear();
        for (var number = 1; number <= 12; number++)
        {
            _main.ItemPaths.Add(new TransferItemPathViewModel($"/sitecore/content/Site{number:00}", TransferMode.SingleItem));
        }

        await _main.StartTransferCommand.ExecuteAsync(null);

        var question = Assert.Single(_questions);
        Assert.Contains("/sitecore/content/Site10\n    and 2 more", question);
        Assert.DoesNotContain("Site11", question);
    }

    [Theory]
    [InlineData(MergeStrategy.OverrideExistingItem)]
    [InlineData(MergeStrategy.KeepExistingItem)]
    public async Task Other_strategies_start_without_a_question(MergeStrategy strategy)
    {
        await TestConnectionsAsync();
        _main.MergeStrategy = strategy;

        await _main.StartTransferCommand.ExecuteAsync(null);

        Assert.Empty(_questions);
        Assert.Equal(1, StartedTransfers);
    }

    [Fact]
    public async Task A_transfer_does_not_start_after_the_target_was_changed()
    {
        await TestConnectionsAsync();
        _main.TargetConnection.Hostname = "https://production.example";

        await _main.StartTransferCommand.ExecuteAsync(null);

        Assert.Equal(0, StartedTransfers);
        Assert.Contains("Target connection not validated", _main.TransferLog);
    }

    [Fact]
    public async Task The_last_typed_characters_are_saved()
    {
        await _main.InitializeAsync();

        for (var length = 1; length <= 50; length++)
        {
            _main.SourceConnection.ClientId = new string('x', length);
        }

        var saved = string.Empty;
        for (var attempt = 0; attempt < 100 && saved.Length < 50; attempt++)
        {
            await Task.Delay(20);
            saved = (await _configService.LoadLastUsedConfigAsync())?.Source.ClientId ?? string.Empty;
        }

        Assert.Equal(50, saved.Length);
    }

    private int StartedTransfers => _sitecore.Requests.Count(
        request => request.StartsWith("POST", StringComparison.Ordinal) && request.EndsWith("/v1/transfers", StringComparison.Ordinal));

    private async Task TestConnectionsAsync()
    {
        await _main.SourceConnection.TestConnectionCommand.ExecuteAsync(null);
        await _main.TargetConnection.TestConnectionCommand.ExecuteAsync(null);
    }

    /// <summary>Handles progress messages at once and in order, like the UI thread of the app does.</summary>
    private sealed class ImmediateSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }
}
