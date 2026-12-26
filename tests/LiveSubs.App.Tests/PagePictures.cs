using System.Buffers.Binary;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using LiveSubs.App.Controls;
using LiveSubs.App.Overlay;
using LiveSubs.App.Services;
using LiveSubs.Core;
using LiveSubs.Core.Pipeline;

namespace LiveSubs.App.Tests;

/// <summary>Makes the pictures of the README. Runs only when LIVESUBS_PAGE_PICTURES names the folder (docs\pictures).</summary>
public sealed class PagePicturesFactAttribute : FactAttribute
{
    public static readonly string? Folder = Environment.GetEnvironmentVariable("LIVESUBS_PAGE_PICTURES");
    public PagePicturesFactAttribute() { if (string.IsNullOrEmpty(Folder)) Skip = "Set LIVESUBS_PAGE_PICTURES to a folder to make the pictures of the README."; }
}

// The windows and subtitles are the real ones, what is said in them is made up. The two "films" are drawn in Scenes.
public partial class UiTests
{
    private const double FilmWidth = 1280, FilmHeight = 720, Corner = 14;

    /// <summary>Two people take turns.</summary>
    private static int Who(long sentence) => sentence % 2 == 0 ? 2 : 1;

    [PagePicturesFact]
    public Task Page_the_moving_subtitles() => OnUi(() =>
    {
        var settings = new AppSettings();
        var style = SubtitleStyle.Create(settings, 42);
        double now = 1;
        var view = new SubtitleView { Width = 1000 + 2 * style.PadX, Height = style.MaxHeight + style.EarlierHeight, Motion = SubtitleMotion.Smooth, Clock = () => TimeSpan.FromSeconds(now) };
        view.SetStyle(style, 1000, true);

        (long, string) fish = (1, "Do you remember how we always came here to fish?"), never = (2, "Yes. And we never caught a thing."), hat = (3, "We did once. Your hat.");
        // How long, what is heard, what it means, is there more to come, the sentences before.
        (double, string, string, bool, long, (long, string)[])[] steps =
        [
            (2.2, "Doch, einmal. Deinen Hut.", hat.Item2, false, 3, [never]),
            (0.9, "", "", false, 0, []),
            (0.35, "Weißt du noch,", "", true, 1, []),
            (0.45, "Weißt du noch, wie wir", "Do you know", true, 1, []),
            (0.45, "Weißt du noch, wie wir hier immer", "Do you remember how we", true, 1, []),
            (0.45, "Weißt du noch, wie wir hier immer zum Angeln", "Do you remember how we always came here", true, 1, []),
            (2.0, "Weißt du noch, wie wir hier immer zum Angeln waren?", fish.Item2, false, 1, []),
            (0.4, "Ja. Und wir haben", "Yes.", true, 2, [fish]),
            (0.45, "Ja. Und wir haben nie etwas", "Yes. And we never", true, 2, [fish]),
            (2.1, "Ja. Und wir haben nie etwas gefangen.", never.Item2, false, 2, [fish]),
            (0.4, "Doch, einmal.", "We did", true, 3, [fish, never]),
            (0.5, "Doch, einmal. Deinen", "We did once.", true, 3, [never]),
        ];
        var film = new DrawingVisual();
        using (var draw = film.RenderOpen()) { Scenes.Lake(draw); Scenes.Player(draw, 0.27, "12:41", "47:05"); }
        var frames = new List<(BitmapSource, double)>();
        // Once without looking, so that the end goes over into the start. It begins with the first text at rest; how that comes is at the end.
        foreach (var step in steps) { Say(step); now += step.Item1; }
        const double Tick = 0.04;
        int moving = (int)(0.4 / Tick);
        foreach (var (step, number) in steps.Append(steps[0]).Select((s, i) => (s, i)))
        {
            Say(step);
            int pictures = Math.Min(moving, (int)(step.Item1 / Tick));
            if (number > 0) for (int i = 0; i < pictures; i++, now += Tick) Take(i == pictures - 1 && number < steps.Length ? step.Item1 - Tick * (pictures - 1) : Tick);
            else { now += 1; Take(step.Item1 - moving * Tick); }
            now += 1;
        }
        MovingPng.Save(Page("live.png"), frames);

        void Say((double, string, string, bool, long, (long, string)[]) step)
        {
            var (_, original, translation, growing, id, earlier) = step;
            view.SetText(new PresenterFrame(original, translation, true, growing) { Id = id, Speaker = Who(id), Earlier = [.. earlier.Select(e => new EarlierSentence(e.Item1, e.Item2) { Speaker = Who(e.Item1) })] });
        }

        void Take(double seconds)
        {
            view.InvalidateVisual();
            var picture = Film(film, draw => draw.DrawRectangle(Picture(view), null, new((FilmWidth - view.Width) / 2, 652 - view.Height, view.Width, view.Height)), 1);
            // Nothing moved: the one before stays longer.
            if (frames.Count > 0 && Same(frames[^1].Item1, picture)) frames[^1] = (frames[^1].Item1, frames[^1].Item2 + seconds);
            else frames.Add((picture, seconds));
        }

        static bool Same(BitmapSource a, BitmapSource b)
        {
            byte[] x = new byte[a.PixelWidth * a.PixelHeight * 4], y = new byte[x.Length];
            a.CopyPixels(x, a.PixelWidth * 4, 0);
            b.CopyPixels(y, a.PixelWidth * 4, 0);
            return x.AsSpan().SequenceEqual(y);
        }
        return Task.CompletedTask;
    });

    [PagePicturesFact]
    public Task Page_the_looks() => OnUi(async () =>
    {
        // The real window for the subtitles, over a film.
        var settings = new AppSettings { SizePercent = 5.4, WidthPercent = 47 };
        var window = new OverlayWindow(settings);
        window.SetText(new("Der Zug kommt jeden Morgen hier vorbei.", "The train comes by every morning.", true, false) { Id = 1 });
        await Task.Delay(400);      // it fades in
        window.UpdateLayout();
        var film = new DrawingVisual();
        using (var draw = film.RenderOpen()) Scenes.Viaduct(draw);
        var content = (FrameworkElement)window.Content;
        Save("move.png", Film(film, draw =>
        {
            var at = new Rect((FilmWidth - content.ActualWidth) / 2, 676 - content.ActualHeight, content.ActualWidth, content.ActualHeight);
            draw.DrawRectangle(new VisualBrush(content) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new(0, 0, content.ActualWidth, content.ActualHeight), Stretch = Stretch.Fill }, null, at);
            Scenes.Pointer(draw, new(at.Left + at.Width * 0.7, at.Top + at.Height * 0.36));
        }, 1));
        window.Close();

        var style = SubtitleStyle.Create(new AppSettings { Look = SubtitleLook.Movie, ShowOriginal = false }, 58);
        var view = new SubtitleView { Width = 1000, Height = style.MaxHeight + style.EarlierHeight };
        view.SetStyle(style, 960, true);
        view.SetText(new("", "Yes. And we never caught a thing.", true, false) { Id = 1 });
        film = new DrawingVisual();
        using (var draw = film.RenderOpen()) Scenes.Lake(draw);
        Save("film-look.png", Film(film, draw => draw.DrawRectangle(Picture(view), null, new((FilmWidth - view.Width) / 2, 662 - view.Height, view.Width, view.Height)), 1));
    });

    [PagePicturesFact]
    public Task Page_the_windows() => OnUi(async () =>
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        var history = new FakeHistory();
        var evening = DateTimeOffset.Now.Date;
        SessionInfo Before(long id, int days, double hour, string from, int lines) => new(id, evening.AddDays(-days).AddHours(hour), evening.AddDays(-days).AddHours(hour + 1), from, "en", "All sound", lines);
        history.Sessions.AddRange([Before(105, 1, 20.25, "de", 412), Before(104, 2, 21.6, "fr", 268), Before(103, 3, 18.1, "de", 530), Before(102, 5, 19.75, "es", 347), Before(101, 8, 22.05, "it", 96)]);
        var parts = new FakeParts();
        var shell = NewShell(parts, history, s => (s.OverlayVisible, s.SaveHistory) = (true, true));
        var window = new MainWindow(shell) { Width = 1040, Height = 712 };
        ShowAway(window);
        (window.Width, window.Height) = (1040, 712);
        await shell.ToggleAsync();
        (string, string)[] said =
        [
            ("Weißt du noch, wie wir hier immer zum Angeln waren?", "Do you remember how we always came here to fish?"),
            ("Ja. Und wir haben nie etwas gefangen.", "Yes. And we never caught a thing."),
            ("Doch, einmal. Deinen Hut.", "We did once. Your hat."),
            ("Der war danach nie wieder derselbe.", "It was never the same after that."),
            ("Komm, wir packen zusammen, es wird gleich dunkel.", "Come on, let's pack up, it's getting dark."),
            ("Noch fünf Minuten. Heute beißt einer an, das spüre ich.", "Five more minutes. One will bite today, I can feel it."),
        ];
        long id = 0;
        foreach (var (original, translation) in said)
        {
            parts.Runs[0].Say(++id, original, translation, true, Who(id));
            await Task.Delay(TimeSpan.FromSeconds(1.6 + original.Length * 0.03));
        }
        parts.Runs[0].Say(++id, "Das hast du vor zwanzig Jahren auch", "You said that twenty years ago", false, Who(id));
        await Task.Delay(600);
        await Both("window", window.MainPage);

        window.SettingsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Task.Delay(300);
        await Both("settings", (FrameworkElement)window.SettingsHost.Content);
        window.Close();
        await shell.DisposeAsync();

        // So that the pictures do not tell when and where they were made. Changing the look makes the rows anew, with the real time.
        void MadeUpTime()
        {
            var evening = new Queue<string>(["20:41:03", "20:41:06", "20:41:09", "20:41:12", "20:41:14", "20:41:17", "20:41:21"]);
            foreach (var clock in All<TextBlock>(window.History.Lines).Where(t => TimeOnly.TryParseExact(t.Text, "HH:mm:ss", out _)).OrderBy(t => t.TranslatePoint(default, window).Y))
                clock.Text = evening.Dequeue();
            Assert.Empty(evening);
            window.UpdateLayout();
        }

        async Task Both(string name, FrameworkElement page)
        {
            foreach (var dark in new[] { false, true })
            {
#pragma warning disable WPF0001
                window.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
                await Task.Delay(400);
                if (page == window.MainPage) MadeUpTime();
                Save($"{name}-{(dark ? "dark" : "light")}.png", InWindow(page, new(window.ActualWidth, window.ActualHeight), dark));
            }
        }
    });

    [PagePicturesFact]
    public Task Page_the_small_things() => OnUi(async () =>
    {
        var icon = BitmapDecoder.Create(new Uri("pack://application:,,,/LiveSubs;component/Assets/LiveSubs.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.MaxBy(f => f.PixelWidth)!;
        Save("icon.png", icon);
        Save("download.png", Draw(280, 56, 2, draw =>
        {
            draw.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(66, 133, 255), Color.FromRgb(98, 60, 226), 20), null, new(0, 0, 280, 56), 12, 12);
            Scenes.Text(draw, "\uE896", new(26, 17), 21, Brushes.White, "Segoe Fluent Icons, Segoe MDL2 Assets");
            Scenes.Text(draw, "Download for Windows", new(60, 15), 18.5, Brushes.White, "Segoe UI Semibold");
        }));
        // The same as in the program, only bigger, and in colours for a light and a dark page.
        static Brush Colours(params string[] colors) => new LinearGradientBrush(new GradientStopCollection(colors.Select((c, i) => new GradientStop((Color)ColorConverter.ConvertFromString(c), i / (colors.Length - 1.0)))), 0);
        var madeBy = new MadeBy { FontSize = 19 };
        (madeBy.Heart.Width, madeBy.Heart.Height) = (22, 20);
        madeBy.Maker.Foreground = Colours("#3B82F6", "#8B5CF6", "#EC4899");
        madeBy.Heart.Fill = Colours("#FF4F86", "#F23A4F");
        madeBy.SupportText.Foreground = Colours("#EC4080", "#EA6A2A");
        var window = new Window { Content = madeBy, Width = 600, Height = 120 };
        ShowAway(window);
        await Idle();
        Save("made-by.png", Part(madeBy.Maker));
        Save("support.png", Part(madeBy.SupportParts));
        window.Close();
    });

    // ---------- Putting pictures together ----------

    private static string Page(string name) => Path.Combine(Directory.CreateDirectory(PagePicturesFactAttribute.Folder!).FullName, name);

    private static void Save(string name, BitmapSource picture)
    {
        using var file = File.Create(Page(name));
        new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } }.Save(file);
    }

    private static RenderTargetBitmap Draw(double width, double height, double scale, Action<DrawingContext> what)
    {
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen()) what(draw);
        var picture = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(visual);
        return picture;
    }

    private static RenderTargetBitmap Part(FrameworkElement part)
    {
        double width = Math.Ceiling(part.ActualWidth), height = Math.Ceiling(part.ActualHeight);
        var at = VisualTreeHelper.GetOffset(part);
        return Draw(width, height, 3, draw => draw.DrawRectangle(new VisualBrush(part) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new(at.X, at.Y, width, height) }, null, new(0, 0, width, height)));
    }

    /// <summary>A film with something on top, with round corners.</summary>
    private static RenderTargetBitmap Film(DrawingVisual film, Action<DrawingContext> top, double scale) => Draw(FilmWidth, FilmHeight, scale, draw =>
    {
        draw.PushClip(new RectangleGeometry(new(0, 0, FilmWidth, FilmHeight), Corner, Corner));
        draw.DrawDrawing(film.Drawing);
        top(draw);
    });

    /// <summary>Not a VisualBrush: that would show later what the element shows then, and cut away what is empty at its edge.</summary>
    private static ImageBrush Picture(FrameworkElement element)
    {
        element.Measure(new Size(element.Width, element.Height));
        element.Arrange(new Rect(0, 0, element.Width, element.Height));
        element.UpdateLayout();
        var picture = new RenderTargetBitmap((int)Math.Ceiling(element.Width), (int)Math.Ceiling(element.Height), 96, 96, PixelFormats.Pbgra32);
        picture.Render(element);
        return new(picture) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new(0, 0, element.Width, element.Height) };
    }

    /// <summary>Windows itself draws the title bar and the background of a window, so they are drawn again here.</summary>
    private static BitmapSource InWindow(FrameworkElement page, Size size, bool dark)
    {
        const double scale = 1.5, title = 32, around = 28;
        var inside = new Size(page.ActualWidth + page.Margin.Left + page.Margin.Right, page.ActualHeight + page.Margin.Top + page.Margin.Bottom);
        var content = new RenderTargetBitmap((int)(inside.Width * scale), (int)(inside.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        content.Render(page);
        Brush back = new SolidColorBrush(dark ? Color.FromRgb(32, 32, 32) : Color.FromRgb(243, 243, 243)), text = dark ? Brushes.White : Brushes.Black;
        var icon = BitmapDecoder.Create(new Uri("pack://application:,,,/LiveSubs;component/Assets/LiveSubs.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.First(f => f.PixelWidth == 32);
        var window = new Rect(around, around - 8, inside.Width, inside.Height + title);
        var shadow = new Border { Width = window.Width, Height = window.Height, CornerRadius = new(8), Background = back, Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = dark ? 0.55 : 0.3 } };
        shadow.Measure(window.Size);
        shadow.Arrange(new(window.Location, window.Size));
        var picture = new RenderTargetBitmap((int)((window.Width + 2 * around) * scale), (int)((window.Height + 2 * around) * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(shadow);
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            draw.PushClip(new RectangleGeometry(window, 8, 8));
            draw.DrawImage(icon, new(window.Left + 12, window.Top + 8, 16, 16));
            Scenes.Text(draw, "LiveSubs", new(window.Left + 38, window.Top + 8), 12, text, "Segoe UI");
            foreach (var (glyph, right) in new[] { ("\uE921", 116), ("\uE922", 70), ("\uE8BB", 24) })
                Scenes.Text(draw, glyph, new(window.Right - right - 5, window.Top + 11), 10, text, "Segoe Fluent Icons, Segoe MDL2 Assets");
            draw.DrawImage(content, new(window.Left, window.Top + title, inside.Width, inside.Height));
            draw.Pop();
            draw.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(50, 0, 0, 0)), 1), window, 8, 8);
        }
        picture.Render(visual);
        return picture;
    }

    // ---------- The films ----------

    private static class Scenes
    {
        private static SolidColorBrush Paint(string color) => new((Color)ColorConverter.ConvertFromString(color));
        private static LinearGradientBrush Down(params (string Color, double At)[] stops) =>
            new(new GradientStopCollection(stops.Select(s => new GradientStop((Color)ColorConverter.ConvertFromString(s.Color), s.At))), new Point(0, 0), new Point(0, 1));
        private static Pen Stroke(string color, double width) => new(Paint(color), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

        public static void Text(DrawingContext draw, string text, Point at, double size, Brush brush, string font) =>
            draw.DrawText(new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(font), size, brush, 1.5), at);

        /// <summary>A row of hills from edge to edge; the waves decide the shape.</summary>
        private static void Hills(DrawingContext draw, Brush brush, double foot, double height, double bottom, params (double Length, double Shift, double Share)[] waves)
        {
            var points = Enumerable.Range(0, 321).Select(i => new Point(i * 4, foot - height * waves.Sum(w => w.Share * (0.5 + 0.5 * Math.Sin(i * 4 / w.Length + w.Shift))))).ToList();
            var shape = new StreamGeometry();
            using (var g = shape.Open()) { g.BeginFigure(new(0, bottom), true, true); g.PolyLineTo([.. points, new(FilmWidth, bottom)], false, true); }
            draw.DrawGeometry(brush, null, shape);
        }

        /// <summary>Evening at a lake, two friends fishing on a jetty.</summary>
        public static void Lake(DrawingContext draw)
        {
            const double shore = 372, deck = 432;
            draw.DrawRectangle(Down(("#10183A", 0), ("#2F3470", 0.42), ("#8A4E86", 0.72), ("#E8806F", 0.9), ("#FFC48A", 1)), null, new(0, 0, FilmWidth, shore + 1));
            var random = new Random(7);
            for (var i = 0; i < 90; i++)
            {
                double y = random.NextDouble() * 190, r = 0.6 + random.NextDouble() * 0.9;
                draw.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)((1 - y / 210) * (90 + random.Next(130))), 255, 255, 255)), null, new(random.NextDouble() * FilmWidth, y), r, r);
            }
            var sun = new Point(500, shore - 66);
            draw.DrawEllipse(new RadialGradientBrush(Color.FromArgb(150, 255, 214, 150), Color.FromArgb(0, 255, 160, 120)), null, sun, 330, 210);
            draw.DrawEllipse(Paint("#FFF0CC"), null, sun, 36, 36);
            Hills(draw, Paint("#6E4C80"), shore, 150, shore, (170, 0.9, 0.55), (61, 2, 0.3), (23, 1, 0.08));
            Hills(draw, Paint("#453C6E"), shore, 96, shore, (210, 3.6, 0.6), (77, 0.4, 0.3), (19, 4, 0.06));
            Hills(draw, Paint("#262A52"), shore, 40, shore, (260, 5.6, 0.6), (47, 2.2, 0.3), (7, 0, 0.1));

            draw.DrawRectangle(Down(("#F2A07C", 0), ("#A9617F", 0.16), ("#54427A", 0.42), ("#1C2350", 0.8), ("#141A3E", 1)), null, new(0, shore, FilmWidth, FilmHeight - shore));
            for (var i = 0; i < 34; i++)        // the way of the sun on the water
            {
                double y = shore + 5 + i * i * 0.19 + i * 1.5, half = 34 + 20 * Math.Sin(i * 1.7) + i * 1.3;
                draw.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(165 - i * 4.5), 255, 222, 170)), null, new(sun.X - half + 7 * Math.Sin(i * 2.3), y, 2 * half, 1.4 + i * 0.07), 1.5, 1.5);
            }
            for (var i = 0; i < 60; i++)
            {
                double t = random.NextDouble(), y = shore + 12 + t * t * 320, wide = 30 + t * 130;
                draw.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(16 + random.Next(22)), 255, 210, 200)), null, new(random.NextDouble() * FilmWidth, y, wide, 1.3 + t), 1, 1);
            }

            const string dark = "#0E1230";
            foreach (var x in new[] { 790.0, 930, 1070, 1210 })
            {
                draw.DrawRectangle(new LinearGradientBrush(Color.FromArgb(150, 14, 18, 48), Color.FromArgb(0, 14, 18, 48), 90), null, new(x - 7, deck + 58, 14, 62));
                draw.DrawRectangle(Paint(dark), null, new(x - 6, deck, 12, 60));
            }
            draw.DrawRectangle(Paint(dark), null, new(752, deck, FilmWidth - 752, 13));
            draw.DrawRectangle(Paint("#7D4F72"), null, new(752, deck, FilmWidth - 752, 1.6));
            Friend(draw, new(778, deck), 0, false);
            Friend(draw, new(884, deck), 0.12, true);
            draw.DrawRoundedRectangle(Paint(dark), null, new(944, deck - 26, 34, 26), 4, 4);      // the bucket, empty
            draw.DrawEllipse(null, Stroke(dark, 2.2), new(961, deck - 26), 15, 13);

            static void Friend(DrawingContext draw, Point seat, double lean, bool hat)
            {
                Point At(double x, double y) => new(seat.X + x - y * lean, seat.Y + y);
                draw.DrawLine(Stroke(dark, 31), At(10, -18), At(6, -52));       // body
                draw.DrawLine(Stroke(dark, 18), At(6, -10), At(-32, -9));       // legs over the edge
                draw.DrawLine(Stroke(dark, 14), At(-33, -8), At(-29, 34));
                draw.DrawLine(Stroke(dark, 9), At(-29, 36), At(-41, 38));
                draw.DrawLine(Stroke(dark, 11), At(2, -54), At(-14, -30));      // arm and rod
                draw.DrawLine(Stroke(dark, 9), At(-14, -30), At(-36, -36));
                draw.DrawLine(Stroke(dark, 12), At(5, -64), At(3, -78));
                draw.DrawEllipse(Paint(dark), null, At(1, -89), 15.5, 17);
                if (hat)
                {
                    draw.DrawLine(Stroke(dark, 5), At(-24, -98), At(25, -101));
                    draw.DrawRoundedRectangle(Paint(dark), null, new(At(-13, -118), At(16, -98)), 7, 7);
                }
                Point tip = At(-170, -112), water = new(tip.X - 14, 470);
                draw.DrawLine(Stroke(dark, 2.8), At(-26, -30), tip);
                draw.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(120, 235, 220, 235)), 0.9), tip, water);
                draw.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(110, 255, 220, 205)), 1.2), water, 15, 3.4);
                draw.DrawEllipse(Paint("#E8574F"), null, water, 3.6, 3.6);
            }
        }

        /// <summary>A sunny morning, a red train on an old viaduct.</summary>
        public static void Viaduct(DrawingContext draw)
        {
            draw.DrawRectangle(Down(("#5DA9DC", 0), ("#A9D6EC", 0.35), ("#FBE9C6", 0.68)), null, new(0, 0, FilmWidth, FilmHeight));
            draw.DrawEllipse(new RadialGradientBrush(Color.FromArgb(230, 255, 250, 225), Color.FromArgb(0, 255, 236, 180)), null, new(190, 104), 210, 210);
            draw.DrawEllipse(Paint("#FFFBEA"), null, new(190, 104), 40, 40);
            foreach (var (x, y, s) in new[] { (560.0, 58.0, 0.8), (1030, 78, 1.1), (1230, 40, 0.6) })
                foreach (var (dx, dy, r) in new[] { (-52.0, 7.0, 18.0), (-24, -5, 27), (12, -12, 33), (46, 1, 23), (70, 10, 14) })
                    draw.DrawEllipse(new SolidColorBrush(Color.FromArgb(205, 255, 255, 255)), null, new(x + dx * s, y + dy * s), r * 1.25 * s, r * 0.72 * s);
            Hills(draw, Paint("#9CC3CF"), 430, 210, FilmHeight, (180, 1.2, 0.6), (67, 0.2, 0.3), (29, 3, 0.05));
            Hills(draw, Paint("#74AAA5"), 470, 170, FilmHeight, (230, 4.4, 0.65), (71, 2.6, 0.25), (21, 1, 0.04));

            const double rail = 196;
            var stone = Down(("#D9BE97", 0), ("#A98A69", 1));
            Geometry bridge = new RectangleGeometry(new(-10, rail, FilmWidth + 20, 480));
            for (double x = -40; x < FilmWidth; x += 128)
                bridge = Geometry.Combine(bridge, Geometry.Combine(new EllipseGeometry(new(x + 64, rail + 84), 48, 48), new RectangleGeometry(new(x + 16, rail + 84, 96, 400)), GeometryCombineMode.Union, null), GeometryCombineMode.Exclude, null);
            draw.DrawGeometry(stone, null, bridge);
            draw.DrawRectangle(Paint("#EAD5B2"), null, new(0, rail - 5, FilmWidth, 9));
            draw.DrawRectangle(Paint("#8A6E54"), null, new(0, rail + 4, FilmWidth, 2.5));

            for (var car = 0; car < 4; car++)
            {
                double x = 392 + car * 176;
                var body = car == 0 ? Geometry.Parse($"M {x + 40},{rail - 62} H {x + 170} V {rail - 12} H {x} C {x},{rail - 34} {x + 18},{rail - 62} {x + 40},{rail - 62} Z") : new RectangleGeometry(new(x, rail - 62, 170, 50), 5, 5);
                draw.DrawGeometry(Down(("#E5483F", 0), ("#B92B2E", 1)), null, body);
                draw.DrawRectangle(Paint("#F6EAD2"), null, new(x + (car == 0 ? 6 : 0), rail - 24, 170 - (car == 0 ? 6 : 0), 4));
                for (var w = car == 0 ? 1 : 0; w < 5; w++) draw.DrawRoundedRectangle(Paint(w == 1 && car == 0 ? "#2D4A63" : "#33566F"), null, new(x + 12 + w * 31, rail - 52, 23, 19), 3, 3);
                foreach (var wheel in new[] { 26.0, 48, 122, 144 }) draw.DrawEllipse(Paint("#3A3436"), null, new(x + wheel, rail - 9), 7, 7);
                if (car > 0) draw.DrawRectangle(Paint("#3A3436"), null, new(x - 7, rail - 22, 8, 6));
            }
            Hills(draw, Down(("#5E9A62", 0), ("#3B7050", 1)), 640, 150, FilmHeight, (250, 0.4, 0.7), (83, 5, 0.2), (17, 1, 0.02));
            Hills(draw, Down(("#3E7A4E", 0), ("#24523E", 1)), 740, 190, FilmHeight, (310, 3.4, 0.7), (59, 1, 0.12), (9, 1, 0.02));
        }

        /// <summary>The controls of a video player, so that it looks like one.</summary>
        public static void Player(DrawingContext draw, double at, string now, string all)
        {
            draw.DrawRectangle(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(150, 0, 0, 0), 90), null, new(0, 610, FilmWidth, 110));
            draw.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), null, new(28, 672, FilmWidth - 56, 4), 2, 2);
            draw.DrawRoundedRectangle(Paint("#5B8CFF"), null, new(28, 672, (FilmWidth - 56) * at, 4), 2, 2);
            draw.DrawEllipse(Paint("#5B8CFF"), null, new(28 + (FilmWidth - 56) * at, 674), 7, 7);
            const string icons = "Segoe Fluent Icons, Segoe MDL2 Assets";
            Text(draw, "\uE769", new(30, 688), 18, Brushes.White, icons);
            Text(draw, "\uE767", new(66, 688), 18, Brushes.White, icons);
            Text(draw, $"{now} / {all}", new(102, 687), 14, Brushes.White, "Segoe UI");
            Text(draw, "\uE740", new(FilmWidth - 48, 688), 18, Brushes.White, icons);
        }

        /// <summary>The mouse while it moves something.</summary>
        public static void Pointer(DrawingContext draw, Point at)
        {
            var arrows = Geometry.Parse("M0,-19 L6,-12 H2.2 V-2.2 H12 V-6 L19,0 L12,6 V2.2 H2.2 V12 H6 L0,19 L-6,12 H-2.2 V2.2 H-12 V6 L-19,0 L-12,-6 V-2.2 H-2.2 V-12 H-6 Z").Clone();
            arrows.Transform = new TranslateTransform(at.X, at.Y);
            draw.DrawGeometry(Brushes.Black, new Pen(Brushes.White, 2.4) { LineJoin = PenLineJoin.Round }, arrows);
        }
    }

    /// <summary>An animated PNG: like a GIF, but with all colours. Programs that do not know it show the first picture.</summary>
    private static class MovingPng
    {
        public static void Save(string path, IReadOnlyList<(BitmapSource Picture, double Seconds)> frames)
        {
            using var file = File.Create(path);
            byte[]? before = null;
            uint order = 0;
            foreach (var ((picture, seconds), index) in frames.Select((f, i) => (f, i)))
            {
                int width = picture.PixelWidth, height = picture.PixelHeight;
                var all = new byte[width * height * 4];
                new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0).CopyPixels(all, width * 4, 0);
                // Only the part that changed, and in it nothing where it stayed the same.
                int left = 0, top = 0, right = width, bottom = height;
                var changed = all;
                if (before is not null)
                {
                    changed = new byte[all.Length];
                    (left, top, right, bottom) = (width, height, 0, 0);
                    for (var i = 0; i < all.Length; i += 4)
                    {
                        if (all.AsSpan(i, 4).SequenceEqual(before.AsSpan(i, 4))) continue;
                        Assert.Equal(255, all[i + 3]);
                        all.AsSpan(i, 4).CopyTo(changed.AsSpan(i));
                        int x = i / 4 % width, y = i / 4 / width;
                        (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x + 1), Math.Max(bottom, y + 1));
                    }
                }
                before = all;
                var part = BitmapSource.Create(right - left, bottom - top, 96, 96, PixelFormats.Bgra32, null, changed[((top * width + left) * 4)..], width * 4);
                using var png = new MemoryStream();
                new PngBitmapEncoder { Frames = { BitmapFrame.Create(part) } }.Save(png);
                var chunks = Chunks(png.ToArray()).ToList();
                if (index == 0)
                {
                    file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
                    Write(file, "IHDR", chunks.First(c => c.Name == "IHDR").Data);
                    Write(file, "acTL", [.. Number((uint)frames.Count), .. Number(0)]);
                }
                Assert.Equal(6, chunks.First(c => c.Name == "IHDR").Data[9]);     // red, green, blue and see-through, in all of them
                Write(file, "fcTL", [.. Number(order++), .. Number((uint)(right - left)), .. Number((uint)(bottom - top)), .. Number((uint)left), .. Number((uint)top),
                    (byte)((int)(seconds * 100) >> 8), (byte)(int)(seconds * 100), 0, 100, 0, 1]);
                foreach (var (_, data) in chunks.Where(c => c.Name == "IDAT"))
                    if (index == 0) Write(file, "IDAT", data);
                    else Write(file, "fdAT", [.. Number(order++), .. data]);
            }
            Write(file, "IEND", []);
        }

        private static IEnumerable<(string Name, byte[] Data)> Chunks(byte[] png)
        {
            for (var at = 8; at < png.Length;)
            {
                var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at));
                yield return (System.Text.Encoding.ASCII.GetString(png, at + 4, 4), png[(at + 8)..(at + 8 + length)]);
                at += length + 12;
            }
        }

        private static byte[] Number(uint value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            return bytes;
        }

        private static void Write(Stream file, string name, byte[] data)
        {
            byte[] body = [.. System.Text.Encoding.ASCII.GetBytes(name), .. data];
            var check = uint.MaxValue;
            foreach (var b in body)
            {
                check ^= b;
                for (var i = 0; i < 8; i++) check = (check & 1) != 0 ? 0xEDB88320 ^ (check >> 1) : check >> 1;
            }
            file.Write(Number((uint)data.Length));
            file.Write(body);
            file.Write(Number(~check));
        }
    }
}
