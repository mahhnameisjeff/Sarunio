using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Sarunio.Core.Audio;
using Sarunio.Core.Models;

namespace Sarunio.Core.Voice;

/// <summary>One sentence to say, and how.</summary>
/// <param name="Manner">How to say it, for voices that follow that; null for the voice's own way.</param>
/// <param name="IsNarration">Read by the narrator, not said by the character.</param>
public sealed record SpokenLine(string Text, string VoiceId, string? Manner = null, bool IsNarration = false)
{
    /// <summary>Counts instead of the speed for all lines, for characters who do not speak equally fast.</summary>
    public double? Speed { get; init; }

    /// <summary>The mood that the character gave for it, in its own words, also when the voice cannot follow one. Null when it gave none.</summary>
    public string? Mood { get; init; }

    /// <summary>For whoever has to know later which part of a reply the line belongs to.</summary>
    public int Part { get; init; }
}

/// <summary>Says sentences out loud, one after another, with any voice engine.</summary>
public sealed class Speaker(IAudioOutput output)
{
    private static readonly TimeSpan SentencePause = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ClausePause = TimeSpan.FromMilliseconds(100);

    /// <summary>Opening and closing usually takes less than a tenth of this. A Bluetooth headset may have to wake up first.</summary>
    private static readonly TimeSpan SlowDevice = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private CancellationTokenSource? _current;

    /// <summary>A line starts to play. Has its sound, for whoever moves a mouth to it. Raised from a background thread.</summary>
    public event Action<SpokenLine, SpeechAudio>? Playing;

    /// <summary>Makes each sentence speakable before the voice gets it; see <see cref="Voice.Speakable"/>. A new one counts from the next sentence.</summary>
    public Speakable Speakable { get; set; } = Speakable.Plain;

    /// <summary>From where the voice is heard, in a game; null in the middle. A new one counts from the next reply, but it may move at any time.</summary>
    public SoundPlace? Place { get; set; }

    /// <summary>
    /// Speaks until the sentences run out. The next sentence is prepared while the current one plays.
    /// </summary>
    /// <param name="started">Called when a sentence starts to play, with its text.</param>
    /// <param name="manner">Asked before each sentence: how to speak it, for voices that follow that.</param>
    /// <returns>False when <see cref="StopSpeaking"/> ended it early.</returns>
    /// <exception cref="EngineException">The voice or the speakers failed.</exception>
    public Task<bool> SpeakAsync(
        ITextToSpeech engine, IAsyncEnumerable<string> sentences, string voiceId, double speed, Action<string>? started, CancellationToken ct, Func<string?>? manner = null) =>
        SpeakAsync(engine, ToLines(sentences, voiceId, manner), speed, line => started?.Invoke(line.Text), ct);

    /// <summary>Speaks until the lines run out, each in its own voice. The next line is prepared while the current one plays.</summary>
    /// <param name="started">Called when a line starts to play.</param>
    /// <returns>False when <see cref="StopSpeaking"/> ended it early.</returns>
    /// <exception cref="EngineException">The voice or the speakers failed.</exception>
    public async Task<bool> SpeakAsync(ITextToSpeech engine, IAsyncEnumerable<SpokenLine> lines, double speed, Action<SpokenLine>? started, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_lock)
        {
            _current = _current is null ? stop : throw new InvalidOperationException("The speaker is already speaking.");
        }

        long? closing = null;
        try
        {
            // Opened right away, so the device is ready by the time the first sentence is.
            var opening = Stopwatch.GetTimestamp();
            await using var session = await output.OpenAsync(engine.SampleRate, stop.Token, Place).ConfigureAwait(false);
            NoteSlowDevice("open", opening);
            await using var silence = stop.Token.Register(session.Clear);
            var prepared = Channel.CreateBounded<(SpokenLine Line, SpeechAudio Audio)>(1);
            var preparing = PrepareAsync(engine, lines, speed, () => Speakable, prepared.Writer, stop.Token);
            try
            {
                var previous = Task.CompletedTask;
                await foreach (var (line, audio) in prepared.Reader.ReadAllAsync(stop.Token).ConfigureAwait(false))
                {
                    var playing = session.Enqueue(audio, () =>
                    {
                        started?.Invoke(line);
                        Playing?.Invoke(line, audio);
                    });

                    // At most one sentence waits behind the one that plays.
                    await previous.ConfigureAwait(false);
                    previous = playing;
                }

                await previous.ConfigureAwait(false);
            }
            finally
            {
                await stop.CancelAsync().ConfigureAwait(false);
                await preparing.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                closing = Stopwatch.GetTimestamp();
            }

            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            lock (_lock)
            {
                _current = null;
            }

            if (closing is { } since)
            {
                NoteSlowDevice("close", since);
            }
        }
    }

    private static void NoteSlowDevice(string what, long since)
    {
        var time = Stopwatch.GetElapsedTime(since);
        var text = string.Create(CultureInfo.InvariantCulture, $"The speakers took {time.TotalSeconds:F1} s to {what}");
        if (time < SlowDevice)
        {
            DetailLog.Write("Speakers", text);
        }
        else
        {
            DebugLog.Write("Speakers", text);
            RunNotes.AddWait(text);
        }
    }

    /// <summary>Goes silent at once. Safe to call at any time and from any thread.</summary>
    public void StopSpeaking()
    {
        lock (_lock)
        {
            _current?.Cancel();
        }
    }

    private static async IAsyncEnumerable<SpokenLine> ToLines(
        IAsyncEnumerable<string> sentences, string voiceId, Func<string?>? manner, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var sentence in sentences.WithCancellation(ct).ConfigureAwait(false))
        {
            yield return new SpokenLine(sentence, voiceId, manner?.Invoke());
        }
    }

    private static async Task PrepareAsync(ITextToSpeech engine, IAsyncEnumerable<SpokenLine> lines, double speed, Func<Speakable> speakable,
        ChannelWriter<(SpokenLine, SpeechAudio)> prepared, CancellationToken ct)
    {
        try
        {
            await foreach (var line in lines.WithCancellation(ct).ConfigureAwait(false))
            {
                // An engine may not be able to stop in the middle of a sentence, but nobody has to wait for it.
                var audio = await engine.SynthesizeAsync(speakable().Prepare(line.Text), line.VoiceId, line.Speed ?? speed, line.Manner, ct).WaitAsync(ct).ConfigureAwait(false);
                if (audio.Samples.Length > 0)
                {
                    await prepared.WriteAsync((line, SetPauses(audio, line.Text)), ct).ConfigureAwait(false);
                }
            }

            prepared.Complete();
        }
        catch (Exception e)
        {
            prepared.Complete(e);
        }
    }

    /// <summary>
    /// Engines leave silence of varying length around a sentence. Cutting it lets speech start sooner, and a fixed
    /// pause after each sentence keeps the rhythm even.
    /// </summary>
    public static SpeechAudio SetPauses(SpeechAudio audio, string sentence)
    {
        const float silence = 0.005f;
        var samples = audio.Samples;
        var margin = audio.SampleRate / 50;
        var first = Array.FindIndex(samples, s => Math.Abs(s) > silence);
        if (first < 0)
        {
            return audio;
        }

        var start = Math.Max(0, first - margin);
        var end = Math.Min(samples.Length, Array.FindLastIndex(samples, s => Math.Abs(s) > silence) + margin);
        var pause = sentence.Length > 0 && ",;:—–".Contains(sentence[^1]) ? ClausePause : SentencePause;
        var result = new float[end - start + (int)(pause.TotalSeconds * audio.SampleRate)];
        samples.AsSpan(start, end - start).CopyTo(result);
        return audio with { Samples = result };
    }
}
