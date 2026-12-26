using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveSubs.App.Overlay;
using LiveSubs.Core;
using LiveSubs.Core.Pipeline;
using Xunit;

namespace LiveSubs.Tests.Overlay;

/// <summary>Stops the time while words fade and lines glide, and looks at the pixels.</summary>
public class SubtitleMotionTests
{
    private const int TextWidth = 900;
    private double _ms = 1000;

    [Fact]
    public void A_finished_sentence_glides_up_and_the_next_waits_until_it_is_out_of_the_way() => OnUiThread(() =>
    {
        var view = View();
        view.SetText(Live(1, "Where have you been"));
        Wait(500);
        var before = Ink(view);
        view.SetText(Live(2, "At home", (1, "Where have you been")));
        Assert.Equal(before, Ink(view));
        Wait(100);
        var soon = Ink(view);
        Assert.InRange(soon.Top, before.Top - 30, before.Top - 3);      // starts slowly
        Assert.Equal(before.Right, soon.Right);
        Wait(60);
        Assert.InRange(Ink(view).Bottom - Ink(view).Top, before.Bottom - before.Top - 1, before.Bottom - before.Top + 1);   // still alone
        Wait(200);
        var there = Ink(view);
        Assert.True(there.Top < before.Top - 60);
        Assert.Equal(before.Bottom, there.Bottom);
        Wait(1000);
        Assert.Equal(there, Ink(view));
    });

    [Theory]
    [InlineData(SubtitleLook.YouTube)]
    [InlineData(SubtitleLook.Movie)]
    public void Words_that_stay_do_not_change_at_all_while_others_do(SubtitleLook look) => OnUiThread(() =>
    {
        var view = View(look);
        view.SetText(Live(1, "I think that my"));
        Wait(500);
        var still = Pixels(view);
        int end = Ink(view).Right - 60;
        foreach (var text in new[] { "I think that my big", "I think that my big problem", "I think that my large problem is the" })
        {
            view.SetText(Live(1, text));
            for (int step = 0; step < 8; step++, Wait(40)) Assert.True(Same(still, Pixels(view), 0, end), $"{text} after {step * 40} ms");
        }
    });

    [Fact]
    public void A_corrected_word_is_gone_before_the_new_one_comes_and_the_rest_moves_over() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.Movie);
        view.SetText(Live(1, "I saw a horse there"));
        Wait(500);
        var before = Ink(view);
        view.SetText(Live(1, "I saw a hippopotamus there"));
        Assert.Equal(before, Ink(view));
        Wait(100);
        // Nothing between "a" and "there" now.
        var gap = Pixels(view);
        Assert.Contains(Enumerable.Range(before.Left + (before.Right - before.Left) / 3, 150), x => Enumerable.Range(x, 25).All(c =>
            Enumerable.Range(before.Top, before.Bottom - before.Top).All(y => gap[(y * (int)view.Width + c) * 4 + 3] < 20)));
        var middle = Ink(view);
        Assert.True(middle.Right > before.Right + 20);
        Wait(300);
        Assert.True(Ink(view).Right > middle.Right + 20);
    });

    [Theory]
    [InlineData(true, SubtitleMotion.Smooth)]
    [InlineData(false, SubtitleMotion.Smooth)]
    [InlineData(false, SubtitleMotion.Fade)]
    public void New_letters_wait_until_the_old_ones_are_gone(bool sameSentence, SubtitleMotion motion) => OnUiThread(() =>
    {
        // Another word, or the next sentence at the same place.
        var view = View(SubtitleLook.Movie, motion: motion);
        view.SetText(Live(1, "horse"));
        Wait(500);
        double full = Darkness(view);
        view.SetText(Live(sameSentence ? 1 : 2, "mouse"));
        double least = Least(view, 25);
        Assert.True(least < full * 0.12, $"{least} of {full}");
        Wait(500);
        Assert.True(Darkness(view) > full * 0.7);
    });

    [Fact]
    public void Quick_corrections_do_not_come_over_the_first_word_either() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.Movie);
        view.SetText(Live(1, "horse"));
        Wait(500);
        double full = Darkness(view);
        view.SetText(Live(1, "house"));
        double least = Least(view, 4);
        view.SetText(Live(1, "mouse"));
        least = Math.Min(least, Least(view, 25));
        Assert.True(least < full * 0.12, $"{least} of {full}");
    });

    [Fact]
    public void Nothing_comes_while_a_line_glides_through_its_place() => OnUiThread(() =>
    {
        // An earlier sentence that turns up when another one goes up: S1 waits for S0.
        var view = View(SubtitleLook.Movie);
        view.SetText(Live(3, "Now", (1, "nnnnnnnn")));
        Wait(500);
        view.SetText(Live(3, "Now", (1, "nnnnnnnn"), (2, "mmmmmmmmmmmmmmmmm")));
        int right = Ink(view).Right;
        Wait(100);
        Assert.Equal(right, Ink(view).Right);
        Wait(500);
        Assert.True(Ink(view).Right > right + 50);

    });

    [Theory]
    [InlineData(1, SubtitleMotion.Smooth, "en")]
    [InlineData(2, SubtitleMotion.Smooth, "en")]
    [InlineData(3, SubtitleMotion.Smooth, "ar")]
    [InlineData(5, SubtitleMotion.Smooth, "en")]
    [InlineData(6, SubtitleMotion.Smooth, "ar")]
    [InlineData(7, SubtitleMotion.Smooth, "en")]
    [InlineData(8, SubtitleMotion.Smooth, "en")]
    [InlineData(9, SubtitleMotion.Smooth, "en")]
    [InlineData(10, SubtitleMotion.Fade, "en")]
    [InlineData(4, SubtitleMotion.Fade, "en")]
    public void Words_are_never_readable_over_each_other(int seed, SubtitleMotion motion, string to) => OnUiThread(() =>
    {
        var random = new Random(seed);
        string[] words = to == "ar" ? ["في", "البيت", "كان", "الرجل", "القديم", "و", "نحن", "ذهبنا"] : ["a", "the", "and", "house", "went", "yesterday", "horse", "in", "we", "hippopotamus"];
        string Some(int count) => string.Join(' ', Enumerable.Range(0, count).Select(_ => words[random.Next(words.Length)]));
        var view = View(SubtitleLook.YouTube, to, motion, width: 620);
        var shown = new List<string>();
        long id = 1;
        string text = Some(2), original = Some(2);
        List<(long, string)> earlier = [];
        for (int change = 0; change < 250; change++)
        {
            switch (random.Next(10))
            {
                case < 5: text += " " + Some(random.Next(1, 4)); original += " " + Some(1); break;
                case 5: { var parts = text.Split(' '); parts[random.Next(parts.Length)] = Some(1); text = string.Join(' ', parts); break; }
                case 6: { var parts = text.Split(' ').ToList(); if (parts.Count > 1) parts.RemoveAt(random.Next(parts.Count)); text = string.Join(' ', parts); break; }
                case 7: if (earlier.Count > 0) earlier = [.. earlier.Skip(1)]; break;
                case 8: if (earlier.Count == 1) earlier = [(earlier[0].Item1, earlier[0].Item2 + " " + Some(3))]; break;
                default:
                    // As the presenter does it: never more than two earlier lines, some sentences leave without going up.
                    earlier = random.Next(3) == 0 ? [] : [.. earlier.TakeLast(text.Length > 34 ? 0 : 1).Where(e => e.Item2.Length < 34), (id, text)];
                    if (text.Length > 60) earlier = [];
                    id++;
                    (text, original) = (Some(random.Next(1, 4)), Some(2));
                    break;
            }
            shown.Add($"{string.Join(" | ", earlier)} || {text}");
            view.SetText(new(original, text, true, true) { Id = id, Earlier = [.. earlier.Select(e => new EarlierSentence(e.Item1, e.Item2))] });
            int time = random.Next(3) == 0 ? random.Next(1, 8) : random.Next(8, 60);
            for (int step = 0; step < time; step++, Wait(10))
            {
                var seen = view.Seen().Where(w => w.Opacity > 0.35).ToList();
                for (int i = 0; i < seen.Count; i++)
                    for (int j = i + 1; j < seen.Count; j++)
                    {
                        var both = Rect.Intersect(seen[i].Place, seen[j].Place);
                        Assert.False(!both.IsEmpty && both.Width > 10 && both.Height > 0.45 * Math.Min(seen[i].Place.Height, seen[j].Place.Height),
                            $"{step * 10} ms after change {change}: \"{seen[i]}\" and \"{seen[j]}\"\n{string.Join('\n', shown.TakeLast(3))}");
                    }
            }
        }
    });

    [Fact]
    public void An_update_in_between_does_not_hold_up_what_moves() => OnUiThread(() =>
    {
        byte[][] Pictures(bool update)
        {
            var view = View(SubtitleLook.Movie);
            view.SetText(Live(1, "I saw a horse there"));
            Wait(500);
            view.SetText(Live(1, "I saw a hippopotamus there"));
            Wait(50);
            if (update) view.SetText(Live(1, "I saw a hippopotamus there") with { Growing = false });
            return [.. Enumerable.Range(0, 20).Select(_ => { Wait(10); return Pixels(view); })];
        }
        foreach (var (a, b) in Pictures(false).Zip(Pictures(true))) Assert.True(Difference(a, b) <= 2);
    });

    [Theory]
    [InlineData(SubtitleMotion.Smooth)]
    [InlineData(SubtitleMotion.Fade)]
    public void The_box_stays_when_the_next_sentence_comes(SubtitleMotion motion) => OnUiThread(() =>
    {
        var view = View(SubtitleLook.YouTube, motion: motion);
        view.SetText(Live(1, "It was a long day for all of us"));
        Wait(500);
        var (left, top, _, _) = Ink(view);
        // The upper edge of the box, where there are no letters.
        int[] Edge() { var pixels = Pixels(view); return [.. Enumerable.Range(left + 5, 300).Select(x => (int)pixels[((top + 2) * (int)view.Width + x) * 4 + 3])]; }
        var before = Edge();
        view.SetText(Live(2, "Now we go home and sleep a little"));
        for (int step = 0; step < 40; step++, Wait(10)) Assert.True(Edge().Zip(before, (a, b) => Math.Abs(a - b)).Max() <= 2, $"after {step * 10} ms");
    });

    [Fact]
    public void Without_animations_the_box_does_not_glide() => OnUiThread(() =>
    {
        var view = View(motion: SubtitleMotion.Fade);
        view.SetText(Live(1, "We are"));
        Wait(500);
        view.SetText(Live(1, "We are going home"));
        int wide = Ink(view).Right;
        Wait(500);
        Assert.Equal(wide, Ink(view).Right);
        view.SetText(Live(1, "We are"));
        var seen = new HashSet<int>();
        for (int step = 0; step < 30; step++, Wait(10)) seen.Add(Ink(view).Right);
        Assert.Equal(2, seen.Count);
    });

    [Fact]
    public void A_line_glides_up_also_when_its_first_word_was_above_too() => OnUiThread(() =>
    {
        var view = View(SubtitleLook.Movie, width: 560);
        view.SetText(Live(1, "he went home and he slept"));
        view.SetText(Live(1, "he went home and he slept and we waited for the"));
        Wait(500);
        double full = Darkness(view);
        view.SetText(Live(1, "he went home and he slept and we waited for the train and then for the bus"));
        double least = Least(view, 40);
        Assert.True(least > full * 0.42, $"{least} of {full}");        // the second line is there all the time
    });

    [Theory]
    [InlineData(SubtitleLook.YouTube, "en", SubtitleMotion.Smooth)]
    [InlineData(SubtitleLook.Movie, "en", SubtitleMotion.Smooth)]
    [InlineData(SubtitleLook.YouTube, "ar", SubtitleMotion.Smooth)]
    [InlineData(SubtitleLook.Movie, "ja", SubtitleMotion.Smooth)]
    [InlineData(SubtitleLook.Movie, "en", SubtitleMotion.Fade)]      // without a box: that one does step in this case
    public void Nothing_ever_jumps_and_in_the_end_it_looks_as_without_motion(SubtitleLook look, string to, SubtitleMotion motion) => OnUiThread(() =>
    {
        var random = new Random(5);
        string[] words = to switch
        {
            "ar" => ["مرحبا", "بكم", "في", "10", "مايو", "LiveSubs", "الحياة", "جميلة", "اليوم"],
            "ja" => ["今日", "は", "天気", "が", "いい", "です", "ね"],
            _ => ["the", "problem", "is", "not", "going", "away", "horse", "and", "WAVE", "fjord"]
        };
        string space = to == "ja" ? "" : " ";
        SubtitleView view = View(look, to), plain = View(look, to);
        view.Motion = motion;
        plain.Motion = SubtitleMotion.None;
        var text = new List<string>();
        var earlier = new List<(long, string)>();
        long id = 1;
        byte[]? last = null;
        for (int step = 0; step < 45; step++)
        {
            switch (random.Next(7))
            {
                case 0 when text.Count > 2: text[random.Next(text.Count)] = words[random.Next(words.Length)]; break;
                case 1 when text.Count > 4: text.RemoveAt(random.Next(text.Count)); break;
                case 2 when text.Count > 3:
                    earlier = [.. earlier.TakeLast(0), (id++, string.Join(space, text))];
                    text = [words[random.Next(words.Length)]];
                    break;
                case 3: earlier.Clear(); break;
                default: for (int n = random.Next(1, 4); n > 0; n--) text.Add(words[random.Next(words.Length)]); break;
            }
            if (text.Count > 14) { text.Clear(); text.Add(words[0]); id++; earlier.Clear(); }
            if (text.Count == 0) continue;
            var frame = Live(id, string.Join(space, text), [.. earlier]) with { Original = string.Join(space, text.TakeLast(5)) };
            last = view.HasText ? Pixels(view) : null;
            view.SetText(frame);
            plain.SetText(frame);
            // The moment the text changes, the picture is still the same.
            if (last is not null) Assert.True(Jump(last, Pixels(view), (int)view.Width) < 40, $"step {step}: {frame.Translation}");
            Wait(random.Next(3) == 0 ? 700 : random.Next(20, 400));
        }
        Wait(1000);
        Assert.True(Difference(Pixels(plain), Pixels(view)) <= 2);
    });

    [Fact]
    public void Without_animations_in_windows_nothing_glides() => OnUiThread(() =>
    {
        var view = View();
        view.Motion = SubtitleMotion.Fade;
        view.SetText(Live(1, "Where have you been"));
        Wait(500);
        var before = Ink(view);
        view.SetText(Live(2, "At home", (1, "Where have you been")));
        for (int i = 0; i < 40; i++, Wait(10)) Assert.True(Ink(view).Top == before.Top || Ink(view).Top < before.Top - 60);
    });

    /// <summary>To look at: moments of a correction and of a finished sentence, one under the other. Goes to the folder in LIVESUBS_PICTURES.</summary>
    [Theory]
    [InlineData(SubtitleLook.YouTube)]
    [InlineData(SubtitleLook.Movie)]
    public void Pictures_of_the_movement(SubtitleLook look) => OnUiThread(() =>
    {
        var folder = Environment.GetEnvironmentVariable("LIVESUBS_PICTURES") ?? System.IO.Path.Combine(AppContext.BaseDirectory, "pictures");
        System.IO.Directory.CreateDirectory(folder);
        int[] moments = [0, 50, 110, 170, 230, 330];
        var view = View(look);
        view.SetText(Live(1, "I think that the horse is in"));
        Strip("1 correction", Live(1, "I think that the big house is in the"));
        Strip("2 next sentence", Live(2, "Nobody lives", (1, "I think that the big house is in the village.")));
        Strip("3 second line", Live(2, "Nobody lives there any more, but the lights are on every", (1, "I think that the big house is in the village.")));
        Strip("4 earlier goes", Live(2, "Nobody lives there any more, but the lights are on every night"));

        void Strip(string name, PresenterFrame next)
        {
            Wait(1000);
            view.SetText(next);
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(120, 125, 125)), null, new Rect(0, 0, 2 * view.Width, moments.Length / 2 * view.Height));
                for (int i = 0; i < moments.Length; i++)
                {
                    Wait(i == 0 ? 0 : moments[i] - moments[i - 1]);
                    var picture = BitmapSource.Create((int)view.Width, (int)view.Height, 96, 96, PixelFormats.Pbgra32, null, Pixels(view), (int)view.Width * 4);
                    dc.DrawImage(picture, new Rect(i % 2 * view.Width, i / 2 * view.Height, view.Width, view.Height));
                }
            }
            var strip = new RenderTargetBitmap((int)(2 * view.Width), (int)(moments.Length / 2 * view.Height), 96, 96, PixelFormats.Pbgra32);
            strip.Render(drawing);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(strip) } };
            using var file = System.IO.File.Create(System.IO.Path.Combine(folder, $"Movement {look} {name}.png"));
            png.Save(file);
        }
    });

    // ----------

    private static PresenterFrame Live(long id, string text, params (long Id, string Text)[] earlier) =>
        new("", text, true, true) { Id = id, Earlier = [.. earlier.Select(e => new EarlierSentence(e.Id, e.Text))] };

    private void Wait(double ms) => _ms += ms;

    private double Darkness(SubtitleView view)
    {
        var pixels = Pixels(view);
        double sum = 0;
        for (int i = 3; i < pixels.Length; i += 4) sum += pixels[i];
        return sum;
    }

    /// <summary>The least that is there in the next pictures, 10 ms apart.</summary>
    private double Least(SubtitleView view, int pictures)
    {
        double least = double.MaxValue;
        for (int i = 0; i < pictures; i++, Wait(10)) least = Math.Min(least, Darkness(view));
        return least;
    }

    private SubtitleView View(SubtitleLook look = SubtitleLook.YouTube, string to = "en", SubtitleMotion motion = SubtitleMotion.Smooth, int width = TextWidth)
    {
        var style = SubtitleStyle.Create(new AppSettings { Look = look, To = to, From = to }, 48);
        var view = new SubtitleView
        {
            Width = Math.Ceiling(width + 2 * style.PadX), Height = Math.Ceiling(style.MaxHeight + style.EarlierHeight),
            Motion = motion, Clock = () => TimeSpan.FromMilliseconds(_ms)
        };
        view.SetStyle(style, width, true);
        return view;
    }

    private static byte[] Pixels(SubtitleView view)
    {
        view.InvalidateVisual();
        view.Measure(new Size(view.Width, view.Height));
        view.Arrange(new Rect(0, 0, view.Width, view.Height));
        view.UpdateLayout();
        var picture = new RenderTargetBitmap((int)view.Width, (int)view.Height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(view);
        var pixels = new byte[picture.PixelWidth * picture.PixelHeight * 4];
        picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
        return pixels;
    }

    /// <summary>The biggest difference of a small block. Single pixels at the edges of letters may differ, nobody sees that.</summary>
    private static double Jump(byte[] a, byte[] b, int width)
    {
        const int size = 6;
        var sums = new Dictionary<(int, int), double>();
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i])
            {
                var block = (i / 4 % width / size, i / 4 / width / size);
                sums[block] = sums.GetValueOrDefault(block) + (a[i] - b[i]) / (4.0 * size * size);
            }
        return sums.Values.Select(Math.Abs).DefaultIfEmpty().Max();
    }

    private static int Difference(byte[] a, byte[] b) => a.Zip(b, (x, y) => Math.Abs(x - y)).Max();

    private static bool Same(byte[] a, byte[] b, int fromX, int toX)
    {
        int width = a.Length / 4;
        int row = (int)Math.Ceiling(TextWidth + 2 * 48 * 0.32), movie = (int)Math.Ceiling(TextWidth + 2 * 48 * 0.15);
        int w = width % row == 0 ? row : movie;
        for (int i = 0; i < a.Length; i++) if (i / 4 % w is var x && x >= fromX && x < toX && Math.Abs(a[i] - b[i]) > 2) return false;
        return true;
    }

    private static (int Left, int Top, int Right, int Bottom) Ink(SubtitleView view)
    {
        var pixels = Pixels(view);
        int width = (int)view.Width;
        int left = width, top = 9999, right = 0, bottom = 0;
        for (int i = 3; i < pixels.Length; i += 4)
            if (pixels[i] > 100)
            {
                int x = i / 4 % width, y = i / 4 / width;
                (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x + 1), Math.Max(bottom, y + 1));
            }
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
