using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveSubs.App.Overlay;
using LiveSubs.Core;
using LiveSubs.Core.Pipeline;
using Xunit;

namespace LiveSubs.Tests.Overlay;

/// <summary>Draws the subtitles into a picture and looks at where the pixels are.</summary>
public class SubtitleViewTests
{
    private const int TextWidth = 1000;

    [Theory]
    [InlineData(SubtitleLook.YouTube)]
    [InlineData(SubtitleLook.Movie)]
    public void Left_edge_stays_while_a_line_grows_and_when_it_is_finished(SubtitleLook look) => OnUiThread(() =>
    {
        var view = View(look);
        view.SetText("Wir", "We", true);
        int left = Ink(view).Left;
        view.SetText("Wir gehen jetzt", "We are going", true);
        Assert.Equal(left, Ink(view).Left);
        view.SetText("Wir gehen jetzt.", "We are going now.", false);
        Assert.Equal(left, Ink(view).Left);
        view.SetText("Wir gehen jetzt.", "We're going now.", false);    // a late, better translation
        Assert.Equal(left, Ink(view).Left);

        view.SetText("Gut.", "Good.", false, id: 2);
        Assert.InRange(Ink(view).Left, left - 3, left + 3);         // all begin in the same place

        view = View(look);
        view.SetText("Gut.", "Good.", false);       // but text that only comes complete is centred
        var whole = Ink(view);
        Assert.InRange((whole.Left + whole.Right) / 2.0, view.Width / 2 - 4, view.Width / 2 + 4);
    });

    [Fact]
    public void Everybody_has_a_colour_and_a_change_of_colour_moves_nothing() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.Movie);
        PresenterFrame Frame(int now, int before) => new("Hallo", "Hello there", true, false) { Id = 2, Speaker = now, Earlier = [new(1, "Good evening") { Speaker = before }] };
        view.SetText(Frame(1, 1));
        var place = Ink(view);
        Assert.False(HasYellow(view));
        view.SetText(Frame(2, 1));
        Assert.True(HasYellow(view));
        Assert.Equal(place, Ink(view));
        view.SetText(Frame(1, 2));
        Assert.True(HasYellow(view));
        view.SetText(Frame(0, 1));
        Assert.False(HasYellow(view));

        static bool HasYellow(SubtitleView view)
        {
            var (pixels, _) = Pixels(view);
            for (int i = 0; i < pixels.Length; i += 4) if (pixels[i + 2] > 200 && pixels[i + 2] - pixels[i] > 100) return true;
            return false;
        }
    });

    [Fact]
    public void Colours_of_speakers_differ_from_each_other_whatever_the_first_one_is()
    {
        string[] usual = ["#FFFFFF", "#D0D0D0", "#FFE066", "#8CE99A", "#7FD6FF", "#FFB3C7"];
        foreach (var first in usual.Concat(["#123456", "#FFFF00", "#FF0000", "#000000"]))
            foreach (var original in usual)
            {
                Color one = (Color)ColorConverter.ConvertFromString(first), other = (Color)ColorConverter.ConvertFromString(original);
                var colours = new SpeakerColours(one, other);
                Assert.Equal((one, other), (colours.OfTranslation(0), colours.OfOriginal(0)));
                Assert.Equal((one, other), (colours.OfTranslation(1), colours.OfOriginal(1)));
                Assert.Equal(6, Enumerable.Range(1, 6).Select(colours.OfTranslation).Distinct().Count());
                Assert.Equal(6, Enumerable.Range(1, 6).Select(colours.Mark).Distinct().Count());
                Assert.DoesNotContain(other, Enumerable.Range(2, 7).SelectMany(n => new[] { colours.OfTranslation(n), colours.OfOriginal(n) }));
            }
        Assert.Equal(8, Enumerable.Range(1, 8).Select(new SpeakerColours(Colors.White, Colors.LightGray).Mark).Distinct().Count());
        var style = SubtitleStyle.Create(new AppSettings { SpeakerColors = false }, 40);
        Assert.Equal(style.TextColor, style.ColorOf(false, 2));
        Assert.Equal(style.OriginalColor, style.ColorOf(true, 2));
    }

    [Fact]
    public void Right_to_left_text_keeps_its_right_edge() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.YouTube, to: "ar");
        view.SetText("", "مرحبا", true);
        var first = Ink(view);
        view.SetText("", "مرحبا بكم في", true);
        var second = Ink(view);
        Assert.Equal(first.Right, second.Right);
        Assert.True(second.Left < first.Left - 20);
        Assert.InRange(second.Right, view.Width - 2, view.Width);
        view.SetText("", "مرحبا", true, id: 2, (1, "مرحبا بكم في"));
        Assert.Equal(first.Right, Ink(view).Right);
        Assert.True(Ink(view).Top < first.Top - 60);
    });

    [Fact]
    public void A_second_line_comes_under_the_first_and_moves_nothing() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.YouTube);
        view.SetText("", "One line", true);
        var one = Ink(view);
        view.SetText("", string.Join(' ', Enumerable.Repeat("several words", 7)), true);
        var two = Ink(view);
        Assert.Equal(one.Top, two.Top);
        Assert.InRange(two.Bottom, one.Bottom + 40, view.Height);
        Assert.InRange(two.Right, 0, view.Width);
    });

    [Fact]
    public void Original_does_not_move_when_the_translation_arrives() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.YouTube);
        view.SetText("Wir gehen", "", true);
        int top = Ink(view).Top;
        view.SetText("Wir gehen", "We go", true);
        Assert.Equal(top, Ink(view).Top);
    });

    [Theory]
    [InlineData("Hello مرحبا", false)]
    [InlineData("12: مرحبا", true)]
    [InlineData("- שלום", true)]
    [InlineData("皆さん", false)]
    [InlineData("...", false)]
    public void Direction_follows_the_first_letter(string text, bool rightToLeft) =>
        Assert.Equal(rightToLeft, SubtitleView.IsRightToLeft(text));

    [Fact]
    public void A_line_with_only_a_number_stands_on_the_side_of_its_sentence() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.Movie, "ar");
        string text = "مرحبا";
        while (view.AllLines(text + " مرحبا", []).Count == 1) text += " مرحبا";
        view.SetText("", text, true);
        view.SetText("", text + " 1234567", true);
        Assert.Equal([text, "1234567"], view.AllLines(text + " 1234567", [text]));
        Assert.True(Ink(view, from: (int)view.Height - 60).Left > TextWidth / 2);
    });

    [Fact]
    public void Broken_colours_and_languages_fall_back() => OnUiThread(() =>
    {
        var style = SubtitleStyle.Create(new AppSettings { TextColor = "nonsense", From = "auto", To = "??" }, 40);
        Assert.Equal(Colors.White, style.TextColor);
        Assert.NotNull(style.Culture(true));
        Assert.NotNull(style.Culture(false));
    });

    private static readonly (long, string) Before = (1, "Where have you been?");

    [Fact]
    public void Earlier_sentence_moves_up_and_the_live_one_keeps_its_place() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.YouTube);
        view.SetText("", "Where have you been?", true);
        var alone = Ink(view);
        view.SetText("", "At home", true, id: 2, Before);
        var both = Ink(view);
        Assert.Equal((alone.Left, alone.Bottom), (both.Left, both.Bottom));     // both at the same edge
        Assert.True(both.Top < alone.Top - 60);
        view.SetText("", "At home", true, id: 2);
        Assert.Equal(alone.Top, Ink(view).Top);
    });

    [Fact]
    public void Earlier_sentence_stays_where_it_is_whatever_the_live_one_does() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.YouTube);
        string twoLines = string.Join(' ', Enumerable.Repeat("several words", 7));
        view.SetText("", "At home", true, id: 2, Before);
        int first = Ink(view).Top;
        view.SetText("", twoLines, true, id: 2, Before);
        Assert.Equal(first, Ink(view).Top);
        view.SetText("", "At home.", false, id: 2, Before);                     // the final is shorter
        Assert.Equal(first, Ink(view).Top);
        view.SetText("", "", false, id: 0, Before);                             // taken back
        Assert.Equal(first, Ink(view).Top);
    });

    [Fact]
    public void The_tallest_block_stays_inside() => OnUiThread(() =>
    {
        foreach (var look in Enum.GetValues<SubtitleLook>())
        {
            var view = View(look);
            const string text = "We still have a problem with the plan, and nobody knows who is going to pay.";
            view.SetText(text, text, true, id: 3, (1, text));
            var ink = Ink(view);
            Assert.InRange(ink.Top, look == SubtitleLook.YouTube ? 0 : 1, 14);
            Assert.InRange(ink.Bottom, view.Height - 14, view.Height);
        }
    });

    [Fact]
    public void Without_room_above_only_the_live_sentence_is_drawn() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.YouTube, room: false);
        view.SetText("", "At home", true, id: 2);
        var alone = Ink(view);
        view.SetText("", "At home", true, id: 2, Before);
        Assert.Equal(alone, Ink(view));
    });

    [Fact]
    public void A_whole_answer_joins_the_edge_of_the_sentence_above() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.YouTube);
        view.SetText("", "Where have you been?", true);
        int left = Ink(view).Left;
        view.SetText("", "Yes.", false, id: 2, Before);
        Assert.Equal(left, Ink(view).Left);
        view.SetText("", "Yes.", false, id: 2);
        Assert.Equal(left, Ink(view).Left);     // does not jump to the middle when the one above goes
        view.SetText("", "No.", false, id: 3);
        Assert.Equal(left, Ink(view).Left);
    });

    [Fact]
    public void A_whole_answer_does_not_jump_sideways_when_it_moves_up() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.YouTube);
        view.SetText("", "Yes, of course I do.", false);
        var alone = Ink(view);
        Assert.True(alone.Left > 100);
        view.SetText("", "So", true, id: 2, (1, "Yes, of course I do."));
        var both = Ink(view);
        Assert.Equal((0, alone.Right), (both.Left, both.Right));       // the growing one begins at the edge
        view.SetText("", "", false, id: 0, (1, "Yes, of course I do."));
        Assert.Equal((alone.Left, alone.Right), (Ink(view).Left, Ink(view).Right));
    });

    [Fact]
    public void Lines_are_counted_as_they_are_drawn() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.YouTube);
        Assert.Equal(["One line"], view.AllLines("One line", []));
        Assert.Equal(2, view.AllLines(string.Join(' ', Enumerable.Repeat("several words", 5)), []).Count);
        Assert.True(view.AllLines(string.Join(' ', Enumerable.Repeat("several words", 15)), []).Count > 2);
    });

    /// <summary>To look at: goes to the folder in LIVESUBS_PICTURES, else next to the test program.</summary>
    [Theory]
    [InlineData(SubtitleLook.YouTube, true)]
    [InlineData(SubtitleLook.YouTube, false)]
    [InlineData(SubtitleLook.Movie, true)]
    [InlineData(SubtitleLook.Movie, false)]
    public void Pictures(SubtitleLook look, bool original) => OnUiThread(() =>
    {
        const string ask = "Where have you been all this time?", home = "At home.", longer = "We still have a problem with the implementation, and nobody knows who is going to pay.";
        var folder = Environment.GetEnvironmentVariable("LIVESUBS_PICTURES") ?? Path.Combine(AppContext.BaseDirectory, "pictures");
        Directory.CreateDirectory(folder);
        Draw("1 one earlier", "Zu Hause. Wo soll ich denn sonst", "At home. Where else", true, (1, ask));
        Draw("2 two earlier", "Das glaube ich dir nicht", "I don't believe", true, (1, ask), (2, home));
        Draw("3 long earlier", "Das habe ich Ihnen gerade erklärt, wenn Sie zugehört hätten", "I just explained that to you, if you had been listening", true, (1, longer));
        Draw("4 long earlier and long live", "zugehört hätten, dann wüssten Sie das jetzt auch", longer, true, (1, longer));
        Draw("5 translation is late", "Das glaube ich", "", true, (1, ask));
        Draw("6 alone", "Das glaube ich dir nicht.", "I don't believe you.", false);
        Draw("7 all complete", "Doch.", "Yes, you do.", false, (1, "No, I don't."));

        void Draw(string name, string de, string en, bool growing, params (long, string)[] earlier)
        {
            // A screen of 1920 x 1080, 59 % wide.
            var style = SubtitleStyle.Create(new AppSettings { Look = look, ShowOriginal = original }, 48.6);
            var view = new SubtitleView { Width = Math.Ceiling(1133 + 2 * style.PadX), Height = Math.Ceiling(style.MaxHeight + style.EarlierHeight) };
            view.SetStyle(style, 1133, true);
            foreach (var (id, text) in earlier) view.SetText("", text, growing, id);
            view.SetText(original ? de : "", en, growing, 9, earlier);
            view.Measure(new Size(view.Width, view.Height));
            view.Arrange(new Rect(0, 0, view.Width, view.Height));
            var picture = new RenderTargetBitmap((int)view.Width, (int)view.Height, 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (var draw = back.RenderOpen())
                draw.DrawRectangle(new LinearGradientBrush(Color.FromRgb(150, 140, 125), Color.FromRgb(95, 110, 120), 20), null, new Rect(0, 0, view.Width, view.Height));
            picture.Render(back);
            picture.Render(view);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
            using var file = File.Create(Path.Combine(folder, $"{look} {(original ? "with" : "without")} original {name}.png"));
            png.Save(file);
        }
    });

    private static SubtitleView View(SubtitleLook look, string to = "en", bool room = true)
    {
        var style = SubtitleStyle.Create(new AppSettings { Look = look, To = to }, 48);
        double height = style.MaxHeight + (room ? style.EarlierHeight : 0);
        var view = new SubtitleView { Width = Math.Ceiling(TextWidth + 2 * style.PadX), Height = Math.Ceiling(height) };
        view.SetStyle(style, TextWidth, room);
        return view;
    }

    private static (byte[] Pixels, int Width) Pixels(SubtitleView view)
    {
        view.Measure(new Size(view.Width, view.Height));
        view.Arrange(new Rect(0, 0, view.Width, view.Height));
        view.UpdateLayout();
        int width = (int)view.Width, height = (int)view.Height;
        var picture = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(view);
        var pixels = new byte[width * height * 4];
        picture.CopyPixels(pixels, width * 4, 0);
        return (pixels, width);
    }

    private static (int Left, int Top, int Right, int Bottom) Ink(SubtitleView view, int from = 0)
    {
        var (pixels, width) = Pixels(view);
        int height = pixels.Length / 4 / width;
        int left = width, top = height, right = 0, bottom = 0;
        for (int y = from; y < height; y++)
            for (int x = 0; x < width; x++)
                if (pixels[(y * width + x) * 4 + 3] > 100)
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x + 1), Math.Max(bottom, y + 1));
        return (left, top, right, bottom);
    }

    private static void OnUiThread(Action test)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }
}

file static class Frames
{
    public static void SetText(this SubtitleView view, string original, string translation, bool growing, long id = 1, params (long Id, string Text)[] earlier) =>
        view.SetText(new PresenterFrame(original, translation, true, growing) { Id = id, Earlier = earlier.Select(e => new EarlierSentence(e.Id, e.Text)).ToList() });
}
