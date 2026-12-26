using System.Globalization;
using System.Text.RegularExpressions;
using LiveSubs.Core;
using LiveSubs.Engines.Storage;
using Xunit;

namespace LiveSubs.Tests.Storage;

public sealed partial class HistoryExportTests
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 4, 12, 0, 0, TimeSpan.FromHours(1));
    private static readonly SessionInfo Session = new(1, Noon, null, "de", "en", "All sound", 1);

    private static HistoryLine Line(double start, double end, string original, string translation, double? at = null) =>
        new(1, 1, Noon.AddSeconds(at ?? end), TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), original, translation);

    private sealed record Cue(TimeSpan Start, TimeSpan End, string[] Rows);

    /// <summary>Reads the file the way a player does, and checks what must hold for every file.</summary>
    private static List<Cue> Srt(ExportText text, params HistoryLine[] lines)
    {
        var file = HistoryExport.Create(Session, lines, ExportFormat.Srt, text);
        var cues = new List<Cue>();
        foreach (var block in file.Split("\r\n\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var rows = block.Split("\r\n");
            Assert.Equal((cues.Count + 1).ToString(), rows[0]);
            var time = TimeRow().Match(rows[1]);
            Assert.True(time.Success, rows[1]);
            var numbers = time.Groups.Values.Skip(1).Select(g => int.Parse(g.Value)).ToArray();
            var cue = new Cue(new TimeSpan(0, numbers[0], numbers[1], numbers[2], numbers[3]),
                new TimeSpan(0, numbers[4], numbers[5], numbers[6], numbers[7]), rows[2..]);
            Assert.True(cue.End - cue.Start >= TimeSpan.FromSeconds(1), "Too short: " + rows[1]);
            if (cues.Count > 0) Assert.True(cue.Start >= cues[^1].End, "Overlap: " + rows[1]);
            Assert.NotEmpty(cue.Rows);
            Assert.All(cue.Rows, r => Assert.InRange(r.Length, 1, 42));
            cues.Add(cue);
        }
        return cues;
    }

    [GeneratedRegex(@"^(\d{2,}):(\d\d):(\d\d),(\d{3}) --> (\d{2,}):(\d\d):(\d\d),(\d{3})$")] private static partial Regex TimeRow();

    [Fact]
    public void Srt_puts_the_translation_under_the_original()
    {
        var cue = Assert.Single(Srt(ExportText.Both, Line(3661.5, 3664.25, "Hallo Welt.", "Hello world.")));
        Assert.Equal((new TimeSpan(0, 1, 1, 1, 500), new TimeSpan(0, 1, 1, 4, 250)), (cue.Start, cue.End));
        Assert.Equal(["Hallo Welt.", "Hello world."], cue.Rows);
    }

    [Fact]
    public void Srt_never_overlaps_and_short_ones_stay_a_second()
    {
        var cues = Srt(ExportText.Original, Line(1, 4, "Eins", ""), Line(3.5, 3.6, "Zwei", ""), Line(3.7, 3.8, "Drei", ""), Line(20, 22, "Vier", ""));
        Assert.Equal([1, 3.5, 4.5, 20], cues.Select(c => c.Start.TotalSeconds));
        Assert.Equal([3.5, 4.5, 5.5, 22], cues.Select(c => c.End.TotalSeconds));
    }

    [Fact]
    public void Srt_stays_long_enough_to_read_when_there_is_a_pause()
    {
        var text = new string('a', 30) + " " + new string('b', 29);   // 60 characters: 3 seconds
        Assert.Equal(13 - 0.05, Srt(ExportText.Original, Line(10, 11, text, ""))[0].End.TotalSeconds, 3);
        Assert.Equal(12, Srt(ExportText.Original, Line(10, 11, text, ""), Line(12, 14, "Next", ""))[0].End.TotalSeconds, 3);
    }

    [Fact]
    public void Srt_cuts_long_sentences_into_pairs_that_belong_together()
    {
        var german = string.Join(' ', Enumerable.Range(1, 40).Select(i => $"wort{i}"));
        var english = string.Join(' ', Enumerable.Range(1, 40).Select(i => $"word{i}"));
        var cues = Srt(ExportText.Both, Line(0, 16, german, english));

        Assert.InRange(cues.Count, 3, 5);
        Assert.All(cues, c => Assert.InRange(c.Rows.Length, 2, 4));
        Assert.InRange(cues[^1].Start.TotalSeconds, 10, 14);
        Assert.Equal(german + " " + english, string.Join(' ', cues.SelectMany(c => c.Rows.Where(r => r.StartsWith("wort")))
            .Concat(cues.SelectMany(c => c.Rows.Where(r => r.StartsWith("word"))))));
    }

    [Fact]
    public void Srt_breaks_text_without_spaces_and_very_long_words()
    {
        var chinese = string.Concat(Enumerable.Repeat("今天天气很好，我们去公园吧。", 4));
        var cues = Srt(ExportText.Both, Line(0, 10, chinese, new string('x', 100)));
        Assert.Equal(chinese, string.Concat(cues.SelectMany(c => c.Rows.Where(r => r[0] != 'x'))));
        Assert.Equal(100, cues.SelectMany(c => c.Rows).Where(r => r[0] == 'x').Sum(r => r.Length));
        Assert.All(cues.SelectMany(c => c.Rows), r => Assert.False(r[0] is '，' or '。'));
    }

    [Fact]
    public void Srt_is_not_confused_by_the_text()
    {
        var cues = Srt(ExportText.Both, Line(0, 2, "a\r\n\r\n2\r\n00:00:01,000 --> 00:00:02,000", "b"), Line(3, 4, " ", ""), Line(5, 6, "Same", "Same"));
        Assert.Equal(2, cues.Count);
        Assert.Equal(["Same"], cues[1].Rows);
    }

    [Fact]
    public void Lines_after_a_restart_of_listening_follow_the_earlier_ones()
    {
        var cues = Srt(ExportText.Original, Line(100, 102, "Vorher", "", at: 102), Line(1, 3, "Nachher", "", at: 162));
        Assert.Equal([100, 160], cues.Select(c => c.Start.TotalSeconds));
    }

    [Fact]
    public void Txt_is_easy_to_read()
    {
        HistoryLine[] lines = [Line(5, 6, "Hallo.", "Hello."), Line(65, 66, "Tschüss.", "Bye.")];
        Assert.Equal("LiveSubs, 2026-03-04 12:00, de to en\r\n\r\n[00:00:05] Hallo.\r\n           Hello.\r\n\r\n[00:01:05] Tschüss.\r\n           Bye.\r\n\r\n",
            HistoryExport.Create(Session, lines, ExportFormat.Txt, ExportText.Both));
        Assert.EndsWith("\r\n\r\n[00:00:05] Hello.\r\n[00:01:05] Bye.\r\n", HistoryExport.Create(Session, lines, ExportFormat.Txt, ExportText.Translation));
    }

    [Theory]
    [InlineData("en-US", ",")]
    [InlineData("de-DE", ";")]
    [InlineData("ar-EG", null)]
    public void Csv_opens_in_columns_and_runs_no_formulas(string culture, string? separator)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(culture);
        try
        {
            var rows = HistoryExport.Create(Session, [Line(1, 2, "=HYPERLINK(\"http://x\")", "Er sagte: \"ja; nein, doch\""), Line(3, 4, "-5 Grad", "+1")],
                ExportFormat.Csv, ExportText.Both).Split("\r\n");
            separator ??= rows[0][6].ToString();
            Assert.Contains(separator, new[] { ",", ";" });
            Assert.Equal(string.Join(separator, "\"Date\"", "\"Time\"", "\"Start\"", "\"End\"", "\"Original\"", "\"Translation\""), rows[0]);
            Assert.Equal(string.Join(separator, "\"2026-03-04\"", "\"12:00:02\"", "\"00:00:01\"", "\"00:00:02\"",
                "\"'=HYPERLINK(\"\"http://x\"\")\"", "\"Er sagte: \"\"ja; nein, doch\"\"\""), rows[1]);
            Assert.EndsWith("\"'-5 Grad\"" + separator + "\"'+1\"", rows[2]);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }
}
