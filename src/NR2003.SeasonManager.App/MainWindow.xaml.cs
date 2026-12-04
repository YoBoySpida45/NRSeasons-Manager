using System.Windows;
using NR2003.SeasonManager.Infrastructure.Services;

namespace NR2003.SeasonManager.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Closing += (_, _) => SavePlacement();
    }

    public void RestorePlacement(WindowPlacement p)
    {
        if (p.Width >= MinWidth && p.Height >= MinHeight) { Width = p.Width; Height = p.Height; }
        if (!double.IsNaN(p.Left) && !double.IsNaN(p.Top))
        {
            // only restore a position that is still on a visible screen
            var vl = SystemParameters.VirtualScreenLeft; var vt = SystemParameters.VirtualScreenTop;
            if (p.Left >= vl - 50 && p.Top >= vt - 10 && p.Left < vl + SystemParameters.VirtualScreenWidth - 100 && p.Top < vt + SystemParameters.VirtualScreenHeight - 100)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = p.Left; Top = p.Top;
            }
        }
        if (p.Maximized) WindowState = WindowState.Maximized;
    }

    private void SavePlacement()
    {
        if (App.Services is null || Tag as string == "selftest") return;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        App.Services.Settings.Update(s => s.Window = new WindowPlacement { Left = b.Left, Top = b.Top, Width = b.Width, Height = b.Height, Maximized = WindowState == WindowState.Maximized });
    }
}
