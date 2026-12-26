using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LiveSubs.App.Services;

namespace LiveSubs.App.Controls;

/// <summary>Who made LiveSubs, and a heart that opens the page for support.</summary>
public partial class MadeBy : UserControl
{
    public const string SupportPage = "https://ko-fi.com/projectandbunny";

    public MadeBy()
    {
        InitializeComponent();
        Paint();
    }

    /// <summary>The text colour changes with the light and dark look of Windows, and the gradients must be readable on both.</summary>
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty && IsInitialized) Paint();
    }

    private void Paint()
    {
        // By brightness: contrast looks also have green or cyan text on black.
        bool onDark = Foreground is SolidColorBrush { Color: var c } && 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 128;
        Maker.Foreground = onDark ? Gradient(0x6FB1FF, 0xB794FF, 0xFF8AD0) : Gradient(0x1D5FE0, 0x7A35D6, 0xC4268C);
        Heart.Fill = onDark ? Gradient(0xFF5C8A, 0xFF4D5E) : Gradient(0xF0357A, 0xE0203A);
        SupportText.Foreground = onDark ? Gradient(0xFF7AB0, 0xFFB067) : Gradient(0xD0165F, 0xB93A08);
    }

    private static LinearGradientBrush Gradient(params int[] colors) =>
        new(new GradientStopCollection(colors.Select((c, i) => new GradientStop(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c), i / (colors.Length - 1.0)))), 0);

    private void Support_Click(object sender, RoutedEventArgs e) => Links.Open(SupportPage);
}
