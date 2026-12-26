using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LiveSubs.Core;

namespace LiveSubs.Engines.Storage;

/// <summary>Settings as a readable JSON file. Loading never fails: a value that makes no sense falls back to its default,
/// and a file that is not JSON at all, or cannot be read, is kept as "settings.json.bad" while the defaults are used.</summary>
public sealed partial class SettingsStore(string file)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        IgnoreReadOnlyProperties = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // keeps "ü" and "+" readable; the file is never put in a web page
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };
    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private static readonly PropertyInfo[] Properties =
        [.. typeof(AppSettings).GetProperties().Where(p => p is { CanRead: true, CanWrite: true })];

    private readonly Lock _lock = new();
    private bool _unread;   // the file is there and may be fine, but another program did not let go of it

    public AppSettings Load()
    {
        lock (_lock)
        {
            var settings = new AppSettings();
            _unread = false;
            try
            {
                byte[] bytes = [];
                AtomicFile.Retry(() => bytes = File.ReadAllBytes(file), attempts: 12);
                using var document = JsonDocument.Parse(WithoutBom(bytes), Lenient);
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("Not a settings file.");
                Fill(settings, document.RootElement);
            }
            catch (JsonException) { KeepBrokenFile(); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { /* the first start: defaults */ }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _unread = true; }
            Correct(settings);
            return settings;
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_lock)
        {
            // A copy, so correcting (for example a NaN window position, which JSON cannot hold) never changes the live object.
            var copy = new AppSettings();
            foreach (var p in Properties) p.SetValue(copy, p.GetValue(settings));
            Correct(copy);
            // Without a copy of settings nobody has read, better not to save at all: this throws while the file is still in use.
            if (_unread && File.Exists(file)) AtomicFile.Retry(() => File.Copy(file, file + ".bad", overwrite: true));
            _unread = false;
            AtomicFile.Write(file, JsonSerializer.Serialize(copy, Json));
        }
    }

    private static ReadOnlyMemory<byte> WithoutBom(byte[] bytes) =>
        bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? bytes.AsMemory(3) : bytes;

    /// <summary>Value by value, so one bad entry does not throw away all the others.</summary>
    private static void Fill(AppSettings settings, JsonElement root)
    {
        var nullability = new NullabilityInfoContext();
        foreach (var p in Properties)
        {
            if (!root.TryGetProperty(p.Name, out var element)) continue;
            try
            {
                var value = element.Deserialize(p.PropertyType, Json);
                if (value is null && nullability.Create(p).WriteState != NullabilityState.Nullable) continue;
                if (value is Enum && !Enum.IsDefined(value.GetType(), value)) continue;
                p.SetValue(settings, value);
            }
            catch (JsonException) { /* keep the default */ }
        }
    }

    private static void Correct(AppSettings s)
    {
        var d = new AppSettings();
        s.From = Language(s.From, allowAuto: true) ?? d.From;
        s.To = Language(s.To, allowAuto: false) ?? d.To;

        if (string.IsNullOrWhiteSpace(s.SourceTarget)) s.SourceTarget = null;
        if (s.SourceTarget is null) s.SourceKind = AudioSourceKind.AllSound;

        s.SizePercent = InRange(s.SizePercent, 2.5, 9, d.SizePercent);
        s.WidthPercent = InRange(s.WidthPercent, 30, 95, d.WidthPercent);
        s.BoxOpacity = InRange(s.BoxOpacity, 0, 1, d.BoxOpacity);
        s.OverlayCenterX = InRange(s.OverlayCenterX, 0, 1, d.OverlayCenterX);
        s.OverlayBottom = InRange(s.OverlayBottom, 0, 1, d.OverlayBottom);
        if (string.IsNullOrWhiteSpace(s.FontFamily)) s.FontFamily = d.FontFamily;
        if (!HexColor().IsMatch(s.TextColor ?? "")) s.TextColor = d.TextColor;
        if (!HexColor().IsMatch(s.OriginalColor ?? "")) s.OriginalColor = d.OriginalColor;

        // Null must not reach the hotkey code; empty means "off".
        s.HotkeyLock ??= "";
        s.HotkeyShowHide ??= "";
        s.HotkeyStartStop ??= "";

        if (!Path.IsPathFullyQualified(s.ModelFolder ?? "")) s.ModelFolder = null;

        // Whether the window is still on a screen is the window's own business; this only stops nonsense numbers.
        s.WindowLeft = OrNull(s.WindowLeft, -50_000, 50_000);
        s.WindowTop = OrNull(s.WindowTop, -50_000, 50_000);
        s.WindowWidth = OrNull(s.WindowWidth, 100, 50_000);
        s.WindowHeight = OrNull(s.WindowHeight, 100, 50_000);
    }

    private static double InRange(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    private static double? OrNull(double? value, double min, double max) => value >= min && value <= max ? value : null;

    private static string? Language(string? code, bool allowAuto)
    {
        code = code?.Trim() ?? "";
        if (code.Equals("auto", StringComparison.OrdinalIgnoreCase)) return allowAuto ? "auto" : null;
        if (!LanguageCode().IsMatch(code)) return null;
        return code.Contains('-') ? code : code.ToLowerInvariant();
    }

    private void KeepBrokenFile()
    {
        try { File.Move(file, file + ".bad", overwrite: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* starting with defaults matters more */ }
    }

    [GeneratedRegex("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$")] private static partial Regex HexColor();
    [GeneratedRegex("^[A-Za-z]{2,3}(-[A-Za-z]{2,4})?$")] private static partial Regex LanguageCode();
}
