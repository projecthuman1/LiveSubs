using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LiveSubs.Core;

[assembly: InternalsVisibleTo("LiveSubs.Tests")]

namespace LiveSubs.Engines.Models;

/// <summary>What can be downloaded, pinned to exact versions.</summary>
public static class ModelCatalog
{
    const string Hf = "https://huggingface.co/";
    const string ParakeetBase = Hf + "csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-ultra-int8/resolve/4b0343cafa24552cee726dedd0c36d7aaf97d87d/";
    const string RegistryName = "mozilla-models.json";
    internal const string MozillaBase = "https://storage.googleapis.com/moz-fx-translations-data--303e-prod-translations-data";

    public static ModelPack ParakeetUltra { get; } = new("parakeet-ultra", "Speech, 25 European languages", "CC-BY-4.0 (NVIDIA, Moondream)",
    [
        new(ParakeetBase + "encoder.int8.onnx", "encoder.int8.onnx", 653_312_951, "11c856ea0e80397aeff33bdb14ff80e7adf67d331da1797626a9c57b16aa1250"),
        new(ParakeetBase + "decoder.int8.onnx", "decoder.int8.onnx", 11_845_274, "1fab98fe6c12aded87d2da66272cc9e148d0a0044ce3850a12fe56302ec4a922"),
        new(ParakeetBase + "joiner.int8.onnx", "joiner.int8.onnx", 6_355_277, "8a71aaccfdba3d451775507a889afd2257d2e754463fd81095a8c8f290f924c2"),
        new(ParakeetBase + "tokens.txt", "tokens.txt", 93_939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
    ]);

    public static ModelPack WhisperTurbo { get; } = new("whisper-turbo", "Speech, 99 languages", "MIT (OpenAI, ggml.org)",
    [
        new(Hf + "ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-large-v3-turbo-q5_0.bin",
            "ggml-large-v3-turbo-q5_0.bin", 574_041_195, "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2"),
    ]);

    public static ModelPack HyMt3 { get; } = new("hy-mt3", "Translation on the graphics card", "Apache-2.0 (Tencent)",
    [
        new(Hf + "tencent/Hy-MT3-1.8B-GGUF/resolve/02969629feae5b30a9c084179517a5de188f8862/Hy-MT3-1.8B-Q4_K_M.gguf",
            "Hy-MT3-1.8B-Q4_K_M.gguf", 1_348_432_160, "bae6e591103654ff43ef0de7d1492f6e6df1f955505f6bb2cc52e86fc399a942"),
    ]);

    /// <summary>Mozilla's small translation model for one direction, or null when there is none (every pair has English on one side).
    /// The first answer for a pair is kept in cacheFolder, so an installed model stays valid and works without internet. Only RenewAsync
    /// replaces it.</summary>
    /// <exception cref="ModelStoreException">The list could not be loaded.</exception>
    public static async Task<ModelPack?> MozillaPackAsync(string from, string to, string cacheFolder, CancellationToken ct, HttpClient? http = null)
    {
        string id = $"mozilla-{from}-{to}".ToLowerInvariant();
        if (!id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return null;
        string packFile = Path.Combine(cacheFolder, id + ".json");
        if (ReadPack(packFile) is { Files.Count: > 0 } known) return known;

        http ??= ModelStore.SharedHttp;
        try
        {
            using var registry = JsonDocument.Parse(await RegistryAsync(cacheFolder, http, ct).ConfigureAwait(false));
            var paths = Choose(registry.RootElement, from, to);
            if (paths is null) return null;
            var files = new List<ModelFile>();
            foreach (string path in paths)
            {
                string url = $"{MozillaBase}/{path}";
                string name = Path.GetFileName(path);
                bool zipped = name.EndsWith(".gz", StringComparison.Ordinal);
                files.Add(new ModelFile(url, zipped ? name[..^3] : name, await SizeAsync(url, http, ct).ConfigureAwait(false), null, zipped));
            }
            var pack = new ModelPack(id, $"Translation, {LanguageName(from)} to {LanguageName(to)}", "MPL-2.0 (Mozilla)", files);
            AtomicFile.Write(packFile, JsonSerializer.Serialize(pack));
            return pack;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new ModelStoreException("Can't load the list of translation languages. Check your internet connection and try again.", e);
        }
    }

    /// <summary>For ModelStoreOptions.Renew: forgets the kept list and asks Mozilla again. Null for the packs with fixed files.</summary>
    public static async Task<ModelPack?> RenewAsync(ModelPack pack, string cacheFolder, CancellationToken ct, HttpClient? http = null)
    {
        if (!pack.Id.StartsWith("mozilla-", StringComparison.Ordinal)) return null;
        string pair = pack.Id["mozilla-".Length..];     // "de-en" or "en-zh-hant": English is always on one side
        var (from, to) = pair.StartsWith("en-", StringComparison.Ordinal) ? ("en", pair[3..]) : (pair[..^3], "en");
        if (Directory.Exists(cacheFolder))
            foreach (string file in new[] { pack.Id + ".json", RegistryName }) File.Delete(Path.Combine(cacheFolder, file));
        return await MozillaPackAsync(from, to, cacheFolder, ct, http).ConfigureAwait(false);
    }

    static ModelPack? ReadPack(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<ModelPack>(File.ReadAllText(file)) : null; }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    static async Task<string> RegistryAsync(string cacheFolder, HttpClient http, CancellationToken ct)
    {
        string file = Path.Combine(cacheFolder, RegistryName);
        bool cached = File.Exists(file);
        if (cached && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromDays(1)) return File.ReadAllText(file);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            string json = await http.GetStringAsync(MozillaBase + "/db/models.json", limit.Token).ConfigureAwait(false);
            JsonDocument.Parse(json).Dispose();     // a hotel login page must not end up in the cache
            AtomicFile.Write(file, json);
            return json;
        }
        catch (Exception) when (cached && !ct.IsCancellationRequested) { return File.ReadAllText(file); }
    }

    static async Task<long> SizeAsync(string url, HttpClient http, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Head, url);
        using var response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return response.Content.Headers.ContentLength ?? throw new HttpRequestException("The server gave no file size.");
    }

    /// <summary>The files of the best released model: base-memory first (best quality for its size), then base, then tiny.</summary>
    internal static IReadOnlyList<string>? Choose(JsonElement registry, string from, string to)
    {
        var models = registry.GetProperty("models");
        foreach (string f in MozillaCodes(from))
            foreach (string t in MozillaCodes(to))
            {
                if (!models.TryGetProperty($"{f}-{t}", out var list)) continue;
                var best = list.EnumerateArray()
                    .Where(m => Text(m, "releaseStatus").StartsWith("Release", StringComparison.Ordinal))
                    .OrderBy(m => Text(m, "architecture") switch { "base-memory" => 0, "base" => 1, _ => 2 })
                    .FirstOrDefault();
                if (best.ValueKind != JsonValueKind.Object) continue;
                return [.. best.GetProperty("files").EnumerateObject()
                    .Where(p => p.Name is "model" or "lexicalShortlist" or "vocab" or "srcVocab" or "trgVocab")
                    .Select(p => p.Value.GetProperty("path").GetString()!)];
            }
        return null;
    }

    static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    /// <summary>Mozilla has one shared model for Croatian, Serbian and Bosnian, and its own code for traditional Chinese.</summary>
    static string[] MozillaCodes(string code) => code.ToLowerInvariant() switch
    {
        "hr" or "sr" or "bs" => [code.ToLowerInvariant(), "hbs"],
        "zh-hant" or "zh-tw" => ["zh_hant"],
        "zh-hans" or "zh-cn" => ["zh"],
        "nn" => ["nn", "no"],
        var c => [c]
    };

    static string LanguageName(string code)
    {
        try { return CultureInfo.GetCultureInfo(code).EnglishName; }
        catch (CultureNotFoundException) { return code; }
    }
}
