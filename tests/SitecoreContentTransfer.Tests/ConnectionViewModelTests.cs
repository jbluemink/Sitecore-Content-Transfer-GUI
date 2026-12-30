using System;
using System.Net.Http;
using System.Threading.Tasks;
using SitecoreContentTransfer.Models;
using SitecoreContentTransfer.Services;
using SitecoreContentTransfer.ViewModels;
using Xunit;

namespace SitecoreContentTransfer.Tests;

public sealed class ConnectionViewModelTests : IDisposable
{
    private readonly FakeSitecore _sitecore = new();
    private readonly TemporaryFolder _folder = new();
    private readonly ConnectionViewModel _connection;

    public ConnectionViewModelTests()
    {
        var httpClient = new HttpClient(_sitecore);
        _connection = new ConnectionViewModel(new ConnectionValidator(new TokenService(httpClient), httpClient));
    }

    public void Dispose() => _folder.Dispose();

    [Theory]
    [InlineData(nameof(ConnectionViewModel.Hostname))]
    [InlineData(nameof(ConnectionViewModel.ClientId))]
    [InlineData(nameof(ConnectionViewModel.ClientSecret))]
    [InlineData(nameof(ConnectionViewModel.UserJsonPath))]
    [InlineData(nameof(ConnectionViewModel.SelectedEndpoint))]
    [InlineData(nameof(ConnectionViewModel.Authority))]
    [InlineData(nameof(ConnectionViewModel.Audience))]
    public async Task Changing_a_setting_requires_a_new_test(string property)
    {
        await TestConnectionAsync();

        typeof(ConnectionViewModel).GetProperty(property)!.SetValue(_connection, "https://something-else.example");

        Assert.False(_connection.IsConnectionValid);
        Assert.Empty(_connection.ConnectionStatus);
    }

    [Fact]
    public async Task Changing_the_connection_type_requires_a_new_test()
    {
        await TestConnectionAsync();

        _connection.ConnectionType = ConnectionType.CliUserJson;

        Assert.False(_connection.IsConnectionValid);
    }

    [Fact]
    public async Task A_change_during_the_test_makes_the_result_invalid()
    {
        FillIn();
        _sitecore.Override = _ =>
        {
            _connection.Hostname = "https://production.example";
            return null;
        };

        await _connection.TestConnectionCommand.ExecuteAsync(null);

        Assert.False(_connection.IsConnectionValid);
        Assert.Contains("changed during the test", _connection.ConnectionStatus);
    }

    [Fact]
    public async Task Loading_another_configuration_requires_a_new_test()
    {
        await TestConnectionAsync();

        var other = _connection.ToConnectionConfig();
        other.Hostname = "https://production.example";
        _connection.FromConnectionConfig(other);

        Assert.False(_connection.IsConnectionValid);
    }

    [Fact]
    public void Loading_a_configuration_replaces_everything_that_was_typed()
    {
        _connection.Hostname = "https://typed.example";
        _connection.ClientId = "typed";
        _connection.ClientSecret = "typed";

        _connection.FromConnectionConfig(new ConnectionConfig
        {
            Hostname = "https://preset.example",
            ClientId = "preset-id",
            ClientSecret = "preset-secret"
        });

        Assert.Equal("https://preset.example", _connection.Hostname);
        Assert.Equal("preset-id", _connection.ClientId);
        Assert.Equal("preset-secret", _connection.ClientSecret);
    }

    [Fact]
    public void Loading_a_configuration_selects_the_saved_endpoint_instead_of_the_default()
    {
        _connection.FromConnectionConfig(CliConfig("dev", "https://dev.example"));

        Assert.Equal("dev", _connection.SelectedEndpoint);
        Assert.Equal("https://dev.example", _connection.Hostname);
        Assert.Empty(_connection.ConnectionStatus);
    }

    [Fact]
    public void Loading_a_configuration_without_hostname_uses_the_hostname_of_the_endpoint()
    {
        _connection.FromConnectionConfig(CliConfig("dev", "https://dev.example"));
        _connection.Hostname = "https://typed.example";

        _connection.FromConnectionConfig(CliConfig("dev", hostname: string.Empty));

        Assert.Equal("https://dev.example", _connection.Hostname);
    }

    [Fact]
    public void A_saved_endpoint_that_no_longer_exists_is_not_replaced_by_the_default()
    {
        _connection.FromConnectionConfig(CliConfig("removed", "https://removed.example"));

        Assert.Empty(_connection.SelectedEndpoint);
        Assert.Equal("https://removed.example", _connection.Hostname);
        Assert.Contains("'removed' was not found", _connection.ConnectionStatus);
    }

    [Fact]
    public void Choosing_another_user_json_selects_its_default_endpoint()
    {
        _connection.ConnectionType = ConnectionType.CliUserJson;
        _connection.UserJsonPath = WriteUserJson();

        Assert.Equal("prod", _connection.SelectedEndpoint);
        Assert.Equal("https://prod.example", _connection.Hostname);
    }

    private void FillIn()
    {
        _connection.ClientId = "id";
        _connection.ClientSecret = "secret";
        _connection.Hostname = "https://test.example";
    }

    private async Task TestConnectionAsync()
    {
        FillIn();
        await _connection.TestConnectionCommand.ExecuteAsync(null);
        Assert.True(_connection.IsConnectionValid, _connection.ConnectionStatus);
    }

    private ConnectionConfig CliConfig(string endpoint, string hostname) => new()
    {
        Type = ConnectionType.CliUserJson,
        UserJsonPath = WriteUserJson(),
        SelectedEndpoint = endpoint,
        Hostname = hostname
    };

    private string WriteUserJson() => _folder.WriteFile("user.json", """
        {
          "defaultEndpoint": "prod",
          "endpoints": {
            "prod": { "host": "https://prod.example", "accessToken": "prod-token" },
            "dev": { "host": "https://dev.example", "accessToken": "dev-token" }
          }
        }
        """);
}
