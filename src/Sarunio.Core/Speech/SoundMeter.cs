namespace Sarunio.Core.Speech;

public enum SoundProblem
{
    None,

    /// <summary>Nothing at all arrives, not even noise: the microphone is off, muted or not the right one.</summary>
    NoSound,

    /// <summary>Sound arrives, but nobody speaks in it.</summary>
    NoVoice,

    /// <summary>The noise is nearly as loud as the voice. Speech recognition then makes up words.</summary>
    Noisy,

    /// <summary>So loud that the microphone cuts it off. It is understood nearly as well.</summary>
    TooLoud,

    /// <summary>Quiet, but clear. It is understood just as well.</summary>
    Quiet,
}

/// <summary>How well the microphone hears somebody. Levels are in decibels, with 0 for the loudest there is.</summary>
/// <param name="Voice">Null when nobody spoke.</param>
/// <param name="Noise">What is heard while nobody speaks; null when that was too short to tell.</param>
/// <param name="CutOff">How much of the speech was too loud for the microphone, from 0 to 1.</param>
public sealed record SoundReview(double? Voice, double? Noise, double CutOff)
{
    /// <summary>How long somebody spoke, without the pauses.</summary>
    public TimeSpan VoiceTime { get; init; }

    /// <summary>What a microphone without any signal delivers. A real one in a silent room is above it.</summary>
    private const double Nothing = -95;

    /// <summary>
    /// Measured with Whisper large-v3-turbo and 36 short remarks in 11 strengths of noise: above it about one in ten was
    /// written down wrong, hardly more than in silence; at 4 dB one in three, and at 2 dB more than half.
    /// </summary>
    internal const double NeededDistance = 8;

    private const double QuietVoice = -50;
    private const double MostCutOff = 0.1;

    /// <summary>How far the voice is above the noise. This decides whether it is understood, not how loud it is.</summary>
    public double? Distance => Voice - Noise;

    public SoundProblem Problem =>
        Voice is null ? Noise is null or <= Nothing ? SoundProblem.NoSound : SoundProblem.NoVoice
        : Distance < NeededDistance ? SoundProblem.Noisy
        : CutOff > MostCutOff ? SoundProblem.TooLoud
        : Voice < QuietVoice ? SoundProblem.Quiet
        : SoundProblem.None;
}

/// <summary>Compares the voice with the noise around it, one frame at a time.</summary>
public sealed class SoundMeter
{
    private const float SureVoice = 0.5f;
    private const float SureNoise = 0.2f;

    /// <summary>Loudness of the last frames without speech, about three seconds.</summary>
    private const int RememberedNoise = 100;

    private const int FewestNoiseFrames = 10;
    private const int FewestVoiceFrames = 3;
    private const float LoudestSample = 0.98f;
    private const double Smallest = 1e-10;

    private readonly Queue<double> _noise = new();
    private double _voice;
    private int _voiceFrames;
    private int _voiceSamples;
    private int _cutOffFrames;

    /// <param name="probability">How likely the frame is speech, from 0 to 1.</param>
    public void Add(ReadOnlySpan<float> frame, float probability)
    {
        var (sum, atLimit) = (0.0, 0);
        foreach (var sample in frame)
        {
            sum += sample * sample;
            atLimit += Math.Abs(sample) >= LoudestSample ? 1 : 0;
        }

        var power = sum / Math.Max(1, frame.Length);
        if (probability >= SureVoice)
        {
            (_voice, _voiceFrames, _voiceSamples) = (_voice + power, _voiceFrames + 1, _voiceSamples + frame.Length);
            _cutOffFrames += atLimit > 1 ? 1 : 0;
        }
        else if (probability < SureNoise)
        {
            _noise.Enqueue(power);
            if (_noise.Count > RememberedNoise)
            {
                _noise.Dequeue();
            }
        }
    }

    /// <summary>What was heard since the last <see cref="StartAgain"/>.</summary>
    public SoundReview Review()
    {
        // The middle one: the end of a word and a door that slams are no lasting noise.
        double? noise = _noise.Count < FewestNoiseFrames ? null : _noise.Order().ElementAt(_noise.Count / 2);
        var time = TimeSpan.FromSeconds((double)_voiceSamples / SpeechFormat.SampleRate);
        if (_voiceFrames < FewestVoiceFrames)
        {
            return new SoundReview(null, ToDecibels(noise), 0) { VoiceTime = time };
        }

        // The noise goes on while somebody speaks, so it is part of what was measured.
        var voice = _voice / _voiceFrames;
        return new SoundReview(ToDecibels(Math.Max(voice - (noise ?? 0), voice / 100)), ToDecibels(noise), (double)_cutOffFrames / _voiceFrames) { VoiceTime = time };
    }

    /// <summary>For the next thing that is said. The noise around stays the same.</summary>
    public void StartAgain() => (_voice, _voiceFrames, _voiceSamples, _cutOffFrames) = (0, 0, 0, 0);

    private static double? ToDecibels(double? power) => power is { } p ? 10 * Math.Log10(Math.Max(p, Smallest)) : null;
}
