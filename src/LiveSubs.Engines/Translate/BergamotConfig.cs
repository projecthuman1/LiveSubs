namespace LiveSubs.Engines.Translate;

/// <summary>Writes the settings file the Bergamot library wants, from whatever model files are in the folder.</summary>
internal static class BergamotConfig
{
    private const string FileName = "livesubs.yml";

    /// <summary>Returns the path of the settings file, next to the model files.</summary>
    public static string Write(string folder)
    {
        var file = Path.Combine(folder, FileName);
        var text = Build(Directory.Exists(folder) ? [.. Directory.GetFiles(folder).Select(f => Path.GetFileName(f))] : []);
        if (!File.Exists(file) || File.ReadAllText(file) != text) File.WriteAllText(file, text);
        return file;
    }

    public static string Build(IReadOnlyList<string> files)
    {
        var model = Find("model.", ".bin");
        // One shared word list, or one for each side.
        string[] vocabs = Find("vocab.", ".spm") is { } shared ? [shared, shared]
            : Find("srcvocab.", ".spm") is { } source && Find("trgvocab.", ".spm") is { } target ? [source, target] : [];
        if (model is null || vocabs.Length == 0)
            throw new TranslatorException("The translation model is not complete. Please download it again.");
        var wordPairs = Find("lex.", ".bin"); // optional: only makes it faster

        return $"""
            relative-paths: true
            models: ["{model}"]
            vocabs: ["{vocabs[0]}", "{vocabs[1]}"]
            {(wordPairs is null ? "" : $"shortlist: [\"{wordPairs}\", false]")}
            beam-size: 1
            normalize: 1.0
            word-penalty: 0
            max-length-break: 128
            mini-batch-words: 1024
            workspace: 128
            max-length-factor: 2.0
            skip-cost: true
            cpu-threads: 0
            quiet: true
            quiet-translation: true
            gemm-precision: {(model.Contains("alphas") ? "int8shiftAlphaAll" : "int8shiftAll")}

            """;

        string? Find(string start, string end) => files.FirstOrDefault(f =>
            f.StartsWith(start, StringComparison.OrdinalIgnoreCase) && f.EndsWith(end, StringComparison.OrdinalIgnoreCase));
    }
}
