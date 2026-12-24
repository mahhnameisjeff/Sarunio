using System.Globalization;
using Sarunio.Core.Audio;

namespace Sarunio.Core.Speech;

/// <param name="Speech">What was said, at <see cref="SpeechFormat.SampleRate"/>; empty when nobody spoke.</param>
public sealed record MicrophoneTestResult(SoundReview Sound, float[] Speech);

/// <summary>What the test found, in words for the user.</summary>
public sealed record MicrophoneVerdict(bool IsGood, string Title, string Text);

/// <summary>Finds out whether a microphone is good enough: first it listens to the noise, then to the user.</summary>
public static class MicrophoneTest
{
    /// <summary>Before that, some microphones click or are still turned down.</summary>
    private static readonly TimeSpan Warmup = TimeSpan.FromMilliseconds(400);

    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2.4);

    /// <summary>In loud noise it is hard to tell when somebody has finished, or that they speak at all.</summary>
    private static readonly TimeSpan LongestSpeech = TimeSpan.FromSeconds(12);

    private static readonly TimeSpan EnoughSpeech = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan EndPause = TimeSpan.FromSeconds(1.2);

    private const float SureVoice = 0.5f;

    /// <param name="detector">Used by nobody else meanwhile, because it remembers what it heard.</param>
    /// <param name="speakNow">Called when the noise is measured and the user should speak.</param>
    /// <param name="levelChanged">Gets the loudest sample of each frame, from 0 to 1.</param>
    /// <exception cref="EngineException">The microphone failed.</exception>
    public static async Task<MicrophoneTestResult> RunAsync(
        IAudioInput input, IVoiceActivityDetector detector, Action? speakNow = null, Action<float>? levelChanged = null, CancellationToken ct = default)
    {
        TimeSpan Length(int frames) => TimeSpan.FromSeconds((double)frames * detector.FrameSize / SpeechFormat.SampleRate);
        var meter = new SoundMeter();
        var speech = new List<float[]>();
        var (heard, voiced, pause) = (0, 0, 0);
        detector.Reset();
        await foreach (var frame in Listener.ReadFramesAsync(input, detector.FrameSize, ct).ConfigureAwait(false))
        {
            levelChanged?.Invoke(Math.Min(1, frame.Max(Math.Abs)));
            var probability = detector.GetSpeechProbability(frame);
            heard++;
            if (Length(heard) <= Warmup)
            {
                continue;
            }

            meter.Add(frame, probability);
            if (Length(heard) <= Quiet)
            {
                if (Length(heard + 1) > Quiet)
                {
                    // Whoever spoke too early does so again.
                    meter.StartAgain();
                    speakNow?.Invoke();
                }

                continue;
            }

            speech.Add(frame);
            (voiced, pause) = probability >= SureVoice ? (voiced + 1, 0) : (voiced, pause + 1);
            if (Length(speech.Count) >= LongestSpeech || (Length(voiced) >= EnoughSpeech && Length(pause) >= EndPause))
            {
                break;
            }
        }

        return new MicrophoneTestResult(meter.Review(), voiced == 0 ? [] : [.. speech.SelectMany(f => f)]);
    }

    /// <summary>For the chat, when words get lost there.</summary>
    /// <param name="isLost">Something the user said was left out because of it.</param>
    public static string DescribeLoss(bool isLost) =>
        (isLost ? "Something you said could not be understood, because it arrived too noisy or too short." : "Your microphone hears nearly as much noise as voice, so words get lost or come out wrong.")
        + " Test your microphone in Settings, under Sound: it says what is wrong and what helps.";

    /// <param name="understood">What speech recognition wrote down; null when it was not asked.</param>
    public static MicrophoneVerdict Describe(SoundReview sound, string? understood)
    {
        var (isGood, title, text) = sound.Problem switch
        {
            SoundProblem.NoSound => (false, "The microphone is silent",
                "Nothing arrives, not even noise. It may be muted, for example with a switch on the headset, or it is not the one you speak into. Choose another microphone and test again."),
            SoundProblem.NoVoice => (false, "Nobody was heard",
                "The microphone works, but it heard no voice. Check that it is the one you speak into, and test again."),
            SoundProblem.Noisy => (false, "Too much noise",
                "The noise is nearly as loud as your voice, so words get lost or come out wrong. Move closer to the microphone, turn off fans and music, or choose another microphone. "
                + "Turning the microphone up does not help, because the noise gets louder too."),
            SoundProblem.TooLoud => (true, "Good, but too loud",
                "Your voice is clear, but its loudest parts are cut off. Turn the microphone down a little in the sound settings of Windows."),
            SoundProblem.Quiet => (true, "Good enough",
                "Your voice is quiet, but clear, and that is what counts."),
            _ => (true, "Your microphone is good",
                "Your voice is loud enough and clear."),
        };

        if (understood is not null && sound.Voice is not null)
        {
            text += understood.Length > 0 ? $"\n\nUnderstood: “{understood}”" : "\n\nNo words were understood.";
            if (isGood)
            {
                (isGood, title) = understood.Length > 0 ? (true, title) : (false, "Your voice arrives, but not the words");
                text += understood.Length > 0 ? " If you said something else, check the language you speak." : " Check the language you speak, and test again.";
            }
        }

        return new MicrophoneVerdict(isGood, title, sound.Distance is null ? text : $"{text}\n\n{Measure(sound)}");
    }

    /// <summary>The numbers, to compare microphones.</summary>
    private static string Measure(SoundReview sound) => string.Create(CultureInfo.InvariantCulture,
        $"Your voice is {Math.Max(0, sound.Distance!.Value):F0} dB above the noise. From {SoundReview.NeededDistance:F0} dB on you are understood well, and 20 dB or more is very good.");
}
