using LiveSubs.Core;
using SherpaOnnx;

namespace LiveSubs.Engines.Speech;

/// <summary>Silero voice detection through sherpa-onnx. Answers with only light smoothing (about 0.1 s each way), because the
/// segmenter does its own timing. It is set to notice speech rather too often than too seldom: a missed voice is a missing
/// subtitle, while music taken for speech only costs one decode that finds no words. Not thread safe: use it from one thread.</summary>
public sealed class SileroVad : IVad
{
    // After ten minutes of silence the state is cleared. This keeps the native 32-bit sample counter from overflowing (after 37 h).
    const int ResetAfterSilentFrames = 600 * 16000 / IVad.FrameSize;

    // sherpa keeps the sound of the running speech until there is a pause. Without a pause it would keep it for ever.
    const int FlushAfterSpeechFrames = 10 * 16000 / IVad.FrameSize;

    // People turn the player down, and Silero misses quiet voices, above all with music under them. So the sound is levelled first.
    const float WantedLevel = 0.12f, MaxGain = 20;
    const float LevelDecay = 0.997f;        // per frame: forgets a loud moment in about 10 s

    readonly VoiceActivityDetector _vad;
    readonly float[] _frame = new float[IVad.FrameSize];
    int _silent, _speaking;
    float _level;

    public SileroVad(string modelFile)
    {
        var config = new VadModelConfig { SampleRate = 16000, NumThreads = 1 };
        config.SileroVad.Model = SherpaPath.Of(modelFile);
        config.SileroVad.Threshold = 0.3f;
        config.SileroVad.MinSpeechDuration = 0.064f;
        config.SileroVad.MinSilenceDuration = 0.1f;
        config.SileroVad.WindowSize = IVad.FrameSize;
        config.SileroVad.MaxSpeechDuration = 20;
        _vad = new VoiceActivityDetector(config, 30);
        if (SherpaHandle.IsOpen(_vad)) return;
        _vad.Dispose();
        throw new SpeechException("A part of the speech recognition could not be opened. Close some other programs and try again. "
            + "If that does not help, please install LiveSubs again.");
    }

    public bool Accept(ReadOnlySpan<float> frame)
    {
        if (frame.Length != IVad.FrameSize) throw new ArgumentException($"A frame must have {IVad.FrameSize} samples.", nameof(frame));
        Levelled(frame);
        _vad.AcceptWaveform(_frame);
        bool speech = _vad.IsSpeechDetected();
        _speaking = speech ? _speaking + 1 : 0;
        if (_speaking >= FlushAfterSpeechFrames)
        {
            _vad.Flush();       // drops the sound, not the state of the model
            _speaking = 0;
        }
        while (!_vad.IsEmpty()) _vad.Pop();
        _silent = speech ? 0 : _silent + 1;
        if (_silent >= ResetAfterSilentFrames) Reset();
        return speech;
    }

    void Levelled(ReadOnlySpan<float> frame)
    {
        float power = 0;
        foreach (var x in frame) power += x * x;
        _level = Math.Max(MathF.Sqrt(power / frame.Length), _level * LevelDecay);
        float gain = Math.Clamp(WantedLevel / Math.Max(_level, 1e-5f), 1, MaxGain);
        for (int i = 0; i < _frame.Length; i++) _frame[i] = Math.Clamp(frame[i] * gain, -1, 1);
    }

    public void Reset()
    {
        _vad.Reset();
        _silent = _speaking = 0;
        _level = 0;
    }

    public void Dispose() => _vad.Dispose();
}
