namespace LiveSubs.App.ViewModels;

/// <summary>A part made by others.</summary>
public sealed record Credit(string Name, string By, string Licence, string Url)
{
    public string Line => $"{By}. {Licence}";
    /// <summary>What a screen reader says.</summary>
    public override string ToString() => $"{Name}. {Line}";
}

public static class Credits
{
    public static IReadOnlyList<Credit> All { get; } =
    [
        new("Parakeet TDT 0.6B Ultra, speech recognition", "NVIDIA and Moondream, converted to int8 ONNX for sherpa-onnx", "CC BY 4.0", "https://creativecommons.org/licenses/by/4.0/"),
        new("Hy-MT3, translation on the graphics card", "Tencent", "Apache 2.0", "https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF"),
        new("Firefox Translations, translation on the processor", "Mozilla", "MPL 2.0", "https://github.com/mozilla/translations"),
        new("Whisper large-v3 turbo, speech recognition for all languages", "OpenAI, with whisper.cpp and Whisper.net", "MIT", "https://github.com/openai/whisper"),
        new("Silero VAD, tells speech from other sound", "Silero Team", "MIT", "https://github.com/snakers4/silero-vad"),
        new("CAM++, tells speakers apart", "WeSpeaker, trained on VoxCeleb, converted to ONNX for sherpa-onnx", "CC BY 4.0", "https://github.com/wenet-e2e/wespeaker"),
        new("llama.cpp, runs the translation", "Georgi Gerganov and contributors", "MIT", "https://github.com/ggml-org/llama.cpp"),
        new("sherpa-onnx, runs the speech recognition", "The k2-fsa project", "Apache 2.0", "https://github.com/k2-fsa/sherpa-onnx"),
        new("BergamotTranslatorSharp, runs the Mozilla translation", "Its contributors", "MPL 2.0", "https://www.nuget.org/packages/BergamotTranslatorSharp"),
        new("NAudio, H.NotifyIcon, .NET Community Toolkit, SQLite", "Their contributors", "MIT and public domain", "https://www.nuget.org"),
    ];
}
