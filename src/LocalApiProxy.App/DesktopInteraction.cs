using System.Diagnostics;
using System.Windows;
using LocalApiProxy.App.ViewModels;
using LocalApiProxy.Core;
using Microsoft.Win32;

namespace LocalApiProxy.App;

internal sealed class DesktopInteraction : IDesktopInteraction
{
    public ProxyProfile? Edit(ProxyProfile? profile, IReadOnlyList<ProxyProfile> all)
    {
        var window = new ProfileEditorWindow(new ProfileEditorViewModel(profile, all))
            { Owner = Application.Current.MainWindow };
        return window.ShowDialog() == true ? window.Result : null;
    }

    public bool Confirm(string title, string message)
    {
        return MessageBox.Show(Application.Current.MainWindow,
                   message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) ==
               MessageBoxResult.Yes;
    }

    public string? ChooseSaveFile(string title, string filename, string filter)
    {
        var dialog = new SaveFileDialog { Title = title, FileName = filename, Filter = filter, OverwritePrompt = true };
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
    }

    public void Copy(string text)
    {
        Clipboard.SetText(text);
    }

    public void Open(Uri uri)
    {
        if (!uri.IsLoopback || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("Only a local proxy URL can be opened.");
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}
