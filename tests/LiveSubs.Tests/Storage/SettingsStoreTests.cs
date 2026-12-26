using LiveSubs.Core;
using LiveSubs.Engines.Storage;
using Xunit;

namespace LiveSubs.Tests.Storage;

public sealed class SettingsStoreTests : TempFolder
{
    private string SettingsFile => At("settings.json");

    [Fact]
    public void Every_setting_survives_a_round_trip()
    {
        var saved = new AppSettings();
        // Give every property something other than its default, so a property added later is covered too.
        foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanWrite))
        {
            var type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            object value = p.Name switch
            {
                nameof(AppSettings.From) => "fr",
                nameof(AppSettings.To) => "zh-Hant",
                nameof(AppSettings.TextColor) or nameof(AppSettings.OriginalColor) => "#12ABcd",
                nameof(AppSettings.ModelFolder) => @"D:\Modelle für Untertitel",
                nameof(AppSettings.SizePercent) => 6.25,
                nameof(AppSettings.WidthPercent) => 50.5,
                _ when type == typeof(string) => "Ctrl+Shift+Ü",
                _ when type == typeof(bool) => !(bool)p.GetValue(saved)!,
                _ when type.IsEnum => Enum.GetValues(type).GetValue(1)!,
                _ when p.PropertyType == typeof(double?) => 321.5,
                _ => 0.25,
            };
            Assert.NotEqual(p.GetValue(saved), value);
            p.SetValue(saved, value);
        }

        new SettingsStore(SettingsFile).Save(saved);
        var loaded = new SettingsStore(SettingsFile).Load();

        Assert.Equivalent(saved, loaded, strict: true);
        var text = File.ReadAllText(SettingsFile);
        Assert.Contains("\"SourceKind\": \"OneApp\"", text);
        Assert.Contains("Modelle für Untertitel", text);
        Assert.DoesNotContain("\"Source\"", text);
        Assert.Single(Directory.GetFiles(Folder));   // no temporary file left
    }

    [Fact]
    public void No_file_gives_the_defaults()
    {
        Assert.Equivalent(new AppSettings(), new SettingsStore(At(@"not\there\settings.json")).Load(), strict: true);
        Assert.Empty(Directory.GetFileSystemEntries(Folder));
    }

    [Theory]
    [InlineData("{ \"From\": \"fr\", ")]
    [InlineData("")]
    [InlineData("\0\0\0\0")]
    [InlineData("[1, 2]")]
    public void A_broken_file_is_kept_aside_and_defaults_are_used(string content)
    {
        File.WriteAllText(SettingsFile, content);
        var store = new SettingsStore(SettingsFile);

        Assert.Equivalent(new AppSettings(), store.Load(), strict: true);
        Assert.Equal(content, File.ReadAllText(SettingsFile + ".bad"));
        Assert.False(File.Exists(SettingsFile));

        store.Save(new AppSettings { From = "es" });
        Assert.Equal("es", store.Load().From);
    }

    [Fact]
    public void Settings_that_could_not_be_read_are_not_thrown_away()
    {
        new SettingsStore(SettingsFile).Save(new AppSettings { From = "fr", SetupDone = true });
        var store = new SettingsStore(SettingsFile);
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal("de", store.Load().From);
            Assert.Throws<IOException>(() => store.Save(new AppSettings()));
        }
        store.Save(new AppSettings { From = "es" });
        Assert.Contains("\"fr\"", File.ReadAllText(SettingsFile + ".bad"));
        Assert.Equal("es", store.Load().From);
    }

    [Fact]
    public async Task Settings_that_are_in_use_for_a_second_are_read_after_that()
    {
        new SettingsStore(SettingsFile).Save(new AppSettings { From = "fr" });
        var other = new FileStream(SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var free = Task.Run(async () => { await Task.Delay(800); other.Dispose(); });
        Assert.Equal("fr", new SettingsStore(SettingsFile).Load().From);
        await free;
    }

    [Fact]
    public void One_bad_value_does_not_cost_the_others()
    {
        File.WriteAllText(SettingsFile, """
            {
              // written by hand
              "From": "FR", "To": "auto", "Look": "Disco", "Pace": 1, "Speech": "whisper", "Locked": "yes",
              "SizePercent": 400, "WidthPercent": -3, "BoxOpacity": "thick", "OverlayBottom": 1.7, "FontFamily": null,
              "TextColor": "red", "OriginalColor": "#80FFFFFF", "SourceKind": "OneApp", "SourceTarget": " ",
              "ModelFolder": "models", "HotkeyLock": "", "WindowLeft": 1e12, "WindowWidth": 900, "Unknown": { "a": [] },
            }
            """);
        var s = new SettingsStore(SettingsFile).Load();

        Assert.Equal(("fr", "en"), (s.From, s.To));
        Assert.Equal((SubtitleLook.YouTube, SubtitlePace.Fast, SpeechChoice.Whisper), (s.Look, s.Pace, s.Speech));
        Assert.False(s.Locked);
        Assert.Equal((9.0, 30.0, 0.75, 1.0), (s.SizePercent, s.WidthPercent, s.BoxOpacity, s.OverlayBottom));
        Assert.Equal(("Segoe UI", "#FFFFFF", "#80FFFFFF"), (s.FontFamily, s.TextColor, s.OriginalColor));
        Assert.Equal((AudioSourceKind.AllSound, null), (s.SourceKind, s.SourceTarget));
        Assert.Null(s.ModelFolder);
        Assert.Equal("", s.HotkeyLock);
        Assert.Null(s.WindowLeft);
        Assert.Equal(900, s.WindowWidth);
    }

    [Fact]
    public void Saving_a_window_that_has_no_position_yet_works_and_leaves_the_object_alone()
    {
        var s = new AppSettings { WindowLeft = double.NaN, BoxOpacity = double.PositiveInfinity };   // WPF uses NaN for "not set"
        new SettingsStore(SettingsFile).Save(s);

        Assert.True(double.IsNaN(s.WindowLeft!.Value));
        var loaded = new SettingsStore(SettingsFile).Load();
        Assert.Null(loaded.WindowLeft);
        Assert.Equal(0.75, loaded.BoxOpacity);
    }

    [Fact]
    public async Task Readers_never_see_half_a_file()
    {
        var store = new SettingsStore(SettingsFile);
        store.Save(new AppSettings());
        var writing = Task.Run(() =>
        {
            for (var i = 0; i < 20; i++) store.Save(new AppSettings { SourceTarget = new string('x', i * 600), SourceKind = AudioSourceKind.OneApp });
        });
        while (!writing.IsCompleted) new SettingsStore(SettingsFile).Load();
        await writing;
        Assert.False(File.Exists(SettingsFile + ".bad"));
    }
}
