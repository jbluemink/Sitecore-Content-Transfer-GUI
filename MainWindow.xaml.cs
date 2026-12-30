using System;
using System.Windows;

namespace SitecoreContentTransfer;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        CenterWithinScreen();
    }

    /// <summary>
    /// Centers the window and makes it smaller when it does not fit on the screen. All sizes are in
    /// device-independent units, so this also works on a laptop with a display scaling of 300%.
    /// </summary>
    private void CenterWithinScreen()
    {
        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(Width, workArea.Width);
        Height = Math.Min(Height, workArea.Height);
        Left = workArea.Left + (workArea.Width - Width) / 2;
        Top = workArea.Top + (workArea.Height - Height) / 2;
    }
}
