namespace LiveSubs.Engines.Translate;

/// <summary>The prompt Hy-MT3 was trained on. It has another one that takes the sentences before as background, for "he", "she"
/// and "it". Do not use it: in real speech the model now and then translated the background instead of the sentence.</summary>
internal static class HyMtPrompt
{
    // Asked in English for Traditional Chinese, the model sometimes answers in another language (Khmer, even).
    // Its Chinese prompt, meant for this, works.
    private static readonly Dictionary<string, string> ChineseNames =
        new() { ["Chinese"] = "中文", ["Traditional Chinese"] = "繁体中文" };

    public static string Plain(string text, string language) => ChineseNames.TryGetValue(language, out var chinese)
        ? $"将以下文本翻译为{chinese}，注意只需要输出翻译后的结果，不要额外解释：\n\n{text}"
        : $"Translate the following text into {language}. Note that you should only output the translated result without any additional explanation:\n\n{text}";
}
