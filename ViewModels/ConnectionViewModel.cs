using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SitecoreContentTransfer.Models;
using SitecoreContentTransfer.Services;
using SitecoreContentTransfer.Login;

namespace SitecoreContentTransfer.ViewModels;

public partial class ConnectionViewModel : ObservableObject
{
    private readonly ConnectionValidator _connectionValidator;
    private readonly HashSet<string> _dirtyProperties = [];
    private bool _isLoadingFromConfig = false;

    [ObservableProperty]
    private ConnectionType _connectionType = ConnectionType.ClientCredentials;

    [ObservableProperty]
    private string _clientId = string.Empty;

    [ObservableProperty]
    private string _clientSecret = string.Empty;

    [ObservableProperty]
    private string _hostname = string.Empty;

    [ObservableProperty]
    private string _userJsonPath = string.Empty;

    [ObservableProperty]
    private string _selectedEndpoint = string.Empty;

    [ObservableProperty]
    private List<string> _availableEndpoints = [];

    [ObservableProperty]
    private string _authority = "https://auth.sitecorecloud.io";

    [ObservableProperty]
    private string _audience = "https://api.sitecorecloud.io";

    [ObservableProperty]
    private string _connectionStatus = string.Empty;

    [ObservableProperty]
    private bool _isConnectionValid = false;

    [ObservableProperty]
    private bool _isTesting = false;

    // --- Interactive (browser) login ---

    private readonly string _interactiveLoginKey;
    private CancellationTokenSource? _signInCts;
    private bool _isApplyingEnvironment;

    [ObservableProperty]
    private bool _isSigningIn = false;

    [ObservableProperty]
    private bool _isSignedIn = false;

    [ObservableProperty]
    private string _interactiveUserCode = string.Empty;

    [ObservableProperty]
    private string _interactiveVerificationUri = string.Empty;

    [ObservableProperty]
    private string _interactiveStatus = string.Empty;

    [ObservableProperty]
    private bool _isLoadingEnvironments = false;

    [ObservableProperty]
    private List<CloudEnvironmentInfo> _availableEnvironments = [];

    [ObservableProperty]
    private CloudEnvironmentInfo? _selectedEnvironment;

    /// <param name="interactiveLoginKey">
    /// Endpoint name under which this panel's browser-login tokens are stored (e.g. "source" / "target"),
    /// so each panel can be signed in to a different organization.
    /// </param>
    public ConnectionViewModel(ConnectionValidator connectionValidator, string interactiveLoginKey = "default")
    {
        _connectionValidator = connectionValidator;
        _interactiveLoginKey = interactiveLoginKey;
    }

    public bool HasUnsavedChanges => _dirtyProperties.Count > 0;

    public string StatusMessage => HasUnsavedChanges ? "* Unsaved changes" : string.Empty;

    public void MarkAsClean()
    {
        _dirtyProperties.Clear();
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(StatusMessage));
    }

    private void MarkAsDirty(string propertyName)
    {
        if (_isLoadingFromConfig)
            return;

        var previousCount = _dirtyProperties.Count;
        _dirtyProperties.Add(propertyName);

        if (previousCount == 0 && _dirtyProperties.Count > 0)
        {
            OnPropertyChanged(nameof(HasUnsavedChanges));
            OnPropertyChanged(nameof(StatusMessage));
        }
    }

    partial void OnConnectionTypeChanged(ConnectionType value)
    {
        MarkAsDirty(nameof(ConnectionType));
        ConnectionStatus = string.Empty;
        IsConnectionValid = false;

        if (value == ConnectionType.CliUserJson)
        {
            LoadEndpointsFromUserJson();
        }
        else if (value == ConnectionType.Interactive && !_isLoadingFromConfig)
        {
            _ = RestoreInteractiveSessionAsync();
        }
    }

    partial void OnClientIdChanged(string value)
    {
        MarkAsDirty(nameof(ClientId));
    }

    partial void OnClientSecretChanged(string value)
    {
        MarkAsDirty(nameof(ClientSecret));
    }

    partial void OnHostnameChanged(string value)
    {
        MarkAsDirty(nameof(Hostname));

        if (ConnectionType == ConnectionType.Interactive && !_isApplyingEnvironment)
        {
            SelectEnvironmentMatchingHostname();
        }
    }

    partial void OnSelectedEnvironmentChanged(CloudEnvironmentInfo? value)
    {
        if (value == null || ConnectionType != ConnectionType.Interactive || HostsEqual(value.Host, Hostname))
        {
            return;
        }

        try
        {
            _isApplyingEnvironment = true;
            Hostname = value.Host;
            IsConnectionValid = false;
            ConnectionStatus = string.Empty;
        }
        finally
        {
            _isApplyingEnvironment = false;
        }

        try
        {
            // Keep the stored login in sync, so the file is also usable as a CLI user.json.
            InteractiveLoginStore.UpdateHost(_interactiveLoginKey, value.Host);
        }
        catch
        {
            // Non-critical.
        }
    }

    partial void OnUserJsonPathChanged(string value)
    {
        MarkAsDirty(nameof(UserJsonPath));
        if (ConnectionType == ConnectionType.CliUserJson)
        {
            LoadEndpointsFromUserJson();
        }
    }

    partial void OnSelectedEndpointChanged(string value)
    {
        MarkAsDirty(nameof(SelectedEndpoint));
        if (ConnectionType == ConnectionType.CliUserJson)
        {
            UpdateHostnameFromEndpoint();
        }
    }

    partial void OnAuthorityChanged(string value)
    {
        MarkAsDirty(nameof(Authority));
    }

    partial void OnAudienceChanged(string value)
    {
        MarkAsDirty(nameof(Audience));
    }



    private void LoadEndpointsFromUserJson()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(UserJsonPath) || !File.Exists(UserJsonPath))
            {
                AvailableEndpoints = [];
                SelectedEndpoint = string.Empty;
                return;
            }

            var json = File.ReadAllText(UserJsonPath);
            var userJson = System.Text.Json.JsonSerializer.Deserialize<UserJson>(json);

            if (userJson?.Endpoints != null)
            {
                AvailableEndpoints = [.. userJson.Endpoints.Keys];

                if (!string.IsNullOrEmpty(userJson.DefaultEndpoint) && AvailableEndpoints.Contains(userJson.DefaultEndpoint))
                {
                    SelectedEndpoint = userJson.DefaultEndpoint;
                }
                else if (AvailableEndpoints.Count > 0)
                {
                    SelectedEndpoint = AvailableEndpoints[0];
                }

                // Load hostname from selected endpoint
                UpdateHostnameFromEndpoint();
            }
        }
        catch (Exception ex)
        {
            ConnectionStatus = $"Error loading user.json: {ex.Message}";
            AvailableEndpoints = [];
        }
    }

    private void UpdateHostnameFromEndpoint()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(UserJsonPath) || 
                string.IsNullOrWhiteSpace(SelectedEndpoint) ||
                !File.Exists(UserJsonPath))
            {
                return;
            }

            var envConfig = Login.LoginHelper.GetSitecoreEnvironment(UserJsonPath, SelectedEndpoint);

            if (!string.IsNullOrWhiteSpace(envConfig.Host))
            {
                Hostname = envConfig.Host;
            }
        }
        catch
        {
            // Ignore errors during hostname update
        }
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        IsTesting = true;
        ConnectionStatus = "Testing connection and transfer API access...";
        IsConnectionValid = false;

        try
        {
            var config = ToConnectionConfig();

            var connectionResult = await _connectionValidator.ValidateConnectionAsync(config);
            if (!connectionResult.IsValid)
            {
                ConnectionStatus = connectionResult.ErrorMessage ?? "Connection failed.";
                return;
            }

            var transferAccessResult = await _connectionValidator.ValidateTransferAccessAsync(config);
            if (!transferAccessResult.IsValid)
            {
                ConnectionStatus = transferAccessResult.ErrorMessage ?? "Transfer API access check failed.";
                return;
            }

            IsConnectionValid = true;
            ConnectionStatus = "Connection and transfer API access are valid.";

            if (!string.IsNullOrWhiteSpace(transferAccessResult.Hostname) && string.IsNullOrWhiteSpace(Hostname))
            {
                Hostname = transferAccessResult.Hostname;
            }

            MarkAsClean();
        }
        catch (Exception ex)
        {
            IsConnectionValid = false;
            ConnectionStatus = $"Error: {ex.Message}";
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private async Task SignInInteractiveAsync()
    {
        _signInCts?.Cancel();
        _signInCts = new CancellationTokenSource();
        var cancellationToken = _signInCts.Token;

        IsSigningIn = true;
        IsConnectionValid = false;
        ConnectionStatus = string.Empty;
        InteractiveUserCode = string.Empty;
        InteractiveVerificationUri = string.Empty;
        InteractiveStatus = "Requesting a sign-in code...";

        try
        {
            var authority = string.IsNullOrWhiteSpace(Authority) ? DeviceCodeLogin.DefaultAuthority : Authority;
            var audience = string.IsNullOrWhiteSpace(Audience) ? DeviceCodeLogin.DefaultAudience : Audience;

            var deviceAuth = await DeviceCodeLogin.RequestDeviceCodeAsync(authority, audience: audience, cancellationToken: cancellationToken);

            InteractiveUserCode = deviceAuth.UserCode;
            InteractiveVerificationUri = string.IsNullOrWhiteSpace(deviceAuth.VerificationUriComplete)
                ? deviceAuth.VerificationUri
                : deviceAuth.VerificationUriComplete;

            InteractiveStatus = DeviceCodeLogin.TryOpenBrowser(InteractiveVerificationUri)
                ? "Complete the sign-in in your browser: pick your organization and confirm the code below matches."
                : "Open the URL below in your browser, sign in and confirm the code.";

            var token = await DeviceCodeLogin.PollForTokenAsync(deviceAuth, authority, cancellationToken: cancellationToken);

            var envConfig = new EnvironmentConfiguration
            {
                Host = string.Empty,
                Authority = authority,
                Audience = audience,
                ClientId = DeviceCodeLogin.DefaultClientId,
                AccessToken = token.AccessToken,
                RefreshToken = token.RefreshToken ?? string.Empty,
                ExpiresIn = token.ExpiresIn,
                LastUpdated = DateTime.UtcNow,
                AllowWrite = true
            };

            // If the browser login was scoped to a specific environment, the token carries a tenant claim.
            if (!string.IsNullOrWhiteSpace(JwtTokenHelper.GetTenantNameFromJwt(token.AccessToken)))
            {
                envConfig.Host = JwtTokenHelper.GetInstanceUrlFromJwt(token.AccessToken).TrimEnd('/');
            }

            InteractiveLoginStore.Save(_interactiveLoginKey, envConfig);

            InteractiveUserCode = string.Empty;
            InteractiveVerificationUri = string.Empty;
            IsSignedIn = true;
            UpdateSignedInStatus(envConfig);

            if (!string.IsNullOrWhiteSpace(envConfig.Host) && string.IsNullOrWhiteSpace(Hostname))
            {
                Hostname = envConfig.Host;
            }

            await LoadEnvironmentsAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            InteractiveStatus = "Sign-in cancelled.";
            InteractiveUserCode = string.Empty;
            InteractiveVerificationUri = string.Empty;
        }
        catch (Exception ex)
        {
            InteractiveStatus = $"Sign-in failed: {ex.Message}";
            InteractiveUserCode = string.Empty;
            InteractiveVerificationUri = string.Empty;
        }
        finally
        {
            IsSigningIn = false;
        }
    }

    [RelayCommand]
    private void CancelSignIn()
    {
        _signInCts?.Cancel();
    }

    [RelayCommand]
    private void OpenVerificationUri()
    {
        DeviceCodeLogin.TryOpenBrowser(InteractiveVerificationUri);
    }

    [RelayCommand]
    private void SignOut()
    {
        _signInCts?.Cancel();
        try
        {
            InteractiveLoginStore.Remove(_interactiveLoginKey);
        }
        catch (Exception ex)
        {
            InteractiveStatus = $"Sign-out failed: {ex.Message}";
            return;
        }

        IsSignedIn = false;
        IsConnectionValid = false;
        ConnectionStatus = string.Empty;
        AvailableEnvironments = [];
        SelectedEnvironment = null;
        InteractiveStatus = "Signed out.";
    }

    [RelayCommand]
    private Task RefreshEnvironmentsAsync() => LoadEnvironmentsAsync(CancellationToken.None);

    /// <summary>
    /// Restores the signed-in state from the token store (after app start, loading a preset or
    /// switching connection type) and reloads the environment list.
    /// </summary>
    private async Task RestoreInteractiveSessionAsync()
    {
        if (IsSigningIn)
        {
            return;
        }

        EnvironmentConfiguration? stored;
        try
        {
            stored = InteractiveLoginStore.Get(_interactiveLoginKey);
        }
        catch (Exception ex)
        {
            InteractiveStatus = $"Could not read stored login: {ex.Message}";
            IsSignedIn = false;
            return;
        }

        if (stored == null || string.IsNullOrWhiteSpace(stored.AccessToken))
        {
            IsSignedIn = false;
            AvailableEnvironments = [];
            InteractiveStatus = "Not signed in.";
            return;
        }

        IsSignedIn = true;
        UpdateSignedInStatus(stored);

        if (string.IsNullOrWhiteSpace(Hostname) && !string.IsNullOrWhiteSpace(stored.Host))
        {
            Hostname = stored.Host;
        }

        await LoadEnvironmentsAsync(CancellationToken.None);
    }

    private async Task LoadEnvironmentsAsync(CancellationToken cancellationToken)
    {
        if (IsLoadingEnvironments)
        {
            return;
        }

        IsLoadingEnvironments = true;
        try
        {
            // Refreshes the access token first when it is (about to be) expired.
            var accessToken = await InteractiveLoginStore.GetValidAccessTokenAsync(_interactiveLoginKey, cancellationToken);
            var stored = InteractiveLoginStore.Get(_interactiveLoginKey);
            if (stored != null)
            {
                UpdateSignedInStatus(stored);
            }

            var environments = await CloudEnvironmentDiscovery.ListEnvironmentsAsync(accessToken, cancellationToken: cancellationToken);
            AvailableEnvironments = environments;

            if (environments.Count == 0)
            {
                InteractiveStatus += " No environments found; enter the hostname manually.";
            }
            else if (environments.Count == 1 && string.IsNullOrWhiteSpace(Hostname))
            {
                SelectedEnvironment = environments[0];
            }
            else
            {
                SelectEnvironmentMatchingHostname();
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore.
        }
        catch (Exception ex)
        {
            AvailableEnvironments = [];
            InteractiveStatus = $"Could not retrieve environments: {ex.Message} You can still enter the hostname manually.";
        }
        finally
        {
            IsLoadingEnvironments = false;
        }
    }

    private void SelectEnvironmentMatchingHostname()
    {
        var match = AvailableEnvironments.FirstOrDefault(e => HostsEqual(e.Host, Hostname));
        if (!ReferenceEquals(match, SelectedEnvironment))
        {
            SelectedEnvironment = match;
        }
    }

    private void UpdateSignedInStatus(EnvironmentConfiguration config)
    {
        var expiresAt = InteractiveLoginStore.GetExpiresAtUtc(config);
        var canRefresh = !string.IsNullOrWhiteSpace(config.RefreshToken);
        InteractiveStatus = expiresAt.HasValue
            ? $"Signed in. Access token valid until {expiresAt.Value.ToLocalTime():g}{(canRefresh ? " (auto-refresh enabled)" : string.Empty)}."
            : "Signed in.";
    }

    private static bool HostsEqual(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        string.Equals(a.Trim().TrimEnd('/'), b.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private async Task BrowseUserJsonAsync()
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".json");

            // Get the current window's handle
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSingleFileAsync();
            if (file != null)
            {
                UserJsonPath = file.Path;
            }
        }
        catch (Exception ex)
        {
            ConnectionStatus = $"Error selecting file: {ex.Message}";
        }
    }

    public ConnectionConfig ToConnectionConfig()
    {
        return new ConnectionConfig
        {
            Type = ConnectionType,
            ClientId = ClientId,
            ClientSecret = ClientSecret,
            Hostname = Hostname,
            UserJsonPath = UserJsonPath,
            SelectedEndpoint = SelectedEndpoint,
            InteractiveLoginKey = _interactiveLoginKey,
            Authority = Authority,
            Audience = Audience
        };
    }

    public void FromConnectionConfig(ConnectionConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        try
        {
            _isLoadingFromConfig = true;

            if (!_dirtyProperties.Contains(nameof(ConnectionType)))
            {
                ConnectionType = config.Type;
            }

            if (!_dirtyProperties.Contains(nameof(ClientId)))
            {
                ClientId = config.ClientId;
            }

            if (!_dirtyProperties.Contains(nameof(ClientSecret)))
            {
                ClientSecret = config.ClientSecret;
            }

            if (!_dirtyProperties.Contains(nameof(Hostname)))
            {
                Hostname = config.Hostname;
            }

            if (!_dirtyProperties.Contains(nameof(UserJsonPath)))
            {
                UserJsonPath = config.UserJsonPath;
            }

            if (!_dirtyProperties.Contains(nameof(SelectedEndpoint)))
            {
                SelectedEndpoint = config.SelectedEndpoint;
            }

            if (!_dirtyProperties.Contains(nameof(Authority)))
            {
                Authority = config.Authority;
            }

            if (!_dirtyProperties.Contains(nameof(Audience)))
            {
                Audience = config.Audience;
            }

            if (ConnectionType == ConnectionType.CliUserJson && 
                !string.IsNullOrWhiteSpace(UserJsonPath) &&
                !_dirtyProperties.Contains(nameof(UserJsonPath)))
            {
                LoadEndpointsFromUserJson();
            }
        }
        finally
        {
            _isLoadingFromConfig = false;
        }

        if (ConnectionType == ConnectionType.Interactive)
        {
            _ = RestoreInteractiveSessionAsync();
        }
    }
}
