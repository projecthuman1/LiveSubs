using System.Globalization;
using System.Text;
using LiveSubs.Core;

namespace LiveSubs.Engines.Storage;

/// <summary>Turns a saved session into the text of a file.</summary>
public static class HistoryExport
{
    private const int CharactersPerLine = 42;      // usual limit for film subtitles; also what the design uses on screen
    private const int LinesPerText = 2;
    private const double ReadingSpeed = 20;        // characters per second, as on screen
    private static readonly TimeSpan MinCue = TimeSpan.FromSeconds(1);

    public static string Create(SessionInfo session, IReadOnlyList<HistoryLine> lines, ExportFormat format, ExportText text)
    {
        lines = OnOneClock(lines);
        return format switch
        {
            ExportFormat.Txt => Txt(session, lines, text),
            ExportFormat.Srt => Srt(lines, text),
            ExportFormat.Csv => Csv(lines, text, CsvSeparator()),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    /// <summary>Line times count from the start of listening. If listening was restarted within the session the clock jumps back;
    /// the lines after that are moved to where they belong, using the time of day.</summary>
    private static List<HistoryLine> OnOneClock(IReadOnlyList<HistoryLine> lines)
    {
        var result = new List<HistoryLine>(lines.Count);
        var shift = TimeSpan.Zero;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (i > 0 && line.Start + TimeSpan.FromSeconds(5) < lines[i - 1].Start)
                shift = result[^1].End + (line.At - lines[i - 1].At) - line.End;
            result.Add(line with { Start = line.Start + shift, End = line.End + shift });
        }
        return result;
    }

    /// <summary>The chosen texts of a line, original first. Empty ones are left out, and so is a translation that equals the
    /// original (same language in and out).</summary>
    private static List<string> Texts(HistoryLine line, ExportText text)
    {
        var (original, translation) = (SubtitleText.Clean(line.Original), SubtitleText.Clean(line.Translation));
        string[] chosen = text switch
        {
            ExportText.Original => [original],
            ExportText.Translation => [translation],
            _ => [original, translation],
        };
        return [.. chosen.Where(t => t.Length > 0).Distinct()];
    }

    private static string Txt(SessionInfo session, IReadOnlyList<HistoryLine> lines, ExportText text)
    {
        var file = new StringBuilder();
        file.Append(string.Create(CultureInfo.InvariantCulture, $"LiveSubs, {session.Started:yyyy-MM-dd HH:mm}, {session.From} to {session.To}\r\n\r\n"));
        foreach (var line in lines)
        {
            var texts = Texts(line, text);
            for (var i = 0; i < texts.Count; i++)
                file.Append(i == 0 ? $"[{Clock(line.Start)}] " : "           ").Append(texts[i]).Append("\r\n");
            if (texts.Count > 0 && text == ExportText.Both) file.Append("\r\n");
        }
        return file.ToString();
    }

    private static string Srt(IReadOnlyList<HistoryLine> lines, ExportText text)
    {
        var cues = lines.SelectMany(line => Cues(line, Texts(line, text))).ToList();
        var file = new StringBuilder();
        var previousEnd = TimeSpan.Zero;
        for (var i = 0; i < cues.Count; i++)
        {
            var (start, end, rows) = cues[i];
            if (start < previousEnd) start = previousEnd;
            // Stay long enough to be read, but only into a pause; the minimum counts even if it pushes the next one back a little.
            var readable = start + TimeSpan.FromSeconds(rows.Sum(r => r.Length) / ReadingSpeed);
            if (end < readable) end = readable;
            if (i + 1 < cues.Count && end > cues[i + 1].Start) end = cues[i + 1].Start;
            if (end < start + MinCue) end = start + MinCue;
            previousEnd = end;

            file.Append(i + 1).Append("\r\n")
                .Append(Clock(start)).Append($",{start.Milliseconds:000} --> ").Append(Clock(end)).Append($",{end.Milliseconds:000}\r\n");
            foreach (var row in rows) file.Append(row).Append("\r\n");
            file.Append("\r\n");
        }
        return file.ToString();
    }

    /// <summary>A long sentence becomes several cues, so no more than two rows per language are on screen. Original and
    /// translation are cut into the same number of parts and stay together.</summary>
    private static IEnumerable<(TimeSpan Start, TimeSpan End, List<string> Rows)> Cues(HistoryLine line, List<string> texts)
    {
        if (texts.Count == 0) yield break;
        // "-->" inside the text would be read as a time row.
        texts = [.. texts.Select(t => t.Replace("-->", "→"))];
        var length = line.End > line.Start ? line.End - line.Start : TimeSpan.Zero;
        var rows = texts.Max(t => SubtitleText.Wrap(t, CharactersPerLine).Count);
        var parts = Math.Clamp((rows + LinesPerText - 1) / LinesPerText, 1, Math.Max(1, (int)(length / MinCue)));
        var pieces = texts.Select(t => SubtitleText.Split(t, parts)).ToList();
        for (var i = 0; i < parts; i++)
        {
            var cue = pieces.SelectMany(p => SubtitleText.Wrap(p[i], CharactersPerLine)).ToList();
            if (cue.Count > 0) yield return (line.Start + length * i / parts, line.Start + length * (i + 1) / parts, cue);
        }
    }

    private static string Csv(IReadOnlyList<HistoryLine> lines, ExportText text, char separator)
    {
        var file = new StringBuilder();
        void Row(IEnumerable<string> cells) => file.AppendJoin(separator, cells.Select(Cell)).Append("\r\n");
        IEnumerable<string> Chosen(string original, string translation) => text switch
        {
            ExportText.Original => [original],
            ExportText.Translation => [translation],
            _ => [original, translation],
        };
        Row(["Date", "Time", "Start", "End", .. Chosen("Original", "Translation")]);
        foreach (var line in lines)
            Row([line.At.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), line.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                Clock(line.Start), Clock(line.End), .. Chosen(line.Original, line.Translation)]);
        return file.ToString();
    }

    /// <summary>Always quoted. Spreadsheets run a cell that starts with one of these signs as a formula, and the text comes from
    /// whatever was playing; a leading apostrophe makes it plain text.</summary>
    private static string Cell(string value)
    {
        value = value.Trim();
        if (value.Length > 0 && "=+-@＝＋－＠".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>Excel splits columns at the list separator of the Windows region, which is ";" in Germany, not ",".</summary>
    private static char CsvSeparator() => CultureInfo.CurrentCulture.TextInfo.ListSeparator.Trim() == ";" ? ';' : ',';

    private static string Clock(TimeSpan t) => string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}");
}
