using System.Threading.Tasks;
using System.Windows;
using SitecoreContentTransfer.Services;
using SitecoreContentTransfer.ViewModels;

namespace SitecoreContentTransfer;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Initialize services
        var tokenService = new TokenService();
        var connectionValidator = new ConnectionValidator(tokenService);
        var configService = new ConfigService();
        var transferApiClient = new ContentTransferApiClient(tokenService);

        // Initialize ViewModels
        var sourceConnectionViewModel = new ConnectionViewModel(connectionValidator, "source");
        var targetConnectionViewModel = new ConnectionViewModel(connectionValidator, "target");

        var mainViewModel = new MainViewModel(
            configService,
            transferApiClient,
            sourceConnectionViewModel,
            targetConnectionViewModel,
            ConfirmAsync);

        MainWindow = new MainWindow { DataContext = mainViewModel };
        MainWindow.Show();

        await mainViewModel.InitializeAsync();
    }

    private Task<bool> ConfirmAsync(string title, string message)
    {
        // "No" is the default button, so just pressing Enter never deletes anything.
        var answer = MessageBox.Show(
            MainWindow!,
            message,
            title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        return Task.FromResult(answer == MessageBoxResult.Yes);
    }
}
