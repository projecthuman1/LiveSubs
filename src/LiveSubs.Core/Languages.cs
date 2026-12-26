namespace LiveSubs.Core;

/// <summary>Code is what settings store ("de"). EnglishName is what the user sees.</summary>
/// <param name="CanListen">Whisper understands it (Parakeet: see <see cref="Languages.Parakeet"/>).</param>
/// <param name="CanTranslate">Hy-MT3 translates from and to it.</param>
public sealed record Language(string Code, string EnglishName, bool CanListen = true, bool CanTranslate = true)
{
    /// <summary>The name Hy-MT3 expects in its prompt.</summary>
    public string PromptName { get; init; } = EnglishName;
    /// <summary>The code Whisper expects; it uses an old code for a few languages.</summary>
    public string WhisperCode { get; init; } = Code;
}

/// <summary>Every language the app knows, sorted by English name.</summary>
public static class Languages
{
    /// <summary>Allowed for "From" only: the speech engine finds the language by itself.</summary>
    public const string Auto = "auto";

    public static IReadOnlyList<Language> All { get; } = new Language[]
    {
        new("af", "Afrikaans"), new("sq", "Albanian"), new("am", "Amharic"), new("ar", "Arabic"), new("hy", "Armenian"),
        new("as", "Assamese"), new("az", "Azerbaijani"), new("ba", "Bashkir"), new("eu", "Basque"), new("be", "Belarusian"),
        new("bn", "Bengali"), new("bg", "Bulgarian"), new("my", "Burmese"), new("yue", "Cantonese"), new("ca", "Catalan"),
        new("zh", "Chinese"), new("hr", "Croatian"), new("cs", "Czech"), new("da", "Danish"), new("nl", "Dutch"),
        new("en", "English"), new("et", "Estonian"), new("tl", "Filipino"), new("fi", "Finnish"), new("fr", "French"),
        new("gl", "Galician"), new("ka", "Georgian"), new("de", "German"), new("el", "Greek"), new("gu", "Gujarati"),
        new("ht", "Haitian Creole"), new("he", "Hebrew"), new("hi", "Hindi"), new("hu", "Hungarian"), new("is", "Icelandic"),
        new("id", "Indonesian"), new("it", "Italian"), new("ja", "Japanese"), new("jv", "Javanese") { WhisperCode = "jw" },
        new("kn", "Kannada"), new("km", "Khmer"), new("ko", "Korean"), new("lo", "Lao"), new("lv", "Latvian"),
        new("lt", "Lithuanian"), new("lb", "Luxembourgish"), new("mk", "Macedonian"), new("mg", "Malagasy"), new("ms", "Malay"),
        new("ml", "Malayalam"), new("mt", "Maltese"), new("mr", "Marathi"), new("ne", "Nepali"), new("no", "Norwegian"),
        new("nn", "Norwegian Nynorsk"), new("ps", "Pashto"), new("fa", "Persian"), new("pl", "Polish"), new("pt", "Portuguese"),
        new("pa", "Punjabi"), new("ro", "Romanian"), new("ru", "Russian"), new("sa", "Sanskrit"), new("sr", "Serbian"),
        new("sd", "Sindhi"), new("si", "Sinhala"), new("sk", "Slovak"), new("sl", "Slovenian"), new("so", "Somali"),
        new("es", "Spanish"), new("su", "Sundanese"), new("sw", "Swahili"), new("sv", "Swedish"), new("tg", "Tajik"),
        new("ta", "Tamil"), new("tt", "Tatar"), new("te", "Telugu"), new("th", "Thai"), new("bo", "Tibetan"),
        new("tr", "Turkish"), new("tk", "Turkmen"), new("uk", "Ukrainian"), new("ur", "Urdu"), new("uz", "Uzbek"),
        new("vi", "Vietnamese"), new("cy", "Welsh"), new("yi", "Yiddish"),

        // For Hy-MT3 the bare names mean the Arabic-script Kazakh and traditional Mongolian used in China.
        new("kk", "Kazakh") { PromptName = "Cyrillic Kazakh" }, new("mn", "Mongolian") { PromptName = "Cyrillic Mongolian" },

        // Translation only.
        new("ceb", "Cebuano", CanListen: false), new("ckb", "Central Kurdish", CanListen: false),
        new("zh-Hant", "Chinese (Traditional)", CanListen: false) { PromptName = "Traditional Chinese", WhisperCode = "zh" },
        new("eo", "Esperanto", CanListen: false), new("ga", "Irish", CanListen: false), new("ku", "Kurdish", CanListen: false),
        new("ky", "Kyrgyz", CanListen: false), new("or", "Odia", CanListen: false),
        new("gd", "Scottish Gaelic", CanListen: false), new("ug", "Uyghur", CanListen: false), new("war", "Waray", CanListen: false),

        // Speech only.
        new("bs", "Bosnian", CanTranslate: false), new("br", "Breton", CanTranslate: false), new("fo", "Faroese", CanTranslate: false),
        new("ha", "Hausa", CanTranslate: false), new("haw", "Hawaiian", CanTranslate: false), new("la", "Latin", CanTranslate: false),
        new("ln", "Lingala", CanTranslate: false), new("mi", "Maori", CanTranslate: false), new("oc", "Occitan", CanTranslate: false),
        new("sn", "Shona", CanTranslate: false), new("yo", "Yoruba", CanTranslate: false),
    }.OrderBy(l => l.EnglishName, StringComparer.Ordinal).ToArray();

    /// <summary>The 25 languages Parakeet understands.</summary>
    public static IReadOnlySet<string> Parakeet { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "bg", "hr", "cs", "da", "nl", "en", "et", "fi", "fr", "de", "el", "hu", "it",
        "lv", "lt", "mt", "pl", "pt", "ro", "sk", "sl", "es", "sv", "ru", "uk",
    };

    private static readonly Dictionary<string, Language> ByCode = All.ToDictionary(l => l.Code, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> VerbLast = new(StringComparer.OrdinalIgnoreCase)
        { "ja", "ko", "tr", "az", "uz", "kk", "ky", "tk", "tt", "ug", "mn", "hi", "ur", "bn", "pa", "gu", "mr", "ne", "si", "ta", "te", "kn", "ml", "as", "sa", "sd", "fa", "ps", "ku", "tg", "my", "bo", "am", "ti", "ka", "hy", "eu", "ba", "or", "ckb" };

    /// <summary>What a sentence says is only known at its end, so its translation often begins otherwise than that of its first words.</summary>
    /// <param name="code">Null when it is not known: then the letters have to tell.</param>
    public static bool VerbComesLast(string? code, string text) => code is not null ? VerbLast.Contains(code)
        : text.Any(c => c is >= '\u3040' and <= '\u30FF' or >= '\uAC00' and <= '\uD7A3' or >= '\u0900' and <= '\u0DFF' or >= '\u0530' and <= '\u058F'
            or >= '\u0F00' and <= '\u10FF' or >= '\u1200' and <= '\u137F');

    public static Language? Find(string? code) => code is null ? null : ByCode.GetValueOrDefault(code);

    /// <summary>Name for the user; an unknown code is returned as it is.</summary>
    public static string NameOf(string? code) =>
        code is null || code.Equals(Auto, StringComparison.OrdinalIgnoreCase) ? "Automatic" : Find(code)?.EnglishName ?? code;
}
