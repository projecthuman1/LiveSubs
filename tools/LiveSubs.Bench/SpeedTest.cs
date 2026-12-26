// speed <a.wav> [b.wav ...] [setting=value ...] [+ setting=value ...] [show]
//
// How soon the finished translation of a sentence is there, how much of what was shown before was wrong, and what it costs.
// The real segmenter, planner and presenter run on a clock of their own: a decode and a translation take a fixed time that
// follows from their length, and the answers of the real engines are kept on disk. So the same settings always give the same
// numbers, however busy the PC is, and only new windows and new texts need the engines.
// "all words seen" = the whole sentence is translated on screen, finished or not. "each right word" = when a word of the finished
// translation came on screen to stay. "wrong on screen" = part of the time in which the text was changed later.
// Settings are the names in LiveSegmenterOptions and PipelineOptions (times in ms), threads=2, slow=1.5 (a busier PC) and
// shifts=3 (each clip played 3 times), anew=1 (the translator does not go on from the words on screen), traces=<folder> (for "calm");
// "+" starts another set, to compare. The folder for the answers is LIVESUBS_SPEED.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiveSubs.Core;
using LiveSubs.Core.Live;
using LiveSubs.Core.Pipeline;
using LiveSubs.Engines.Audio;
using LiveSubs.Engines.Speech;
using LiveSubs.Engines.Translate;

static class SpeedTest
{
    const int Rate = 16000;
    const double Tail = 6;      // silence after the clip, so that everything comes to its end

    public static async Task Run(string[] args, string models, string native)
    {
        var folder = Environment.GetEnvironmentVariable("LIVESUBS_SPEED") ?? Path.Combine(AppContext.BaseDirectory, "speed");
        await using var speech = new KnownSpeech(folder, Path.Combine(models, "parakeet-ultra"));
        await using var translator = new KnownTranslations(folder, Path.Combine(native, "llama"), Path.Combine(models, "hy-mt3", "Hy-MT3-1.8B-Q4_K_M.gguf"));
        bool show = args.Contains("show");
        var clips = args.Where(a => a.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)).ToList();
        var sets = string.Join(' ', args.Where(a => a.Contains('=') || a == "+")).Split('+', StringSplitOptions.TrimEntries).ToList();

        var loaded = new List<(string Name, float[] Samples, List<Word> Truth)>();
        foreach (var clip in clips)
        {
            var samples = new List<float>();
            await foreach (var c in new WavFileSource(clip, realTime: false).ReadAsync(default)) samples.AddRange(c.Samples16k);
            loaded.Add((Path.GetFileNameWithoutExtension(clip), [.. samples], await Truth(clip, folder, [.. samples], speech)));
        }

        Console.WriteLine($"{"",-10}   final after end   all words seen    begins  each right word   words     wrong      too short  word   lines cut  load         stood still");
        Console.WriteLine($"{"",-10}   mid  avg  90%     mid  avg  90%     mid     mid  avg  90%     taken back  on screen  to read    errors   in middle x real cores  longest >3 s");
        foreach (var set in sets)
        {
            var settings = set.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split('=')).ToDictionary(s => s[0], s => s[1], StringComparer.OrdinalIgnoreCase);
            Console.WriteLine(set.Length == 0 ? "as in the app" : set);
            settings.Remove("shifts", out var shifts);
            settings.Remove("traces", out var traces);
            var all = new List<Result>();
            foreach (var (name, clip, words) in loaded)
            {
                // Where the windows happen to begin and end makes a big difference, so each clip is played a few times, always a bit later.
                var results = new List<Result>();
                for (int k = 0; k < int.Parse(shifts ?? "1"); k++)
                {
                    var later = TimeSpan.FromSeconds(k * 0.23);
                    float[] samples = [.. new float[(int)(later.TotalSeconds * Rate)], .. clip];
                    var truth = words.ConvertAll(w => w with { Start = w.Start + later, End = w.End + later });
                    var play = new Play(settings, speech, translator, Path.Combine(native, "assets", "silero_vad.onnx"));
                    await play.RunAsync(samples);
                    if (traces is not null) Traces.Write(Path.Combine(traces, $"{name}{k}.trace"), play.Lines.Select(l => new Event(l.At, l.Line)));
                    results.Add(Score(play, truth, samples.Length / (double)Rate, show));
                    if (show) play.Print(truth);
                }
                var r = Result.Sum(results);
                all.Add(r);
                if (words.Count == 0) Console.WriteLine($"  {name,-8} {r.Lines} made-up lines, load {r.Busy:0.00} x, {r.Cores:0.0} cores");
                else Print(name, r);
            }
            if (all.Count(r => r.Final.Count > 0) > 1) Print("ALL", Result.Sum(all));
        }
    }


    /// <summary>speed cost [a.wav]: what a decode really takes here, for the numbers in Cost.</summary>
    public static async Task Measure(string clip, string models)
    {
        var samples = new List<float>();
        await foreach (var c in new WavFileSource(clip, realTime: false).ReadAsync(default)) samples.AddRange(c.Samples16k);
        var all = samples.ToArray();
        foreach (int threads in new[] { 2, 3, 4 })
        {
            await using var engine = new ParakeetEngine(Path.Combine(models, "parakeet-ultra"), threads);
            await engine.LoadAsync(default);
            foreach (int seconds in new[] { 1, 3, 6, 9, 12 })
            {
                List<(double Wall, double Cpu)> took = [];
                for (int k = 0; k < 9; k++)
                {
                    var (cpu, clock) = (Process.GetCurrentProcess().TotalProcessorTime, Stopwatch.StartNew());
                    await engine.DecodeAsync(all.AsMemory(k * 3 * Rate, seconds * Rate), default, "de", default);
                    if (k > 1) took.Add((clock.Elapsed.TotalSeconds, (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalSeconds));
                    await Task.Delay(100);
                }
                Console.WriteLine($"{threads} threads, {seconds,2} s: {took.Select(t => t.Wall).Order().ElementAt(3) * 1000:0} ms, processor {took.Select(t => t.Cpu).Order().ElementAt(3) * 1000:0} ms");
            }
        }
    }
    // ---------- Scores ----------

    sealed record Result(List<double> Final, List<double> Whole, List<double> Begun, List<double> Each, int TakenBack, int Shown, double Wrong, double OnScreen,
        int Hurried, int Lines, int Split, int Errors, int Words, double Busy, double Cores, List<double> Still)
    {
        public static Result Sum(List<Result> r) => new([.. r.SelectMany(x => x.Final)], [.. r.SelectMany(x => x.Whole)], [.. r.SelectMany(x => x.Begun)], [.. r.SelectMany(x => x.Each)],
            r.Sum(x => x.TakenBack), r.Sum(x => x.Shown), r.Sum(x => x.Wrong), r.Sum(x => x.OnScreen), r.Sum(x => x.Hurried), r.Sum(x => x.Lines), r.Sum(x => x.Split),
            r.Sum(x => x.Errors), r.Sum(x => x.Words), r.Average(x => x.Busy), r.Average(x => x.Cores), [.. r.SelectMany(x => x.Still)]);
    }

    static void Print(string name, Result r)
    {
        static double At(List<double> v, double part) => v.Order().ElementAtOrDefault((int)(v.Count * part));
        static double Avg(List<double> v) => v.DefaultIfEmpty().Average();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {name,-8} {At(r.Final, .5),5:0.00}{Avg(r.Final),5:0.00}{At(r.Final, .9),5:0.0}   {At(r.Whole, .5),5:0.00}{Avg(r.Whole),5:0.00}{At(r.Whole, .9),5:0.0}   {At(r.Begun, .5),5:0.00}   {At(r.Each, .5),5:0.00}{Avg(r.Each),5:0.00}{At(r.Each, .9),5:0.0}   {r.TakenBack,4} of {r.Shown,-4}{r.Wrong / Math.Max(1, r.OnScreen),6:P0}    {r.Hurried,3} of {r.Lines,-3} {100.0 * r.Errors / Math.Max(1, r.Words),5:0.0} %{r.Lines,5} {r.Split,3}   {r.Busy,5:0.00} {r.Cores,5:0.0}  {r.Still.DefaultIfEmpty().Max(),6:0.0} {r.Still.Count(s => s > 3),3}"));
    }

    static Result Score(Play play, List<Word> truth, double seconds, bool show)
    {
        var finals = play.Lines.Where(l => l.Line is { IsFinal: true, Original.Length: > 0 }).ToList();
        // Every written word with the line it is in and its place there.
        var written = finals.SelectMany((f, i) => f.Line.Original.Split(' ').Select((w, k) => (Key: TextFilters.Normalize(w), Line: i, At: k))).Where(w => w.Key.Length > 0).ToList();
        var match = Align([.. truth.Select(w => TextFilters.Normalize(w.Text))], [.. written.Select(w => w.Key)], out int errors);

        List<double> final = [], whole = [], begun = [];
        for (int i = 0, first = 0; i < truth.Count; i++)
        {
            bool ends = i == truth.Count - 1 || TextFilters.EndsSentence(truth[i].Text, truth[i + 1].Text);
            if (!ends) continue;
            int hit = i, start = first;
            while (hit >= first && match[hit] < 0) hit--;
            first = i + 1;
            if (hit <= i - 3 || hit < 0 || match[hit] < 0) continue;    // its end was not understood at all: counted as word errors
            double end = truth[i].End.TotalSeconds;
            var (key, line, at) = written[match[hit]];
            var id = finals[line].Line.SentenceId;
            final.Add(finals[line].At - end);
            var steps = play.Lines.Where(l => l.Line.SentenceId == id).ToList();
            bool Has(string text) => Place(text) >= 0;
            int Place(string text) { var w = text.Split(' '); return Enumerable.Range(0, w.Length).Where(k => Math.Abs(k - at) <= 2 && TextFilters.Normalize(w[k]) == key).DefaultIfEmpty(-1).Last(); }
            whole.Add(steps.First(l => l.Line.IsFinal || (Has(l.Source) && (l.Complete || l.Source.Split(' ').Length - 1 - Place(l.Source) >= 3))).At - end);
            while (match[start] < 0) start++;
            (key, line, at) = written[match[start]];
            id = finals[line].Line.SentenceId;
            begun.Add(play.Lines.First(l => l.Line.SentenceId == id && (l.Line.IsFinal || (l.Line.Translation.Length > 0 && Has(l.Source)))).At - truth[start].Start.TotalSeconds);
        }

        // Lines that end where the speaker did not end a sentence.
        var cut = Enumerable.Range(0, Math.Max(0, truth.Count - 1)).Where(i => match[i] >= 0 && match[i] + 1 < written.Count && written[match[i]].Line != written[match[i] + 1].Line
            && !TextFilters.EndsSentence(truth[i].Text, truth[i + 1].Text)).ToList();
        if (show) foreach (int i in cut) Console.WriteLine("    cut: " + string.Join(' ', truth.Skip(i - 5).Take(6).Select(w => w.Text)) + " | " + string.Join(' ', truth.Skip(i + 1).Take(5).Select(w => w.Text)));
        // For every word of a finished translation: when it was on screen to stay, after the moment it was said (roughly: evenly spread).
        List<double> words = [];
        foreach (var f in finals)
        {
            string[] last = Keys(f.Line.Translation);
            var steps = play.Lines.Where(l => l.Line.SentenceId == f.Line.SentenceId).Reverse().ToList();
            for (int k = 0; k < last.Length; k++)
                words.Add(steps.TakeWhile(l => Common(Keys(l.Line.Translation), last) > k).Last().At - f.Line.Start.TotalSeconds - (f.Line.End - f.Line.Start).TotalSeconds * (k + 1) / last.Length);
        }

        // How long the translation of a sentence stood still on screen while its original went on by three words or more.
        List<double> still = [];
        foreach (var line in play.Lines.GroupBy(l => l.Line.SentenceId))
        {
            var since = line.First();
            var before = since;
            foreach (var step in line)
            {
                if (step.Line.Translation != since.Line.Translation || step.Line.IsFinal)
                {
                    if (before.Line.Original.Split(' ').Length - since.Line.Original.Split(' ').Length >= 3) still.Add(step.At - since.At);
                    since = step;
                }
                before = step;
            }
        }

        int back = 0, shown = 0;
        double wrong = 0, onScreen = 0;
        foreach (var line in play.Lines.GroupBy(l => l.Line.SentenceId))
        {
            var steps = line.Where(l => l.Line.Translation.Length > 0).ToList();
            if (steps.Count == 0) continue;
            string[] last = Keys(steps[^1].Line.Translation);
            for (int k = 0; k + 1 < steps.Count; k++)
            {
                string[] now = Keys(steps[k].Line.Translation), next = Keys(steps[k + 1].Line.Translation);
                back += now.Length - Common(now, next);
                double time = steps[k + 1].At - steps[k].At;
                onScreen += time;
                if (Common(now, last) < now.Length) wrong += time;
            }
            shown += last.Length;
        }
        return new Result(final, whole, begun, words, back, shown, wrong, onScreen, play.Hurried, finals.Count, cut.Count, errors, truth.Count, play.Busy / seconds, play.Cpu / seconds, still);

        static string[] Keys(string text) => [.. text.Split(' ').Select(TextFilters.Normalize).Where(k => k.Length > 0)];
        static int Common(string[] a, string[] b) { int n = 0; while (n < a.Length && n < b.Length && a[n] == b[n]) n++; return n; }
    }

    /// <summary>For every word of a the matching word of b, or -1.</summary>
    static int[] Align(string[] a, string[] b, out int errors)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++)
            for (int j = 0; j <= b.Length; j++)
                d[i, j] = i == 0 ? j : j == 0 ? i : Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        errors = d[a.Length, b.Length];
        var match = new int[a.Length];
        Array.Fill(match, -1);
        for (int i = a.Length, j = b.Length; i > 0 && j > 0;)
        {
            if (d[i, j] == d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1)) { i--; j--; if (a[i] == b[j]) match[i] = j; }
            else if (d[i, j] == d[i - 1, j] + 1) i--;
            else j--;
        }
        return match;
    }

    // ---------- What was really said ----------

    /// <summary>The file "talk.truth" in the folder: a word, its start and its end in seconds on each line. When it is not there it
    /// is made with one decode for every 20 s or so, cut in pauses; then read it and correct it by hand.</summary>
    static async Task<List<Word>> Truth(string clip, string folder, float[] samples, KnownSpeech speech)
    {
        var file = Path.Combine(folder, Path.GetFileNameWithoutExtension(clip) + ".truth");
        if (!File.Exists(file))
        {
            var words = new List<Word>();
            for (int from = 0; from < samples.Length;)
            {
                int to = Math.Min(samples.Length, from + 20 * Rate);
                if (to < samples.Length) to = Enumerable.Range(0, 100).Select(k => to - 5 * Rate + k * Rate / 20).MinBy(k => samples.AsSpan(k, Rate / 5).ToArray().Sum(Math.Abs)) + Rate / 10;
                words.AddRange(await speech.AskAsync(samples.AsMemory(from, to - from), TimeSpan.FromSeconds(from / (double)Rate)));
                from = to;
            }
            File.WriteAllLines(file, words.Select(w => string.Create(CultureInfo.InvariantCulture, $"{w.Text}\t{w.Start.TotalSeconds:0.00}\t{w.End.TotalSeconds:0.00}")));
        }
        return [.. File.ReadLines(file).Where(l => l.Length > 0).Select(l => l.Split('\t')).Select(p => new Word(p[0],
            TimeSpan.FromSeconds(double.Parse(p[1], CultureInfo.InvariantCulture)), TimeSpan.FromSeconds(double.Parse(p[2], CultureInfo.InvariantCulture))))];
    }

    // ---------- One run ----------

    sealed record Step(double At, SubtitleLine Line, string Source, bool Complete);

    /// <summary>One clip with one set of settings. The clock only moves on when nobody has anything left to do.</summary>
    sealed class Play : ISpeechEngine
    {
        readonly KnownSpeech _speech;
        readonly KnownTranslations _translator;
        readonly LiveSegmenter _segmenter;
        readonly SileroVad _vad;
        readonly TranslationPlanner _planner;
        readonly SubtitlePresenter _presenter;
        readonly int _threads;
        readonly double _slow;
        readonly ConcurrentQueue<CaptionUpdate> _updates = new();
        readonly Dictionary<long, (string Source, string Full)> _translated = [];
        readonly List<string> _log = [];
        double _now;
        int _seen;
        volatile TaskCompletionSource<IReadOnlyList<Word>>? _decode;
        IReadOnlyList<Word> _words = [];
        double _decodeEnds;
        TranslationPlanner.Job? _job;
        string? _translation;
        double _jobEnds, _wake = double.MaxValue;
        (string Text, double Since) _screen = ("", 0);

        public List<Step> Lines { get; } = [];
        public double Busy { get; private set; }
        public double Cpu { get; private set; }
        public int Hurried { get; private set; }

        public Play(Dictionary<string, string> settings, KnownSpeech speech, KnownTranslations translator, string vad)
        {
            (_speech, _translator) = (speech, translator);
            var rest = new Dictionary<string, string>(settings, StringComparer.OrdinalIgnoreCase);
            _threads = rest.Remove("threads", out var t) ? int.Parse(t) : 2;
            _slow = rest.Remove("slow", out var s) ? double.Parse(s, CultureInfo.InvariantCulture) : 1;
            bool anew = rest.Remove("anew", out var a) && a == "1";
            var live = new LiveSegmenterOptions { Language = "de" };
            var pipeline = new PipelineOptions { From = "de", To = "en" };
            foreach (var (name, value) in rest)
            {
                object target = typeof(LiveSegmenterOptions).GetProperty(name) is null ? pipeline : live;
                var p = target.GetType().GetProperty(name) ?? throw new ArgumentException("No such setting: " + name);
                var type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                p.SetValue(target, type == typeof(TimeSpan) ? TimeSpan.FromMilliseconds(double.Parse(value, CultureInfo.InvariantCulture))
                    : type.IsEnum ? Enum.Parse(type, value) : Convert.ChangeType(value, type, CultureInfo.InvariantCulture));
            }
            _vad = new SileroVad(vad);
            _segmenter = new LiveSegmenter(this, _vad, live);
            _presenter = new SubtitlePresenter(new PresenterOptions(), () => TimeSpan.FromSeconds(_now));
            _planner = new TranslationPlanner(pipeline, Emit, p => _log.Add("problem: " + p), translatorGoesOn: () => !anew);
        }

        public async Task RunAsync(float[] samples)
        {
            using (_vad)
                await foreach (var update in _segmenter.RunAsync(Sound(samples), default)) _updates.Enqueue(update);
            if (_job is not null || _planner.HasFinals || !_updates.IsEmpty) throw new InvalidOperationException("The clip ended too early.");
        }

        // The segmenter asks for the next piece only after it has dealt with the last one, so this is the place where time passes.
        async IAsyncEnumerable<AudioChunk> Sound(float[] samples)
        {
            for (int at = 0; at < samples.Length + Tail * Rate; at += IVad.FrameSize)
            {
                var chunk = new float[IVad.FrameSize];
                if (at < samples.Length) samples.AsSpan(at, Math.Min(chunk.Length, samples.Length - at)).CopyTo(chunk);
                await WaitUntil((at + IVad.FrameSize) / (double)Rate);
                yield return new AudioChunk(chunk, TimeSpan.FromSeconds(at / (double)Rate));
            }
        }

        async Task WaitUntil(double due)
        {
            while (true)
            {
                await Settle();
                double next = Math.Min(_decode is null ? double.MaxValue : _decodeEnds, Math.Min(_job is null ? double.MaxValue : _jobEnds, _wake));
                if (next > due) break;
                _now = Math.Max(_now, next);
                if (_decode is { } done && _decodeEnds <= _now) { _decode = null; done.SetResult(_words); }
                else if (_job is { } job && _jobEnds <= _now)
                {
                    _job = null;
                    if (_translation is not null && (!job.Sentence.Finished || job.Request.Text == job.Sentence.Text)) _translated[job.Sentence.Id] = (job.Request.Text, _translation);
                    _planner.Done(job, _translation, broken: false);
                }
            }
            _now = due;
            Look();
        }

        /// <summary>Waits until the segmenter has used the last result, then hands its news to the planner.</summary>
        async Task Settle()
        {
            while ((_segmenter.Decoding && _decode is null) || _segmenter.Sent != _seen + _updates.Count) await Task.Yield();
            while (_updates.TryDequeue(out var update))
            {
                _seen++;
                _planner.Caption(update);
            }
            if (_planner.RunningIsUseless && _translation is not null) (_translation, _jobEnds) = (null, Math.Min(_jobEnds, _now + 0.02));
            _wake = double.MaxValue;
            if (_job is not null) return;
            if (_planner.Next(TimeSpan.FromSeconds(_now), out var wake) is { } job)
            {
                _translation = await _translator.AskAsync(job.Request);
                _jobEnds = _now + Cost.Translate(job.Request.Text, _translation);
                _job = job;
            }
            else if (wake is { } w) _wake = w.TotalSeconds + 0.001;    // a little later, or rounding makes it ask at the same time for ever
        }

        void Emit(SubtitleLine line)
        {
            var (source, full) = _translated.GetValueOrDefault(line.SentenceId, ("", ""));
            Lines.Add(new Step(_now, line, source, line.Translation == full));
            _presenter.Push(line);
            _log.Add($"{_now,6:0.00} {(line.IsFinal ? "FINAL" : "     ")} {line.Original}  =>  {line.Translation}");
            Look();
        }

        /// <summary>A finished translation that leaves the screen before it could be read, at 20 characters a second.</summary>
        void Look()
        {
            var text = _presenter.Tick().Translation;
            if (text == _screen.Text) return;
            if (Lines.Any(l => l.Line.IsFinal && l.Line.Translation == _screen.Text) && !text.StartsWith(_screen.Text)
                && _now - _screen.Since < Math.Min(84, _screen.Text.Length) / 20.0 - 0.1) Hurried++;
            _screen = (text, _now);
        }

        public void Print(List<Word> truth)
        {
            foreach (var l in _log) Console.WriteLine("    " + l);
            Console.WriteLine("    said: " + string.Join(' ', truth.Select(w => w.Text)));
        }

        // The engine the segmenter sees.
        public string Name => _speech.Name;
        public IReadOnlySet<string> Languages { get; } = new HashSet<string> { "de" };
        public Task LoadAsync(CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => default;
        public async Task<IReadOnlyList<Word>> DecodeAsync(ReadOnlyMemory<float> window, TimeSpan start, string? lang, CancellationToken ct)
        {
            _words = await _speech.AskAsync(window, start);
            double seconds = window.Length / (double)Rate, time = Cost.Decode(seconds, _threads) * _slow;
            _decodeEnds = _now + time;
            Busy += time;
            Cpu += Cost.DecodeCpu(seconds, _threads);
            _log.Add($"{_now,6:0.00}   {start.TotalSeconds:0.0}-{start.TotalSeconds + seconds:0.0} {time:0.00} s: {string.Join(' ', _words.Select(w => w.Text))}");
            var wait = new TaskCompletionSource<IReadOnlyList<Word>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _decode = wait;
            return await wait.Task;
        }
    }

    // ---------- What things cost (seconds) ----------

    static class Cost
    {
        // Medians on a six-core desktop processor with other programs running ("speed cost"). The processor time is higher than time x threads,
        // because the threads of the engine keep turning for a moment while they wait.
        public static double Decode(double window, int threads) => threads switch { 1 => 0.15 + 0.14 * window, 2 => 0.10 + 0.085 * window, 3 => 0.07 + 0.068 * window, _ => 0.07 + 0.062 * window };
        public static double DecodeCpu(double window, int threads) => threads switch { 1 => 0.3 + 0.17 * window, 2 => 0.5 + 0.2 * window, 3 => 0.5 + 0.32 * window, _ => 0.5 + 0.55 * window };
        public static double Translate(string text, string translation) => 0.1 + translation.Length * 0.002;
    }

    // ---------- Engines whose answers are kept ----------

    sealed class KnownSpeech(string folder, string model) : IAsyncDisposable
    {
        readonly Known _known = new(Path.Combine(folder, "speech.jsonl"));
        ParakeetEngine? _engine;
        public string Name => "Parakeet";

        public async Task<IReadOnlyList<Word>> AskAsync(ReadOnlyMemory<float> window, TimeSpan start)
        {
            var key = Convert.ToHexString(SHA1.HashData(MemoryMarshal.AsBytes(window.Span)));
            if (!_known.TryGet(key, out var text))
            {
                if (_engine is null) await (_engine = new ParakeetEngine(model, 4)).LoadAsync(default);
                var words = await _engine.DecodeAsync(window, default, "de", default);
                _known.Add(key, text = string.Join('\t', words.Select(w => $"{w.Text}\t{w.Start.Ticks}\t{w.End.Ticks}")));
            }
            var p = text.Split('\t');
            return [.. Enumerable.Range(0, p.Length / 3).Select(i => new Word(p[3 * i], start + new TimeSpan(long.Parse(p[3 * i + 1])), start + new TimeSpan(long.Parse(p[3 * i + 2]))))];
        }

        public ValueTask DisposeAsync() { _known.Dispose(); return _engine?.DisposeAsync() ?? default; }
    }

    sealed class KnownTranslations(string folder, string llama, string model) : IAsyncDisposable
    {
        readonly Known _known = new(Path.Combine(folder, "translations.jsonl"));
        LlamaTranslator? _translator;

        public async Task<string> AskAsync(TranslationRequest r)
        {
            string key = r.Keep.Length == 0 ? r.Text : r.Text + '\n' + r.Keep;
            if (_known.TryGet(key, out var text)) return text;
            if (_translator is null) await (_translator = new LlamaTranslator(llama, model)).LoadAsync(default);
            _known.Add(key, text = await _translator.TranslateAsync(r, default));
            return text;
        }

        public ValueTask DisposeAsync() { _known.Dispose(); return _translator?.DisposeAsync() ?? default; }
    }

    /// <summary>Questions and answers, one pair on each line of a file that only grows.</summary>
    sealed class Known : IDisposable
    {
        readonly Dictionary<string, string> _answers = [];
        readonly StreamWriter _file;

        public Known(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                    if (JsonSerializer.Deserialize<string[]>(line) is [var key, var answer]) _answers[key] = answer;
            _file = new StreamWriter(path, append: true) { AutoFlush = true };
        }

        public bool TryGet(string key, out string answer) => _answers.TryGetValue(key, out answer!);
        public void Add(string key, string answer) => _file.WriteLine(JsonSerializer.Serialize(new[] { key, _answers[key] = answer }));
        public void Dispose() => _file.Dispose();
    }
}
