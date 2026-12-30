using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SitecoreContentTransfer.ViewModels;

namespace SitecoreContentTransfer;

public partial class MainView : UserControl
{
    /// <summary>When the settings are narrower than this, the target is placed below the source.</summary>
    private const double SideBySideWidth = 560;

    private string _shownLog = string.Empty;

    public MainView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnSettingsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ConnectionsGrid.Columns = e.NewSize.Width < SideBySideWidth ? 1 : 2;
    }

    /// <summary>
    /// The mouse wheel changes the value of a combo box that has the focus. While scrolling through the
    /// settings that would silently select another merge strategy, so the wheel only scrolls here.
    /// </summary>
    private void OnSettingsPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.FocusedElement is ComboBox { IsDropDownOpen: false })
        {
            e.Handled = true;
            ((ScrollViewer)sender).RaiseEvent(
                new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
        }
    }

    private void OnSavePresetAsClick(object sender, RoutedEventArgs e)
    {
        SavePresetPopup.IsOpen = true;
    }

    private void OnSavePresetPopupOpened(object? sender, EventArgs e)
    {
        PresetNameTextBox.Focus();
    }

    private void OnSavePresetPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SavePresetPopup.IsOpen = false;
        }
    }

    private void OnSavePresetClick(object sender, RoutedEventArgs e)
    {
        // The command of the button does the saving.
        SavePresetPopup.IsOpen = false;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainViewModel oldViewModel)
        {
            oldViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        if (e.NewValue is MainViewModel newViewModel)
        {
            newViewModel.PropertyChanged += OnViewModelPropertyChanged;
            ShowLog(newViewModel.TransferLog);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.TransferLog) && sender is MainViewModel viewModel)
        {
            ShowLog(viewModel.TransferLog);
        }
    }

    /// <summary>
    /// Adds only the new lines to the log, which keeps the selection and the scroll position. The log
    /// follows the last line, unless the user has scrolled up to read something.
    /// </summary>
    private void ShowLog(string log)
    {
        var isAtEnd = TransferLogTextBox.VerticalOffset + TransferLogTextBox.ViewportHeight >= TransferLogTextBox.ExtentHeight - 2;

        if (log.StartsWith(_shownLog, StringComparison.Ordinal))
        {
            TransferLogTextBox.AppendText(log[_shownLog.Length..]);
        }
        else
        {
            TransferLogTextBox.Text = log;
        }

        _shownLog = log;

        if (isAtEnd)
        {
            TransferLogTextBox.ScrollToEnd();
        }
    }
}
