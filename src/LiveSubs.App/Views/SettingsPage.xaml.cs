using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using LiveSubs.App.Services;
using LiveSubs.App.ViewModels;
using Microsoft.Win32;

namespace LiveSubs.App.Views;

public partial class SettingsPage : UserControl
{
    private readonly SettingsViewModel _settings;
    private readonly HistoryViewModel _history;

    public SettingsPage(Shell shell, HistoryViewModel history)
    {
        InitializeComponent();
        _history = history;
        DataContext = _settings = new SettingsViewModel(shell);
        Loaded += (_, _) => BackButton.Focus();
    }

    public event Action? BackClicked;

    /// <summary>Call when the page is left.</summary>
    public void Close() => _settings.Dispose();

    private void Back_Click(object sender, RoutedEventArgs e) => BackClicked?.Invoke();
    private void ResetPlace_Click(object sender, RoutedEventArgs e) => _settings.ResetPlace();
    private void Keys_Recording(bool on) => _settings.RecordKeys(on);

    private void ChangeModels_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder for the big files" };
        if (Directory.Exists(_settings.ModelFolder)) dialog.InitialDirectory = _settings.ModelFolder;
        var window = Window.GetWindow(this)!;
        if (dialog.ShowDialog(window) != true) return;
        if (_settings.BytesLeftBehind(dialog.FolderName) is > 0 and var bytes && !AskWindow.Ask(window, "Download the files again?",
            $"{Words.Size(bytes)} of files stay in {_settings.ModelFolder}, and LiveSubs downloads them once more into the new folder. "
            + "To avoid that, quit LiveSubs, move the files to the new folder yourself, and choose it here again.", "Use the new folder")) return;
        _settings.SetModelFolder(dialog.FolderName);
    }

    private void OpenModels_Click(object sender, RoutedEventArgs e)
    {
        var folder = _settings.ModelFolder;
        try { Directory.CreateDirectory(folder); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log.Error("No model folder", x); }
        Open(folder);
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e) => Open(Log.File);

    private async void DeleteAll_Click(object sender, RoutedEventArgs e)
    {
        if (AskWindow.Ask(Window.GetWindow(this)!, "Delete the whole history?", "Every session is deleted for good. It cannot be undone.", "Delete everything"))
            await _history.DeleteAllAsync();
    }

    private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e) => Open(e.Uri.AbsoluteUri);

    private static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception x) when (x is Win32Exception or FileNotFoundException) { Log.Error("Could not open " + target, x); }
    }
}
