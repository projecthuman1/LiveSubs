using System.IO;
using System.Windows;
using LiveSubs.App.Services;
using LiveSubs.App.ViewModels;
using LiveSubs.Core;
using Microsoft.Win32;

namespace LiveSubs.App;

/// <summary>At the first start: choose the languages and get the files. Later: only get files that turn out to be missing.</summary>
public partial class SetupWindow : Window
{
    private readonly Shell _shell;
    private readonly SetupViewModel _setup;
    private readonly bool _isFirstStart;
    private readonly CancellationToken _ends;

    /// <summary>For the first start.</summary>
    public SetupWindow(Shell shell) : this(shell, isFirstStart: true, null, CancellationToken.None) { }

    /// <summary>For files that are missing when the user presses Start.</summary>
    /// <param name="ends">Closes the window, because something else is wanted by now.</param>
    public SetupWindow(Shell shell, NeededFiles needed, CancellationToken ends) : this(shell, isFirstStart: false, needed, ends) { }

    private SetupWindow(Shell shell, bool isFirstStart, NeededFiles? needed, CancellationToken ends)
    {
        (_shell, _isFirstStart, _ends) = (shell, isFirstStart, ends);
        ThemeMode = Theme.Mode;
        InitializeComponent();

        // The files the engines asked for are known already; after that it has to look again.
        _setup = new SetupViewModel(async ct =>
        {
            if (needed is { } known) { needed = null; return known; }
            return await shell.Host.NeededAsync(EngineWish.Of(shell.Settings), ct);
        }, SetupViewModel.FreeSpace);
        DataContext = _setup;

        if (isFirstStart)
        {
            (FromPicker.Items, FromPicker.SelectedKey) = (Choices.From, Choices.FromKey(shell.Settings));
            (ToPicker.Items, ToPicker.SelectedKey) = (Choices.To, shell.Settings.To);
            FromPicker.Picked += OnLanguage;
            ToPicker.Picked += OnLanguage;
        }
        else
        {
            ShowReason();
            _setup.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SetupViewModel.Files)) ShowReason(); };
            LanguageRow.Visibility = Visibility.Collapsed;
            FilesTitle.Text = "Files";
        }
        Loaded += (_, _) => _ = LookAsync();
        Closed += (_, _) => _setup.Dispose();
    }

    /// <summary>True when everything is there.</summary>
    public bool Run()
    {
        if (_ends.IsCancellationRequested) return false;
        using var closing = _ends.Register(() => Dispatcher.BeginInvoke(Close));
        return ShowDialog() == true;
    }

    private void ShowReason()
    {
        var onlyCheck = _setup.Files.Count > 0 && _setup.Files.All(f => f.IsReady || f.IsUnchecked);
        Heading.Text = onlyCheck ? "One moment" : "A download is needed";
        Intro.Text = onlyCheck ? "The files are already in this folder. LiveSubs checks them once and then goes on by itself."
            : $"For {Languages.NameOf(_shell.Settings.From)} to {Languages.NameOf(_shell.Settings.To)}, LiveSubs needs a few more files. This happens only once.";
    }

    private async Task LookAsync()
    {
        await _setup.LookAsync();
        GoOnWhenReady();
    }

    /// <summary>When the user is waiting for the subtitles, one more click would only be in the way.</summary>
    private void GoOnWhenReady()
    {
        if (!_isFirstStart && _setup.IsReady && IsVisible) DialogResult = true;
    }

    private void OnLanguage(object? sender, EventArgs e)
    {
        _shell.Change(s =>
        {
            Choices.SetFrom(s, FromPicker.SelectedKey!);
            s.To = ToPicker.SelectedKey!;
        });
        _ = LookAsync();
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder for the big files" };
        if (Directory.Exists(_setup.Folder)) dialog.InitialDirectory = _setup.Folder;
        if (dialog.ShowDialog(this) != true) return;
        _shell.Change(s => s.ModelFolder = dialog.FolderName);
        _ = LookAsync();
    }

    private async void Go_Click(object sender, RoutedEventArgs e)
    {
        if (_setup.IsDownloading) { _setup.Pause(); return; }
        if (!_setup.IsReady)
        {
            await _setup.DownloadAsync();
            GoOnWhenReady();
            return;
        }
        if (_isFirstStart) _shell.Change(s => s.SetupDone = true);
        DialogResult = true;
    }
}
