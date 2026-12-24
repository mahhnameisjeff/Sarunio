namespace Sarunio.Core.Speech;

public sealed record ListeningSettings
{
    /// <summary>How sure the detector must be to hear speech, from 0 to 1. Lower hears quieter voices, but more noise too.</summary>
    public float Threshold { get; init; } = 0.5f;

    /// <summary>A pause longer than this ends the turn, unless it sounds unfinished; a shorter one never does.</summary>
    public TimeSpan EndOfSpeechDelay { get; init; } = TimeSpan.FromMilliseconds(800);

    /// <summary>How much longer a pause may be when the turn sounds unfinished.</summary>
    public TimeSpan ThinkingTime { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Sound kept from before speech was noticed, so the first word is complete.</summary>
    public TimeSpan PreRoll { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Anything shorter is a click or a cough.</summary>
    public TimeSpan MinSpeech { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>Sound kept after the talk button is released, because people let go during their last word.</summary>
    public TimeSpan ReleaseTail { get; init; } = TimeSpan.FromMilliseconds(250);
}

public enum TurnEvent
{
    None,

    /// <summary>Someone is really speaking, not just making a noise.</summary>
    Started,

    /// <summary>The turn is over; <see cref="TurnDetector.Turn"/> holds it.</summary>
    Finished,
}

/// <summary>
/// Finds where a turn starts and ends in a stream of sound frames: by listening for pauses, or by a talk button.
/// </summary>
/// <param name="frameSize">Samples per frame.</param>
/// <param name="soundsFinished">Asked once in every pause that could end the turn. Without it, every such pause does.</param>
public sealed class TurnDetector(ListeningSettings settings, int frameSize, Func<float[], bool>? soundsFinished = null)
{
    /// <summary>A started turn goes on at a lower probability, so quiet word endings do not count as a pause.</summary>
    private const float ExitMargin = 0.15f;

    /// <summary>Only protects against a stuck button or constant noise.</summary>
    private static readonly TimeSpan MaxTurn = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan KeptSilence = TimeSpan.FromMilliseconds(250);

    /// <summary>Less than for the recogniser: the more silence Smart Turn hears, the more finished a broken-off sentence sounds to it.</summary>
    private static readonly TimeSpan JudgedSilence = TimeSpan.FromMilliseconds(100);

    private readonly Queue<float[]> _preRoll = new();
    private List<float[]>? _turn;
    private int _speechFrames;
    private int _silentFrames;
    private bool _byButton;
    private bool _started;
    private bool _isThinking;
    private int _tailFrames;

    /// <summary>True while the talk button is held.</summary>
    public bool IsButtonDown { get; set; }

    /// <summary>Whether speech alone starts a turn.</summary>
    public bool HandsFree { get; set; } = true;

    /// <summary>The last finished turn.</summary>
    public float[] Turn { get; private set; } = [];

    /// <param name="frame">Kept, so the caller must not change it afterwards.</param>
    public TurnEvent Add(float[] frame, float probability)
    {
        if (_turn is null)
        {
            _preRoll.Enqueue(frame);
            while (_preRoll.Count > CountFrames(settings.PreRoll) + 1)
            {
                _preRoll.Dequeue();
            }

            if (!IsButtonDown && !(HandsFree && probability >= settings.Threshold))
            {
                return TurnEvent.None;
            }

            _turn = [.. _preRoll];
            _preRoll.Clear();
            (_speechFrames, _silentFrames, _started, _byButton, _isThinking) = (0, 0, false, IsButtonDown, false);
            _tailFrames = CountFrames(settings.ReleaseTail);
        }
        else
        {
            _turn.Add(frame);

            // Pressing the button in mid-sentence takes over, so a pause no longer ends the turn.
            _byButton |= IsButtonDown;
        }

        if (probability >= settings.Threshold)
        {
            _speechFrames++;
        }

        _silentFrames = probability >= settings.Threshold - ExitMargin ? 0 : _silentFrames + 1;
        if (IsOver())
        {
            return Finish();
        }

        if (!_started && _speechFrames >= MinSpeechFrames)
        {
            _started = true;
            return TurnEvent.Started;
        }

        return TurnEvent.None;
    }

    private int MinSpeechFrames => Math.Max(1, CountFrames(settings.MinSpeech));

    private bool IsOver()
    {
        if (_turn!.Count > CountFrames(MaxTurn))
        {
            return true;
        }

        if (_byButton)
        {
            return !IsButtonDown && _tailFrames-- <= 0;
        }

        var pause = CountFrames(settings.EndOfSpeechDelay);
        if (_silentFrames == pause + 1)
        {
            _isThinking = soundsFinished is not null && _speechFrames >= MinSpeechFrames && !soundsFinished(CutTurn(JudgedSilence));
        }

        return _silentFrames > (_isThinking ? CountFrames(settings.EndOfSpeechDelay + settings.ThinkingTime) : pause);
    }

    /// <summary>The turn so far, without most of the silence at its end.</summary>
    private float[] CutTurn(TimeSpan silence) => [.. _turn!.SkipLast(Math.Max(0, _silentFrames - CountFrames(silence))).SelectMany(f => f)];

    private TurnEvent Finish()
    {
        var turn = _turn!;
        Turn = _speechFrames < MinSpeechFrames ? [] : CutTurn(KeptSilence);
        _turn = null;

        // Whoever goes on right away still gets a complete first word.
        foreach (var frame in turn.TakeLast(CountFrames(settings.PreRoll)))
        {
            _preRoll.Enqueue(frame);
        }

        // Speech recognisers make up words when they get nothing but noise.
        return Turn.Length > 0 ? TurnEvent.Finished : TurnEvent.None;
    }

    /// <summary>Rounded up, so a limit is never shorter than its setting says.</summary>
    private int CountFrames(TimeSpan time) => (int)Math.Ceiling(time.TotalSeconds * SpeechFormat.SampleRate / frameSize);
}
