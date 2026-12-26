using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace LiveSubs.Tests.Speech;

/// <summary>Runs only on a PC that has the models and the test recordings. Takes names of the paths in SpeechTestData.</summary>
public sealed class ModelFactAttribute : FactAttribute
{
    public ModelFactAttribute(params string[] needed)
    {
        var paths = needed.Select(name => (string)typeof(SpeechTestData).GetField(name)!.GetValue(null)!);
        if (paths.FirstOrDefault(p => !Path.Exists(p)) is { } missing) Skip = "Not on this PC: " + missing;
    }
}

static class SpeechTestData
{
    public static readonly string Parakeet = Path.Combine(TestFiles.Models, "parakeet-ultra");
    public static readonly string WhisperFile = Path.Combine(TestFiles.Models, @"whisper-turbo\ggml-large-v3-turbo-q5_0.bin");
    public static readonly string Vad = Path.Combine(TestFiles.Native, @"assets\silero_vad.onnx");
    public static readonly string Voices = Path.Combine(TestFiles.Native, @"assets\voice-prints.onnx");
    public static readonly string Fleurs = TestFiles.Clips;

    /// <summary>German clips with their text.</summary>
    public static IEnumerable<(float[] Samples, string Text)> Clips(int count) =>
        File.ReadLines(Fleurs + @"\de_dev.tsv").Select(l => l.Split('\t')).Take(count).Select(r => (Wav(Fleurs + @"\dev\" + r[1]), r[2]));

    /// <summary>The same sentence, read by two people.</summary>
    public static IEnumerable<(float[] One, float[] Other)> TwoReaders(int count) =>
        File.ReadLines(Fleurs + @"\de_dev.tsv").Select(l => l.Split('\t')).GroupBy(r => r[0]).Select(g => g.Select(r => Fleurs + @"\dev\" + r[1]).ToList())
            .Where(files => files.Count > 1).Take(count).Select(files => (Wav(files[0]), Wav(files[1])));

    static float[] Wav(string path)
    {
        var b = File.ReadAllBytes(path);
        int i = 12;
        while (Encoding.ASCII.GetString(b, i, 4) != "data") i += 8 + BitConverter.ToInt32(b, i + 4);
        int bytes = BitConverter.ToInt16(b, 34) / 8, n = Math.Min(BitConverter.ToInt32(b, i + 4), b.Length - i - 8) / bytes;
        return [.. Enumerable.Range(0, n).Select(k => bytes == 2 ? BitConverter.ToInt16(b, i + 8 + 2 * k) / 32768f : BitConverter.ToSingle(b, i + 8 + 4 * k))];
    }

    public static string[] Normalize(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public static int Errors(string[] a, string[] b)
    {
        var d = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int previous = d[0];
            d[0] = i;
            for (int j = 1; j <= b.Length; j++)
                (d[j], previous) = (Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), previous + (a[i - 1] == b[j - 1] ? 0 : 1)), d[j]);
        }
        return d[^1];
    }

    public static float[] Noise(int samples, float level)
    {
        var random = new Random(1);
        return [.. Enumerable.Range(0, samples).Select(_ => (float)(random.NextDouble() * 2 - 1) * level)];
    }
}

/// <summary>Model tests run one after another and not next to other tests: they are heavy, and one measures memory.</summary>
[CollectionDefinition("Models", DisableParallelization = true)]
public class ModelsCollection;
