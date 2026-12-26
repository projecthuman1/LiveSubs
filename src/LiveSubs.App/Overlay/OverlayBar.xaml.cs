using System.Windows;
using System.Windows.Controls;

namespace LiveSubs.App.Overlay;

/// <summary>The small tool bar over the unlocked subtitles. It also shows the short note after locking.</summary>
public partial class OverlayBar : UserControl
{
    public event Action? LockClicked, OriginalClicked, SmallerClicked, BiggerClicked, HideClicked;

    public OverlayBar()
    {
        InitializeComponent();
        LockButton.Click += (_, _) => LockClicked?.Invoke();
        OriginalButton.Click += (_, _) => OriginalClicked?.Invoke();
        SmallerButton.Click += (_, _) => SmallerClicked?.Invoke();
        BiggerButton.Click += (_, _) => BiggerClicked?.Invoke();
        HideButton.Click += (_, _) => HideClicked?.Invoke();
    }

    public void SetState(bool showOriginal, string lockKey, string showHideKey)
    {
        OriginalButton.IsChecked = showOriginal;
        LockButton.ToolTip = WithKey("Keep the subtitles here and let clicks go through", lockKey);
        HideButton.ToolTip = WithKey("Hide the subtitles", showHideKey);
    }

    /// <summary>Shows a note in place of the buttons; null brings the buttons back.</summary>
    public void SetMessage(string? text)
    {
        Message.Text = text ?? "";
        Message.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        Tools.Visibility = text is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string WithKey(string text, string key) => key.Length == 0 ? text : $"{text} ({key})";
}
