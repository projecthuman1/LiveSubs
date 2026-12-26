using System.Net;
using System.Text.Json;
using LiveSubs.Core;
using LiveSubs.Engines.Models;
using Xunit;

namespace LiveSubs.Tests.Models;

public sealed class ModelCatalogTests : IDisposable
{
    readonly string _cache = Path.Combine(AppContext.BaseDirectory, "cache-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_cache)) Directory.Delete(_cache, true); }

    static string Model(string architecture, string? status, bool twoVocabs = false)
    {
        string F(string key, string name) => $$"""  "{{key}}": { "path": "models/{{architecture}}/{{name}}.gz" }""";
        var files = new List<string> { F("lexicalShortlist", "lex.bin"), F("model", "model.bin") };
        files.AddRange(twoVocabs ? [F("srcVocab", "srcvocab.spm"), F("trgVocab", "trgvocab.spm")] : [F("vocab", "vocab.spm")]);
        return $$"""{ "architecture": "{{architecture}}", "releaseStatus": {{(status is null ? "null" : $"\"{status}\"")}}, "files": { {{string.Join(",", files)}} } }""";
    }

    static readonly string Registry = $$"""
        { "models": {
          "de-en": [ {{Model("base", null)}}, {{Model("tiny", "Release")}}, {{Model("base-memory", "Release")}} ],
          "en-ja": [ {{Model("base-memory", "Release", true)}} ],
          "en-zh_hant": [ {{Model("base", "Release")}} ],
          "ko-en": [ {{Model("tiny", null)}}, {{Model("base", "Release Desktop")}} ],
          "hr-en": [ {{Model("tiny", null)}} ],
          "hbs-en": [ {{Model("base-memory", "Release")}} ],
          "nn-en": [ {{Model("tiny", "Nightly")}} ]
        } }
        """;

    /// <summary>Plays Mozilla's server.</summary>
    sealed class Server : HttpMessageHandler
    {
        public int Calls;
        public bool Offline;
        /// <summary>Where the newest models are.</summary>
        public string Folder = "models";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (Offline) throw new HttpRequestException(HttpRequestError.NameResolutionError, "offline");
            var answer = new HttpResponseMessage(HttpStatusCode.OK)
            { Content = request.Method == HttpMethod.Head ? new ByteArrayContent(new byte[123]) : new StringContent(Registry.Replace("models/", Folder + "/")) };
            return Task.FromResult(answer);
        }
    }

    [Theory]
    [InlineData("de", "en", "base-memory/lex.bin.gz base-memory/model.bin.gz base-memory/vocab.spm.gz")]
    [InlineData("en", "ja", "base-memory/lex.bin.gz base-memory/model.bin.gz base-memory/srcvocab.spm.gz base-memory/trgvocab.spm.gz")]
    [InlineData("ko", "en", "base/lex.bin.gz base/model.bin.gz base/vocab.spm.gz")]
    [InlineData("hr", "en", "base-memory/lex.bin.gz base-memory/model.bin.gz base-memory/vocab.spm.gz")]
    [InlineData("nn", "en", null)]
    [InlineData("de", "fr", null)]
    public void Chooses_the_best_released_model(string from, string to, string? expected)
    {
        using var json = JsonDocument.Parse(Registry);
        var paths = ModelCatalog.Choose(json.RootElement, from, to);
        Assert.Equal(expected, paths is null ? null : string.Join(" ", paths.Select(p => p["models/".Length..])));
    }

    [Fact]
    public async Task Mozilla_pack_is_kept_for_offline_use()
    {
        var server = new Server();
        using var http = new HttpClient(server);
        var pack = await ModelCatalog.MozillaPackAsync("de", "en", _cache, default, http);
        Assert.Equal(("mozilla-de-en", "Translation, German to English", 369), (pack!.Id, pack.Title, pack.Bytes));
        Assert.Equal(new ModelFile(ModelCatalog.MozillaBase + "/models/base-memory/model.bin.gz", "model.bin", 123, null, true), pack.Files[1]);
        Assert.Null(await ModelCatalog.MozillaPackAsync("de", "fr", _cache, default, http));
        Assert.Null(await ModelCatalog.MozillaPackAsync("../x", "en", _cache, default, http));

        server.Offline = true;
        int calls = server.Calls;
        Assert.Equal(pack.Files, (await ModelCatalog.MozillaPackAsync("de", "en", _cache, default, http))!.Files);
        Assert.Equal(calls, server.Calls);
        var e = await Assert.ThrowsAsync<ModelStoreException>(() => ModelCatalog.MozillaPackAsync("en", "ja", _cache, default, http));
        Assert.Contains("internet", e.Message);
    }

    [Theory]
    [InlineData("de", "en")]
    [InlineData("en", "ja")]
    [InlineData("en", "zh-Hant")]
    public async Task An_outdated_list_is_asked_for_again(string from, string to)
    {
        var server = new Server();
        using var http = new HttpClient(server);
        var old = await ModelCatalog.MozillaPackAsync(from, to, _cache, default, http);
        server.Folder = "newer";
        Assert.Equal(old!.Files, (await ModelCatalog.MozillaPackAsync(from, to, _cache, default, http))!.Files);

        var renewed = await ModelCatalog.RenewAsync(old, _cache, default, http);
        Assert.Equal(old.Id, renewed!.Id);
        Assert.All(renewed.Files, f => Assert.Contains("/newer/", f.Url));
        Assert.Equal(renewed.Files, (await ModelCatalog.MozillaPackAsync(from, to, _cache, default, http))!.Files);
        Assert.Null(await ModelCatalog.RenewAsync(ModelCatalog.HyMt3, _cache, default, http));
    }

    [Fact]
    public void Fixed_packs_are_pinned_and_have_hashes()
    {
        ModelPack[] packs = [ModelCatalog.ParakeetUltra, ModelCatalog.WhisperTurbo, ModelCatalog.HyMt3];
        Assert.Equal(["parakeet-ultra", "whisper-turbo", "hy-mt3"], packs.Select(p => p.Id));
        Assert.All(packs.SelectMany(p => p.Files), f =>
        {
            Assert.Matches("^[0-9a-f]{64}$", f.Sha256);
            Assert.Matches("/resolve/[0-9a-f]{40}/", f.Url);
        });
    }
}
