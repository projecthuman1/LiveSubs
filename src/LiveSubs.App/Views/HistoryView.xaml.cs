using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LiveSubs.App.Services;
using LiveSubs.App.ViewModels;
using LiveSubs.Core;
using Microsoft.Win32;

namespace LiveSubs.App.Views;

public partial class HistoryView : UserControl
{
    private const double NearEnd = 24;
    private readonly DispatcherTimer _toastEnds = new() { Interval = TimeSpan.FromSeconds(3) };
    private ExportText _exportText = ExportText.Both;
    private bool _follow = true;
    private DateTime _userScrolled;
    private ScrollViewer? _scroller;

    public HistoryView()
    {
        InitializeComponent();
        _toastEnds.Tick += (_, _) => { _toastEnds.Stop(); Toast.Visibility = Visibility.Collapsed; };
        DataContextChanged += (_, e) => { if (e.NewValue is HistoryViewModel vm) vm.Shown += OnShown; };
        // While hidden nothing is laid out, so nothing followed.
        IsVisibleChanged += (_, _) => { if (IsVisible && _follow && Vm.IsNow) Dispatcher.BeginInvoke(ToEnd, DispatcherPriority.Loaded); };
    }

    private HistoryViewModel Vm => (HistoryViewModel)DataContext;
    private ScrollViewer? Scroller => _scroller ??= Find(Lines);

    public void FocusSearch()
    {
        Search.Focus();
        Search.SelectAll();
    }

    // ---------- Following the newest line ----------

    private void OnShown(HistoryRow? line)
    {
        _follow = Vm.IsNow && line is null;
        NewestPill.Visibility = Visibility.Collapsed;
        // After the list has taken over the new lines.
        Dispatcher.BeginInvoke(() =>
        {
            if (line is not null)
            {
                Lines.SelectedItem = line;
                Lines.ScrollIntoView(line);
            }
            else if (_follow) ToEnd();
            else Scroller?.ScrollToTop();
        }, DispatcherPriority.Loaded);
    }

    private void Lines_UserScrolls(object sender, InputEventArgs e) => _userScrolled = DateTime.UtcNow;

    private void Lines_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!Vm.IsNow) return;
        var atEnd = e.VerticalOffset >= e.ExtentHeight - e.ViewportHeight - NearEnd;
        // Lines that arrive or grow change the height too; only scrolling by hand moves up without that. While the list scrolls
        // it also corrects its guess of the height, hence the look at the mouse and keyboard.
        var byHand = e is { ExtentHeightChange: 0, ViewportHeightChange: 0 } || DateTime.UtcNow - _userScrolled < TimeSpan.FromSeconds(1);
        if (atEnd) _follow = true;
        else if (e.VerticalChange < 0 && byHand) _follow = false;
        else if (_follow) ToEnd();
        NewestPill.Visibility = _follow ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ToEnd() => Scroller?.ScrollToEnd();

    private void Newest_Click(object sender, RoutedEventArgs e)
    {
        _follow = true;
        _userScrolled = default;
        ToEnd();
        Lines.Focus();
    }

    private static ScrollViewer? Find(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? Find(child)) is { } found) return found;
        }
        return null;
    }

    // ---------- Copy ----------

    private IReadOnlyList<HistoryRow> Chosen()
    {
        // SelectedItems is in the order of clicking.
        var chosen = Lines.SelectedItems.Cast<HistoryRow>().ToHashSet();
        return [.. Vm.Rows.Where(chosen.Contains)];
    }

    private void CopyRow_Click(object sender, RoutedEventArgs e) => Copy(((HistoryRow)((FrameworkElement)sender).DataContext).CopyText);
    private void CopyAll_Click(object sender, RoutedEventArgs e) => Copy(HistoryViewModel.TextOf(Vm.Rows));
    private void CopySelected_Click(object sender, RoutedEventArgs e) => Copy(HistoryViewModel.TextOf(Chosen()));
    private void CopySelected_Executed(object sender, ExecutedRoutedEventArgs e) => Copy(HistoryViewModel.TextOf(Chosen()));
    private void CopySelected_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = Lines.SelectedItem is not null;
    private void CopyTranslation_Click(object sender, RoutedEventArgs e) => Copy(string.Join(Environment.NewLine, Chosen().Select(r => r.Translation)));
    private void CopyOriginal_Click(object sender, RoutedEventArgs e) => Copy(string.Join(Environment.NewLine, Chosen().Select(r => r.Original)));

    private void Copy(string text)
    {
        if (text.Length == 0) return;
        try
        {
            Clipboard.SetDataObject(text, copy: true);
            ShowToast("Copied");
        }
        catch (COMException) { ShowToast("Another program is using the clipboard. Please try again."); }
    }

    private void LineMenu_Opened(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        foreach (var item in menu.Items.OfType<MenuItem>()) item.IsEnabled = Lines.SelectedItem is not null;
        GoTo.Visibility = GoToLine.Visibility = Vm.Query.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void GoTo_Click(object sender, RoutedEventArgs e)
    {
        if (Lines.SelectedItem is HistoryRow row) Vm.ShowInSession(row);
    }

    // ---------- Export and delete ----------

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var menu = ExportButton.ContextMenu!;
        menu.PlacementTarget = ExportButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ExportText_Click(object sender, RoutedEventArgs e)
    {
        _exportText = Enum.Parse<ExportText>((string)((MenuItem)sender).Tag);
        foreach (var item in (MenuItem[])[WithBoth, WithTranslation, WithOriginal]) item.IsChecked = ReferenceEquals(item, sender);
    }

    private async void ExportAs_Click(object sender, RoutedEventArgs e)
    {
        var format = Enum.Parse<ExportFormat>((string)((MenuItem)sender).Tag);
        var started = Vm.Selected.Info?.Started ?? Vm.Rows[0].At;
        var (extension, name) = format switch
        {
            ExportFormat.Srt => ("srt", "Subtitles"),
            ExportFormat.Csv => ("csv", "Table"),
            _ => ("txt", "Text"),
        };
        var dialog = new SaveFileDialog { FileName = $"LiveSubs {started:yyyy-MM-dd HH.mm}.{extension}", Filter = $"{name}|*.{extension}", DefaultExt = extension, AddExtension = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            await Vm.ExportAsync(format, _exportText, dialog.FileName);
            ShowToast("Saved as " + Path.GetFileName(dialog.FileName));
        }
        catch (Exception x)
        {
            Log.Error("Could not export", x);
            ShowToast("Could not save the file. Try another folder.");
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var what = Vm.IsNow ? "all lines under Now" : $"the session “{Vm.Title}”";
        if (!AskWindow.Ask(Window.GetWindow(this)!, "Delete these lines?", $"This deletes {what} for good. It cannot be undone.", "Delete")) return;
        try
        {
            await Vm.DeleteShownAsync();
            ShowToast("Deleted");
        }
        catch (Exception x)
        {
            Log.Error("Could not delete", x);
            ShowToast("Could not delete. Please try again.");
        }
    }

    private void Search_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Vm.Query.Length > 0) Vm.Query = "";
        else if (e.Key == Key.Down && Lines.Items.Count > 0) Lines.Focus();
        else return;
        e.Handled = true;
    }

    private void ShowToast(string text)
    {
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        _toastEnds.Stop();
        _toastEnds.Start();
    }
}
