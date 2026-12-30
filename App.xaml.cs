using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SitecoreContentTransfer.Services;
using SitecoreContentTransfer.ViewModels;

namespace SitecoreContentTransfer;

public partial class App : Application
{
    public static Window? MainWindow { get; private set; }

    public App()
    {
        // InitializeComponent(); // Remove this line if App.xaml doesn't exist or isn't needed
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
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

        // Create and activate main window
        MainWindow = new MainWindow(mainViewModel);
        MainWindow.Activate();
    }

    private static async Task<bool> ConfirmAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = MainWindow!.Content.XamlRoot,
            Title = title,
            Content = message,
            PrimaryButtonText = "Yes",
            CloseButtonText = "No",
            DefaultButton = ContentDialogButton.Close
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
