using System.Runtime.CompilerServices;
using Sarunio.Core.Audio;

namespace Sarunio.Core.Speech;

/// <summary>Listens to a microphone and cuts what it hears into turns, hands-free or with a talk button.</summary>
/// <param name="echo">Keeps the character from interrupting itself when it speaks through loudspeakers.</param>
/// <param name="ending">Waits longer when a pause sounds like thinking. Without it, every long pause ends a turn.</param>
public sealed class Listener(IAudioInput input, IVoiceActivityDetector detector, ListeningSettings settings, EchoGuard? echo = null, ITurnEndDetector? ending = null)
{
    private volatile bool _handsFree = true;
    private volatile bool _buttonDown;
    private volatile bool _isPaused;
    private readonly SoundMeter _meter = new();

    /// <summary>Someone started to speak. Raised while listening, from a background thread.</summary>
    public event Action? SpeechStarted;

    /// <summary>The loudest sample of each frame, from 0 to 1, for a level display. Raised from a background thread.</summary>
    public event Action<float>? LevelChanged;

    /// <summary>How well the microphone heard the turn that came last.</summary>
    public SoundReview? TurnSound { get; private set; }

    /// <summary>Off means only the talk button starts a turn. Can be changed while listening.</summary>
    public bool HandsFree
    {
        get => _handsFree;
        set => _handsFree = value;
    }

    /// <summary>Ignores everything that is said, while the microphone stays open.</summary>
    public bool IsPaused
    {
        get => _isPaused;
        set => _isPaused = value;
    }

    /// <summary>The talk button is pressed. What was said just before is included.</summary>
    public void StartTalking() => _buttonDown = true;

    /// <summary>The talk button is released, which ends the turn.</summary>
    public void StopTalking() => _buttonDown = false;

    /// <returns>Every finished turn, as samples at <see cref="SpeechFormat.SampleRate"/>, until cancelled or the input ends.</returns>
    /// <exception cref="EngineException">The microphone failed.</exception>
    public async IAsyncEnumerable<float[]> ListenAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var turns = new TurnDetector(settings, detector.FrameSize, ending is null ? null : SoundsFinished);
        detector.Reset();
        await foreach (var frame in ReadFramesAsync(input, detector.FrameSize, ct).ConfigureAwait(false))
        {
            LevelChanged?.Invoke(Math.Min(1, frame.Max(Math.Abs)));
            turns.HandsFree = _handsFree;
            turns.IsButtonDown = _buttonDown;
            var probability = detector.GetSpeechProbability(frame);
            var isEcho = echo?.IsEcho(frame) ?? false;
            var isIgnored = (isEcho && !turns.IsButtonDown) || _isPaused;
            if (!isEcho && !_isPaused)
            {
                _meter.Add(frame, probability);
            }

            var turnEvent = turns.Add(frame, isIgnored ? 0 : probability);
            if (turnEvent == TurnEvent.Started)
            {
                SpeechStarted?.Invoke();
            }
            else if (turnEvent == TurnEvent.Finished)
            {
                TurnSound = _meter.Review();
                _meter.StartAgain();
                yield return turns.Turn;
            }
        }
    }

    /// <summary>Cuts what a microphone delivers, in blocks of any length, into frames of the same length.</summary>
    internal static async IAsyncEnumerable<float[]> ReadFramesAsync(IAudioInput input, int frameSize, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var frame = new float[frameSize];
        var filled = 0;
        await foreach (var block in input.CaptureAsync(ct).ConfigureAwait(false))
        {
            for (var used = 0; used < block.Length;)
            {
                var count = Math.Min(block.Length - used, frame.Length - filled);
                block.AsSpan(used, count).CopyTo(frame.AsSpan(filled));
                used += count;
                filled += count;
                if (filled < frame.Length)
                {
                    continue;
                }

                yield return frame;
                frame = new float[frameSize];
                filled = 0;
            }
        }
    }

    private bool SoundsFinished(float[] turn)
    {
        var probability = ending!.GetEndProbability(turn);
        var isFinished = probability > 0.5f;
        DebugLog.Write("Hands-free", $"The pause sounds {(isFinished ? "like the end" : "like thinking, so it waits")} ({probability:P0} finished)");
        return isFinished;
    }
}
