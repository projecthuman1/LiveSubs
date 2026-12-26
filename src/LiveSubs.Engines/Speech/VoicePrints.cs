using LiveSubs.Core;
using LiveSubs.Core.Speakers;
using SherpaOnnx;

namespace LiveSubs.Engines.Speech;

/// <summary>Voice prints with a small CAM++ model through sherpa-onnx, on one thread: about 15 ms for each second of speech.
/// Not thread safe: use it from one thread.</summary>
public sealed class VoicePrints : IVoicePrints
{
    /// <summary>The model gives nothing useful for less.</summary>
    const int Shortest = 16000 * 3 / 10;

    readonly SpeakerEmbeddingExtractor _model;

    public VoicePrints(string modelFile)
    {
        _model = new SpeakerEmbeddingExtractor(new SpeakerEmbeddingExtractorConfig { Model = SherpaPath.Of(modelFile), NumThreads = 1, Provider = "cpu" });
        if (SherpaHandle.IsOpen(_model)) return;
        _model.Dispose();
        throw new SpeechException("The part that tells speakers apart could not be opened.");
    }

    public float[] Of(float[] sound)
    {
        if (sound.Length < Shortest) Array.Resize(ref sound, Shortest);
        using var stream = _model.CreateStream();
        stream.AcceptWaveform(16000, sound);
        stream.InputFinished();
        return SpeakerTracker.OfLengthOne(_model.Compute(stream));
    }

    public void Dispose() => _model.Dispose();
}
