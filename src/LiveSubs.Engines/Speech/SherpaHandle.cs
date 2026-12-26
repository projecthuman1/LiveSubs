using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SherpaOnnx;

namespace LiveSubs.Engines.Speech;

/// <summary>sherpa-onnx does not say when a model cannot be opened: its .NET objects then hold no native object and only
/// fail, or silently hear nothing, when they are used. So look at the handle right after making one.</summary>
internal static class SherpaHandle
{
    public static bool IsOpen(OfflineRecognizer recognizer) => Of(recognizer).Handle != IntPtr.Zero;
    public static bool IsOpen(VoiceActivityDetector detector) => Of(detector).Handle != IntPtr.Zero;
    public static bool IsOpen(SpeakerEmbeddingExtractor extractor) => Of(extractor).Handle != IntPtr.Zero;

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_handle")]
    static extern ref HandleRef Of(OfflineRecognizer recognizer);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_handle")]
    static extern ref HandleRef Of(VoiceActivityDetector detector);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_handle")]
    static extern ref HandleRef Of(SpeakerEmbeddingExtractor extractor);
}
