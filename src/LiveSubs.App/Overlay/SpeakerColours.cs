using System.Windows.Media;

namespace LiveSubs.App.Overlay;

/// <summary>A colour for everybody who speaks. The first person has the colours chosen in the settings, the others get the ones
/// that subtitles on television use, yellow and light blue first. Colours like the chosen ones are left out.</summary>
/// <param name="Translation">The colour chosen for the translation.</param>
/// <param name="Original">The colour chosen for the original.</param>
public readonly record struct SpeakerColours(Color Translation, Color Original)
{
    /// <summary>Nearer than this (0-442), two colours look alike.</summary>
    private const double Alike = 70;

    // On the subtitles, and the same hue for the window, where it must be visible on white as well as on black.
    private static readonly (Color Text, Color Mark) White = (Rgb(0xFFFFFF), Rgb(0x8E959C));
    private static readonly (Color Text, Color Mark)[] Palette =
    [
        (Rgb(0xFFE066), Rgb(0xD9A300)), (Rgb(0x7FD6FF), Rgb(0x2A95D6)), (Rgb(0x8CE99A), Rgb(0x35A853)), (Rgb(0xFF9CCB), Rgb(0xE0559A)),
        (Rgb(0xFF9A4D), Rgb(0xE2661A)), (Rgb(0xB79CFF), Rgb(0x8E63E0)), (Rgb(0x4FE0C8), Rgb(0x129E8A)),
    ];

    /// <summary>For the translation on the screen.</summary>
    public Color OfTranslation(int speaker) => speaker <= 1 ? Translation : Other(speaker).Text;

    /// <summary>For the original, which is a little quieter.</summary>
    public Color OfOriginal(int speaker) => speaker <= 1 ? Original : Dimmed(Other(speaker).Text);

    /// <summary>For the history in the window.</summary>
    public Color Mark(int speaker) => (speaker <= 1 ? First : Other(speaker)).Mark;

    /// <summary>What the chosen colour of the translation comes nearest to.</summary>
    private (Color Text, Color Mark) First
    {
        get
        {
            var chosen = Translation;
            return IsGrey(chosen) ? White : Palette.MinBy(p => Distance(p.Text, chosen));
        }
    }

    private (Color Text, Color Mark) Other(int speaker)
    {
        var (translation, original, first) = (Translation, Original, First);
        // White comes last: a sentence nobody is known for has it often enough.
        var free = Palette.Append(White).Where(p => p != first && Distance(p.Text, translation) >= Alike && Distance(p.Text, original) >= Alike).ToArray();
        return free[(speaker - 2) % free.Length];
    }

    private static bool IsGrey(Color c) => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) < 40;
    private static double Distance(Color a, Color b) => Math.Sqrt(Math.Pow(a.R - b.R, 2) + Math.Pow(a.G - b.G, 2) + Math.Pow(a.B - b.B, 2));
    private static Color Dimmed(Color c) => Color.FromRgb((byte)(c.R * 0.82), (byte)(c.G * 0.82), (byte)(c.B * 0.82));
    private static Color Rgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
