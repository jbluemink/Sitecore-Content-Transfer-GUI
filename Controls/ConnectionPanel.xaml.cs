using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using SitecoreContentTransfer.ViewModels;

namespace SitecoreContentTransfer.Controls;

/// <summary>Settings of one side of the transfer. The data context is a <see cref="ConnectionViewModel"/>.</summary>
public partial class ConnectionPanel : UserControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(
            nameof(Title),
            typeof(string),
            typeof(ConnectionPanel),
            new PropertyMetadata("Connection"));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public ConnectionPanel()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    // WPF does not support data binding for the password of a PasswordBox, so it is copied in both directions here.

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ConnectionViewModel oldViewModel)
        {
            oldViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        if (e.NewValue is ConnectionViewModel newViewModel)
        {
            newViewModel.PropertyChanged += OnViewModelPropertyChanged;
            ShowClientSecret(newViewModel);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectionViewModel.ClientSecret) && sender is ConnectionViewModel viewModel)
        {
            ShowClientSecret(viewModel);
        }
    }

    private void ShowClientSecret(ConnectionViewModel viewModel)
    {
        // Setting the same password again would move the cursor to the start while typing.
        if (ClientSecretBox.Password != viewModel.ClientSecret)
        {
            ClientSecretBox.Password = viewModel.ClientSecret;
        }
    }

    private void OnClientSecretChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is ConnectionViewModel viewModel)
        {
            viewModel.ClientSecret = ClientSecretBox.Password;
        }
    }
}
