namespace Sarunio.Core.Speech;

/// <summary>
/// Tells the user's voice from the character's own, which the microphone also hears through the speakers. It learns
/// how loud the played sound arrives, and treats everything up to that level as echo. With headphones nothing
/// arrives, so nothing is held back.
/// </summary>
public sealed class EchoGuard(TimeProvider? time = null)
{
    /// <summary>How long played sound can still be heard: the delay of both devices plus the room's reverberation.</summary>
    private static readonly TimeSpan EchoTime = TimeSpan.FromMilliseconds(500);

    private const float SilentLevel = 0.003f;

    /// <summary>
    /// The user has to be this much louder than the echo (3 dB). In simulated rooms the character never interrupted
    /// itself at this value, and a user 5 dB above the echo was always noticed.
    /// </summary>
    private const float Margin = 1.4f;

    /// <summary>How fast the learned level can rise. Slow, so that a voice over the echo is noticed before it is learned.</summary>
    private const float MaxRise = 1.1f;

    private const int FramesToLearn = 10;
    private const int RememberedFrames = 60;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private readonly Queue<(long Time, float Level)> _played = new();
    private readonly Queue<float> _echoLevels = new();

    /// <summary>Reports sound that is being sent to the speakers.</summary>
    public void AddPlayed(ReadOnlySpan<float> samples)
    {
        var level = GetLevel(samples);
        lock (_lock)
        {
            _played.Enqueue((_time.GetTimestamp(), level));
            Forget();
        }
    }

    /// <returns>True when the recorded frame holds nothing louder than the character's own voice.</returns>
    public bool IsEcho(ReadOnlySpan<float> frame)
    {
        var level = GetLevel(frame);
        lock (_lock)
        {
            Forget();
            var loudest = _played.Count == 0 ? 0 : _played.Max(p => p.Level);
            if (loudest < SilentLevel)
            {
                return false;
            }

            var ratio = level / loudest;
            if (_echoLevels.Count < FramesToLearn)
            {
                _echoLevels.Enqueue(ratio);
                return true;
            }

            var usual = _echoLevels.Order().ElementAt(_echoLevels.Count * 9 / 10);
            _echoLevels.Enqueue(Math.Min(ratio, Math.Max(usual * MaxRise, 0.001f)));
            if (_echoLevels.Count > RememberedFrames)
            {
                _echoLevels.Dequeue();
            }

            return ratio <= usual * Margin;
        }
    }

    private void Forget()
    {
        while (_played.TryPeek(out var oldest) && _time.GetElapsedTime(oldest.Time) > EchoTime)
        {
            _played.Dequeue();
        }
    }

    private static float GetLevel(ReadOnlySpan<float> samples)
    {
        var sum = 0.0;
        foreach (var sample in samples)
        {
            sum += sample * sample;
        }

        return samples.Length == 0 ? 0 : (float)Math.Sqrt(sum / samples.Length);
    }
}
