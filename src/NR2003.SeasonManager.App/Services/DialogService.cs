using System.Windows;
using Microsoft.Win32;

namespace NR2003.SeasonManager.App.Services;

/// <summary>Thin wrapper so view-models never touch WPF dialogs directly (and screenshot mode can suppress them).</summary>
public sealed class DialogService
{
    public bool Suppress { get; set; }

    public string? OpenFile(string title, string filter, string? initialDir = null)
    {
        if (Suppress) return null;
        var d = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        if (!string.IsNullOrWhiteSpace(initialDir) && System.IO.Directory.Exists(initialDir)) d.InitialDirectory = initialDir;
        return d.ShowDialog() == true ? d.FileName : null;
    }

    public string? SaveFile(string title, string filter, string fileName)
    {
        if (Suppress) return null;
        var d = new SaveFileDialog { Title = title, Filter = filter, FileName = fileName };
        return d.ShowDialog() == true ? d.FileName : null;
    }

    public string? PickFolder(string title, string? initial = null)
    {
        if (Suppress) return null;
        var d = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrWhiteSpace(initial) && System.IO.Directory.Exists(initial)) d.InitialDirectory = initial;
        return d.ShowDialog() == true ? d.FolderName : null;
    }

    public bool Confirm(string title, string message)
    {
        if (Suppress) return true;
        return MessageBox.Show(Application.Current.MainWindow, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    public void Error(string title, string message)
    {
        if (Suppress) return;
        MessageBox.Show(Application.Current.MainWindow, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public void Info(string title, string message)
    {
        if (Suppress) return;
        MessageBox.Show(Application.Current.MainWindow, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
