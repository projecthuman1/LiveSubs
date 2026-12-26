using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("LiveSubs.Tests")]

namespace LiveSubs.Engines.Translate;

/// <summary>Language codes to the English names Hy-MT3 expects in its prompt. From its model card, without
/// Tibetan: asked for it, the small model answers in Burmese.</summary>
internal static class LanguageNames
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["af"] = "Afrikaans", ["am"] = "Amharic", ["ar"] = "Arabic", ["as"] = "Assamese", ["az"] = "Azerbaijani",
        ["ba"] = "Bashkir", ["be"] = "Belarusian", ["bg"] = "Bulgarian", ["bn"] = "Bengali",
        ["ca"] = "Catalan", ["ceb"] = "Cebuano", ["ckb"] = "Central Kurdish", ["cs"] = "Czech", ["cy"] = "Welsh",
        ["da"] = "Danish", ["de"] = "German", ["el"] = "Greek", ["en"] = "English", ["eo"] = "Esperanto",
        ["es"] = "Spanish", ["et"] = "Estonian", ["eu"] = "Basque", ["fa"] = "Persian", ["fi"] = "Finnish",
        ["fr"] = "French", ["ga"] = "Irish", ["gd"] = "Scottish Gaelic", ["gl"] = "Galician", ["gu"] = "Gujarati",
        ["he"] = "Hebrew", ["hi"] = "Hindi", ["hr"] = "Croatian", ["ht"] = "Haitian Creole", ["hu"] = "Hungarian",
        ["hy"] = "Armenian", ["id"] = "Indonesian", ["is"] = "Icelandic", ["it"] = "Italian", ["ja"] = "Japanese",
        ["jv"] = "Javanese", ["ka"] = "Georgian", ["kk"] = "Kazakh", ["km"] = "Khmer", ["kn"] = "Kannada",
        ["ko"] = "Korean", ["ku"] = "Kurdish", ["ky"] = "Kyrgyz", ["lb"] = "Luxembourgish", ["lo"] = "Lao",
        ["lt"] = "Lithuanian", ["lv"] = "Latvian", ["mg"] = "Malagasy", ["mk"] = "Macedonian", ["ml"] = "Malayalam",
        ["mn"] = "Mongolian", ["mr"] = "Marathi", ["ms"] = "Malay", ["mt"] = "Maltese", ["my"] = "Burmese",
        ["nb"] = "Norwegian Bokmål", ["ne"] = "Nepali", ["nl"] = "Dutch", ["nn"] = "Norwegian Nynorsk", ["or"] = "Odia",
        ["pa"] = "Punjabi", ["pl"] = "Polish", ["ps"] = "Pashto", ["pt"] = "Portuguese", ["ro"] = "Romanian",
        ["ru"] = "Russian", ["sa"] = "Sanskrit", ["sd"] = "Sindhi", ["si"] = "Sinhala", ["sk"] = "Slovak",
        ["sl"] = "Slovenian", ["so"] = "Somali", ["sq"] = "Albanian", ["sr"] = "Serbian", ["su"] = "Sundanese",
        ["sv"] = "Swedish", ["sw"] = "Swahili", ["ta"] = "Tamil", ["te"] = "Telugu", ["tg"] = "Tajik", ["th"] = "Thai",
        ["tk"] = "Turkmen", ["tl"] = "Filipino", ["tr"] = "Turkish", ["tt"] = "Tatar", ["ug"] = "Uyghur",
        ["uk"] = "Ukrainian", ["ur"] = "Urdu", ["uz"] = "Uzbek", ["vi"] = "Vietnamese", ["war"] = "Waray",
        ["yi"] = "Yiddish", ["yue"] = "Cantonese", ["zh"] = "Chinese",
        ["zh-Hant"] = "Traditional Chinese", ["zh-TW"] = "Traditional Chinese", ["zh-HK"] = "Traditional Chinese",
        // Other spellings of the same languages, as used by Whisper and older lists.
        ["fil"] = "Filipino", ["iw"] = "Hebrew", ["jw"] = "Javanese", ["no"] = "Norwegian Bokmål",
    };

    /// <summary>"pt-BR" falls back to "pt". Null when the language is unknown.</summary>
    public static string? Find(string code) =>
        Names.GetValueOrDefault(code) ?? Names.GetValueOrDefault(code.Split('-')[0]);

    /// <summary>True for "no" and "nb", or "pt" and "pt-BR", but not for "zh" and "zh-Hant".</summary>
    public static bool Same(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase) || (Find(a) is { } name && name == Find(b));
}
