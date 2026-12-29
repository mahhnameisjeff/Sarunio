using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Sarunio.Core.Characters;
using Sarunio.Core.Content;
using Sarunio.Core.Llm;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Conversation;

public enum ConversationState
{
    Idle,
    Listening,
    Transcribing,
    Thinking,
    Speaking,
}

/// <summary>How somebody in a scene sounds.</summary>
/// <param name="VoiceId">From the voice model that speaks for all of them.</param>
/// <param name="NarratorId">What reads the narration in their part, from the same voice model; null when it is only written.</param>
public sealed record MemberVoice(string VoiceId, double Speed, string? NarratorId = null);

/// <summary>Everything a conversation needs, already loaded.</summary>
public sealed record ConversationParts
{
    /// <summary>In a scene, what <see cref="Characters.Cast.ToCharacter"/> makes of it.</summary>
    public required Character Character { get; init; }

    /// <summary>Everybody in the scene; null when the user talks with one character.</summary>
    public Cast? Cast { get; init; }

    /// <summary>In a scene, the voice of each character by their id.</summary>
    public IReadOnlyDictionary<string, MemberVoice> MemberVoices { get; init; } = new Dictionary<string, MemberVoice>();

    public required string UserName { get; init; }

    public required Listener Listener { get; init; }

    public required ISpeechToText SpeechToText { get; init; }

    public required string Language { get; init; }

    public required ILlmEngine Chat { get; init; }

    public required SamplerSettings Sampler { get; init; }

    /// <summary>The chat model may answer only while explicit talk is possible, so only among adults; see <see cref="TalkModels.WithUsualChat"/>.</summary>
    public bool IsOnlyForAdults { get; init; }

    public required ITextToSpeech Voice { get; init; }

    public required string VoiceId { get; init; }

    /// <summary>The voice that reads narration aloud, from the same voice model; null when narration is only shown. In a scene each has their own; see <see cref="MemberVoices"/>.</summary>
    public string? NarratorId { get; init; }

    /// <summary>See <see cref="AppSettings.NarratorFollowsMood"/>.</summary>
    public bool NarratorFollowsMood { get; init; }

    /// <summary>The chat model writes the character's first words. Otherwise it says the greeting as it was written, if there is one.</summary>
    public bool OpensItself { get; init; }

    public double Speed { get; init; } = 1;

    public required Speaker Speaker { get; init; }

    /// <summary>What was said before, and what the model gets to see of it.</summary>
    public required ConversationMemory Memory { get; init; }

    /// <summary>Highest message id used so far.</summary>
    public int LastMessageId { get; init; }

    /// <summary>Tells how long nobody has said anything; see <see cref="ConversationLoop.GoesOnAfter"/>.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <param name="Id">Stays the same while the text grows.</param>
/// <param name="IsComplete">False while the reply is still being written or spoken.</param>
public sealed record ConversationMessage(int Id, ChatRole Role, string Text, bool IsComplete)
{
    /// <summary>Who said it, in a scene; null for the user and when there is only one character.</summary>
    public Participant? By { get; init; }

    /// <summary>Said out of character, to direct it: it is shown, but neither remembered nor saved.</summary>
    public bool IsAside { get; init; }

    /// <summary>Nobody said it: a game told that it happened; see <see cref="ConversationLoop.Notice"/>.</summary>
    public bool IsNotice { get; init; }

    /// <summary>How many messages of the conversation came before it, once it is part of it; see <see cref="ConversationLoop.Edit"/>.</summary>
    public int? Position { get; init; }
}

/// <summary>How long the last reply took, counted from the end of the user's turn. Null for what did not happen.</summary>
public sealed record ReplyTimings(TimeSpan? Transcribed, TimeSpan? FirstWord, TimeSpan? FirstSound);

/// <summary>
/// A spoken conversation: listens, writes down, thinks and speaks, and stops as soon as the user talks again.
/// Events come from background threads.
/// </summary>
public sealed class ConversationLoop : IDisposable
{
    /// <summary>A door that slams is no reason for a warning.</summary>
    private const int PoorTurnsUntilWarning = 2;

    /// <summary>
    /// Nobody says "Thank you" faster: said clearly, it was at least 0.45 s of voice. Speech recognition writes it for
    /// pieces of other words, a click or a breath, and those were 0.35 s at most.
    /// </summary>
    private static readonly TimeSpan ShortestThanks = TimeSpan.FromSeconds(0.4);

    /// <summary>So often in a row the character goes on by itself. Then it waits, because the user may have left.</summary>
    private const int MostUnasked = 3;

    /// <summary>The character does what the user asked for, so its answer needs no second look.</summary>
    private bool _hasActed;

    /// <summary>For each recent reply, whether it had a tone of voice.</summary>
    private readonly List<bool> _moods = [];
    private bool _hasWarnedOfMoods;
    private bool _hasAskedForUsualModel;
    private int _poorTurns;

    private readonly ConversationParts _parts;
    private readonly Channel<Turn> _turns = Channel.CreateUnbounded<Turn>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _lock = new();
    private CancellationTokenSource? _reply;
    private ConversationState _step = ConversationState.Idle;
    private ConversationState _reported = ConversationState.Idle;
    private bool _userSpeaks;
    private bool _buttonDown;
    private long _pressedAt;

    private volatile bool _tellsNext;
    private volatile bool _directsNext;

    /// <summary>Runs while nobody says anything.</summary>
    private readonly ITimer _silence;
    private TimeSpan? _goesOnAfter;
    private bool _keepsQuiet;

    /// <summary>How often in a row the character went on by itself. Nobody has spoken yet, and whoever opens an old conversation may only want to read it.</summary>
    private int _unasked = MostUnasked;

    /// <summary>When the button was let go and the turn has not arrived yet, as a timestamp; else 0.</summary>
    private long _releasedAt;
    private int _lastId;

    public ConversationLoop(ConversationParts parts)
    {
        _parts = parts;
        _lastId = parts.LastMessageId;
        _silence = parts.Time.CreateTimer(_ => OnSilence(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        parts.Listener.SpeechStarted += OnSpeechStarted;
    }

    public event Action<ConversationState>? StateChanged;

    /// <summary>A message was added, or the one with the same id has new text.</summary>
    public event Action<ConversationMessage>? MessageChanged;

    /// <summary>A reply was interrupted before its first word was heard.</summary>
    public event Action<int>? MessageRemoved;

    public event Action<ReplyTimings>? TimingsChanged;

    /// <summary>The chat model keeps leaving out the tone of voice that the voice is waiting for. Raised once, from a background thread.</summary>
    public event Action? MoodsForgotten;

    /// <summary>The microphone does not work. The conversation goes on with <see cref="Say"/>.</summary>
    public event Action<EngineException>? ListeningFailed;

    /// <summary>
    /// Too little of the user's voice arrives, so words get lost. True when something the user said was left out because
    /// of it. See <see cref="MicrophoneTest.DescribeLoss"/>.
    /// </summary>
    public event Action<bool>? HardToHear;

    /// <summary>The user's last message and what came after it are forgotten. Holds what it said.</summary>
    public event Action<string>? TakenBack;

    /// <summary><see cref="TellsNext"/> was used up, or the user said only the word for it.</summary>
    public event Action<bool>? TellsNextChanged;

    /// <summary><see cref="DirectsNext"/> was used up, or the user said only the word for it.</summary>
    public event Action<bool>? DirectsNextChanged;

    /// <summary>The user has directed the character while talking; see <see cref="ConversationMemory.Directions"/>.</summary>
    public event Action? DirectionsChanged;

    /// <summary>A message of the user and everything after it are forgotten, to be said again in other words. Holds where it was.</summary>
    public event Action<int>? TakenBackFrom;

    /// <summary>A message could not be changed, because it is already part of the notes.</summary>
    public event Action? EditRefused;

    /// <summary>The user's words or an answer were left out; see <see cref="ContentRules.Refused"/>.</summary>
    public event Action? ContentRefused;

    /// <summary>An age under 18 came up, so this chat model does not answer any more; see <see cref="ConversationParts.IsOnlyForAdults"/>. Said once.</summary>
    public event Action? UsualModelNeeded;

    /// <summary>The character agreed to send a picture, and has said so. Carries the conversation up to there; see <see cref="PictureRequest"/>.</summary>
    public event Action<IReadOnlyList<ChatMessage>>? PictureOffered;

    /// <summary>The character does something besides talking. Raised before it answers a request, or while it says that it does something; see <see cref="ConversationMemory.Actions"/>.</summary>
    public event Action<CharacterAction>? ActionChosen;

    public ConversationState State
    {
        get
        {
            lock (_lock)
            {
                return _reported;
            }
        }
    }

    /// <summary>What the user says next, by voice, is what happens and not something said; see <see cref="Happening"/>. Only once.</summary>
    public bool TellsNext
    {
        get => _tellsNext;
        set => _tellsNext = value;
    }

    /// <summary>What the user says next, by voice, directs the character and is no part of the conversation; see <see cref="OutOfCharacter"/>. Only once, and not in a scene.</summary>
    public bool DirectsNext
    {
        get => _directsNext;
        set => _directsNext = value;
    }

    /// <summary>
    /// The character goes on by itself when nobody has said anything for so long, a few times in a row at most; see
    /// <see cref="GoOn"/>. Null waits for the user.
    /// </summary>
    public TimeSpan? GoesOnAfter
    {
        get
        {
            lock (_lock)
            {
                return _goesOnAfter;
            }
        }

        set
        {
            lock (_lock)
            {
                if (_goesOnAfter != value)
                {
                    _goesOnAfter = value;
                    WatchSilence();
                }
            }
        }
    }

    /// <summary>The user has something else in hand, for example a message that is being typed, so the character does not go on by itself. The silence begins anew after it.</summary>
    public bool KeepsQuiet
    {
        get
        {
            lock (_lock)
            {
                return _keepsQuiet;
            }
        }

        set
        {
            lock (_lock)
            {
                if (_keepsQuiet != value)
                {
                    _keepsQuiet = value;
                    WatchSilence();
                }
            }
        }
    }

    /// <summary>Highest message id used so far.</summary>
    public int LastMessageId => _lastId;

    /// <summary>Runs until cancelled.</summary>
    /// <exception cref="EngineException">An engine or device failed; the conversation is over.</exception>
    public async Task RunAsync(CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var listening = ListenAsync(stop.Token);
        try
        {
            // A conversation from another day may need tidying up for this model.
            _parts.Memory.Tidy();
            _parts.Memory.NotePlace();
            if (_parts.Memory.Messages.Count == 0 && _turns.Reader.TryPeek(out var first) && first.Text is not null)
            {
                // The user has written already, so the user begins.
            }
            else if (_parts.Memory.Messages.Count == 0 && _parts.OpensItself)
            {
                await ReplyAsync(_parts.Cast is null ? stop => WriteReplyAsync(null, stop) : null, null, ct).ConfigureAwait(false);
            }
            else if (_parts.Memory.Messages.Count == 0 && PromptBuilder.Greeting(_parts.Character, _parts.UserName) is { } greeting)
            {
                await ReplyAsync(_ => Once(greeting.Text), null, ct).ConfigureAwait(false);
            }

            await foreach (var turn in _turns.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await AnswerAsync(turn, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await listening.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await _parts.Memory.StopTidyingAsync().ConfigureAwait(false);
            SetStep(ConversationState.Idle);
        }
    }

    /// <summary>The talk button is pressed: the character stops at once and listens.</summary>
    public void StartTalking()
    {
        lock (_lock)
        {
            _buttonDown = true;
            (_pressedAt, _releasedAt) = (TimeProvider.System.GetTimestamp(), 0);
        }

        DetailLog.Write("Talk button", "Pressed");
        _parts.Listener.StartTalking();
        StopReply();
        ReportState();
    }

    public void StopTalking()
    {
        _parts.Listener.StopTalking();
        TimeSpan? held = null;
        lock (_lock)
        {
            if (_buttonDown)
            {
                (_buttonDown, _releasedAt) = (false, TimeProvider.System.GetTimestamp());
                held = TimeProvider.System.GetElapsedTime(_pressedAt, _releasedAt);
            }
        }

        if (held is { } time)
        {
            DebugLog.Write("Talk button", string.Create(CultureInfo.InvariantCulture, $"Let go after {time.TotalSeconds:F1} s"));
        }

        ReportState();

        // When nothing was said, something the user said before may still wait for an answer.
        _turns.Writer.TryWrite(new Turn(null, null, TimeProvider.System.GetTimestamp()));
    }

    /// <summary>Answers typed words like spoken ones.</summary>
    public void Say(string text)
    {
        DetailLog.Write("Keyboard", "Typed", text);
        StopReply();
        _turns.Writer.TryWrite(new Turn(null, text, TimeProvider.System.GetTimestamp()));
    }

    /// <summary>Answers what the user said last, when the conversation had to stop before there was an answer. Does nothing when there was one.</summary>
    public void AnswerWhatWaits() => _turns.Writer.TryWrite(new Turn(null, null, TimeProvider.System.GetTimestamp()));

    /// <summary>The character goes on without the user, and in a scene they talk with each other. Whoever speaks now ends first.</summary>
    public void GoOn() => _turns.Writer.TryWrite(new Turn(null, null, TimeProvider.System.GetTimestamp()) { GoesOn = true });

    /// <summary>
    /// Something has happened in a game, and the character reacts to it. It never interrupts. After a few times without a word
    /// from the user the character only remembers it, so that what it does and what comes of it do not go on for ever.
    /// </summary>
    /// <param name="what">In a sentence, for example "The bell rings."</param>
    public void Notice(string what) => _turns.Writer.TryWrite(new Turn(null, Happening.Write(PromptBuilder.FillNames(what, _parts.Memory.Character, _parts.UserName)), TimeProvider.System.GetTimestamp()) { IsNotice = true });

    /// <summary>Forgets what the user said last, with the answer to it; see <see cref="TakenBack"/>.</summary>
    public void TakeBack()
    {
        StopReply();
        _turns.Writer.TryWrite(new Turn(null, null, TimeProvider.System.GetTimestamp()) { TakesBack = true });
    }

    /// <summary>
    /// Says one of the user's messages again in other words: it and everything after it are forgotten, and the
    /// character answers the new words. See <see cref="TakenBackFrom"/>.
    /// </summary>
    /// <param name="position">How many messages came before it; see <see cref="ConversationMessage.Position"/>.</param>
    public void Edit(int position, string text)
    {
        StopReply();
        _turns.Writer.TryWrite(new Turn(null, text, TimeProvider.System.GetTimestamp()) { EditsFrom = position });
    }

    /// <summary>Stops the current reply without saying anything. Whoever does that wants quiet, so the character does not go on by itself before the user has said something.</summary>
    public void Interrupt()
    {
        lock (_lock)
        {
            _unasked = MostUnasked;
            WatchSilence();
        }

        StopReply();
    }

    private void StopReply()
    {
        lock (_lock)
        {
            if (_reply is { IsCancellationRequested: false } reply)
            {
                DetailLog.Write("Reply", "Interrupted by the user");
                reply.Cancel();
            }
        }
    }

    public void Dispose()
    {
        _parts.Listener.SpeechStarted -= OnSpeechStarted;
        _silence.Dispose();
    }

    /// <summary>Lets the silence begin, or ends it when somebody is busy. Call it inside the lock whenever something of that changes.</summary>
    private void WatchSilence() => _silence.Change(IsSilent && _goesOnAfter is { } time ? time : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

    /// <summary>Nobody does anything, and the character may speak up. Read it inside the lock.</summary>
    private bool IsSilent => _reported == ConversationState.Idle && !_keepsQuiet && _unasked < MostUnasked;

    private void OnSilence()
    {
        lock (_lock)
        {
            if (!IsSilent || _goesOnAfter is null)
            {
                return;
            }
        }

        DetailLog.Write("Conversation", "Nobody says anything, so it goes on by itself");
        _turns.Writer.TryWrite(new Turn(null, null, TimeProvider.System.GetTimestamp()) { GoesOn = true, IsUnasked = true });
    }

    private void OnSpeechStarted()
    {
        DetailLog.Write("Hearing", "Somebody speaks");
        lock (_lock)
        {
            _userSpeaks = true;

            // Then it is not the button that ends this turn.
            _releasedAt = _buttonDown ? _releasedAt : 0;
        }

        StopReply();
        ReportState();
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var samples in _parts.Listener.ListenAsync(ct).ConfigureAwait(false))
            {
                DetailLog.Write("Hearing", string.Create(CultureInfo.InvariantCulture, $"The turn is over, with {samples.Length / (double)SpeechFormat.SampleRate:F1} s of sound"));

                // All at once: whoever sees that nobody speaks any more must also see that there is a turn to answer.
                lock (_lock)
                {
                    _turns.Writer.TryWrite(new Turn(samples, null, TimeProvider.System.GetTimestamp()) { Sound = _parts.Listener.TurnSound, Released = _releasedAt == 0 ? null : _releasedAt });
                    (_userSpeaks, _releasedAt) = (false, 0);
                    _step = _step == ConversationState.Idle ? ConversationState.Transcribing : _step;
                }

                ReportState();
            }
        }
        catch (EngineException e) when (e.IsSoundProblem)
        {
            // Nobody speaks any more, whatever the microphone heard last.
            lock (_lock)
            {
                _userSpeaks = false;
            }

            ReportState();
            ListeningFailed?.Invoke(e);
        }
        catch (Exception e)
        {
            _turns.Writer.TryComplete(e);
        }
    }

    private async Task AnswerAsync(Turn turn, CancellationToken ct)
    {
        if (turn.TakesBack)
        {
            if (await _parts.Memory.TakeBackAsync().ConfigureAwait(false) is { } forgotten)
            {
                TakenBack?.Invoke(forgotten);
            }

            return;
        }

        if (turn.Text is { Length: > 0 } typed && IsRefused(typed))
        {
            return;
        }

        if (turn.EditsFrom is { } from)
        {
            if (await _parts.Memory.TakeBackFromAsync(from).ConfigureAwait(false) is null)
            {
                EditRefused?.Invoke();
                return;
            }

            TakenBackFrom?.Invoke(from);
        }

        var clock = new TurnClock(turn.Released ?? turn.Ended);
        if (turn.Released is not null)
        {
            clock.Mark("last sound from the microphone", turn.Ended);
        }

        clock.Mark("waiting for the reply before");
        if (turn.GoesOn)
        {
            if (!IsUserActive() && !_turns.Reader.TryPeek(out _) && !(turn.IsUnasked && KeepsQuiet))
            {
                await ReplyAsync(_parts.Cast is null ? stop => WriteReplyAsync(clock, stop) : null, (turn.Ended, null, clock), ct, isUnasked: turn.IsUnasked).ConfigureAwait(false);
            }

            return;
        }

        TimeSpan? transcribed = null;
        var text = turn.Text;
        if (turn.Samples is { } samples)
        {
            SetStep(ConversationState.Transcribing);
            text = (await _parts.SpeechToText.TranscribeAsync(samples, _parts.Language, ct).ConfigureAwait(false)).Text;
            transcribed = TimeProvider.System.GetElapsedTime(turn.Ended);
            clock.Mark("writing down");
            text = LeaveOutMadeUp(text, turn.Sound);
            if (IsRefused(text))
            {
                SetStep(ConversationState.Idle);
                return;
            }
        }

        // Directions are for one character: in a scene it would not be clear who is meant.
        if (_parts.Cast is null && !turn.IsNotice && !string.IsNullOrWhiteSpace(text))
        {
            text = turn.Samples is not null && DirectsNext ? OutOfCharacter.Write(text) : text;
            if (OutOfCharacter.TryRead(text, out var wish))
            {
                // After the word alone, the character asks what should be different, and the answer to that is still to come.
                ChangeDirectsNext(wish.Length == 0);
                MessageChanged?.Invoke(new ConversationMessage(++_lastId, ChatRole.User, text, IsComplete: true) { IsAside = true });
                await ReplyAsync(stop => DirectAsync(wish, stop), null, ct, isAside: true).ConfigureAwait(false);
                return;
            }
        }

        if (!turn.IsNotice && !string.IsNullOrWhiteSpace(text))
        {
            var isTold = Happening.TryRead(text, out var what);
            if (isTold && what.Length == 0)
            {
                // Only the word for it: a pause there ends the turn, and the rest is still to come.
                ChangeTellsNext(true);
                SetStep(ConversationState.Idle);
                return;
            }

            if (isTold || (turn.Samples is not null && TellsNext))
            {
                text = Happening.Write(isTold ? what : text);
                ChangeTellsNext(false);
            }
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            await _parts.Memory.AddAsync(new ChatMessage(ChatRole.User, text), ct).ConfigureAwait(false);
            MessageChanged?.Invoke(new ConversationMessage(++_lastId, ChatRole.User, text, IsComplete: true) { Position = _parts.Memory.Messages.Count - 1, IsNotice = turn.IsNotice });
        }

        if (turn.IsNotice)
        {
            bool isEnough;
            lock (_lock)
            {
                isEnough = _unasked >= MostUnasked;
            }

            if (isEnough)
            {
                DetailLog.Write("Reply", "None, because the user has said nothing for a while");
                return;
            }
        }

        // Someone who is still talking gets one answer to everything, once they are done.
        if (_parts.Memory.Messages is not [.., { Role: ChatRole.User }] || IsUserActive() || _turns.Reader.TryPeek(out _))
        {
            DetailLog.Write("Reply", IsUserActive() ? "Not yet, because the user is speaking" : "Nothing to answer now");
            SetStep(ConversationState.Idle);
            return;
        }

        await ReplyAsync(_parts.Cast is null ? stop => WriteReplyAsync(clock, stop) : null, (turn.Ended, transcribed, clock), ct, isUnasked: turn.IsNotice).ConfigureAwait(false);
    }

    /// <summary>Whether the user's words are left out, so nobody answers them; see <see cref="ContentRules"/>.</summary>
    private bool IsRefused(string text)
    {
        var memory = _parts.Memory;
        var isRefused = memory.Rules.Refuses(text, [.. memory.Messages.Select(m => m.Text)]);
        memory.Rules = memory.Rules.After(text);
        if (isRefused)
        {
            DebugLog.Write("Content", "The user's words were left out");
            ContentRefused?.Invoke();
        }

        return isRefused;
    }

    private void ChangeTellsNext(bool tells)
    {
        if (_tellsNext != tells)
        {
            _tellsNext = tells;
            TellsNextChanged?.Invoke(tells);
        }
    }

    private void ChangeDirectsNext(bool directs)
    {
        if (_directsNext != directs)
        {
            _directsNext = directs;
            DirectsNextChanged?.Invoke(directs);
        }
    }

    /// <returns>What the user said; empty when too little of it arrived to tell.</returns>
    private string LeaveOutMadeUp(string text, SoundReview? sound)
    {
        if (sound is null)
        {
            return text;
        }

        DebugLog.Write("Hearing", string.Create(CultureInfo.InvariantCulture, $"{sound.VoiceTime.TotalSeconds:F1} s of voice at {sound.Voice:F0} dB, noise {sound.Noise:F0} dB: {sound.Problem}"));
        var isNoisy = sound.Problem == SoundProblem.Noisy;
        var isMadeUp = TranscriptCleaner.IsOnlyThanks(text) && (isNoisy || sound.VoiceTime < ShortestThanks);
        if (!isNoisy && !isMadeUp)
        {
            return text;
        }

        _poorTurns++;
        var isLost = isMadeUp || text.Length == 0;
        if ((isLost && isNoisy) || _poorTurns == PoorTurnsUntilWarning)
        {
            HardToHear?.Invoke(isLost);
        }

        return isLost ? "" : text;
    }

    private async IAsyncEnumerable<string> DirectAsync(string wish, [EnumeratorCancellation] CancellationToken ct)
    {
        await _parts.Memory.StopTidyingAsync().ConfigureAwait(false);
        var (change, answer) = await OutOfCharacter.AskAsync(_parts.Chat, _parts.Sampler, _parts.Memory.Directed, wish, ct).ConfigureAwait(false);
        if (change.Length > 0)
        {
            await _parts.Memory.DirectAsync(change).ConfigureAwait(false);
            _parts.Memory.Rules = _parts.Memory.Rules.AfterChange(change);
            DirectionsChanged?.Invoke();
        }

        // The question took the conversation's place in the engine, and a new rule changes the start of the prompt.
        // Reading it again while the answer is spoken saves that time at the next reply.
        _parts.Memory.ReadAhead();
        yield return answer;
    }

    /// <summary>An answer when the user spoke last. Otherwise the character speaks first, or goes on by itself.</summary>
    private async IAsyncEnumerable<string> WriteReplyAsync(TurnClock? clock, [EnumeratorCancellation] CancellationToken ct)
    {
        var wish = await FindWishAsync(ct).ConfigureAwait(false);
        _hasActed = wish is not null;
        if (wish is not null)
        {
            ActionChosen?.Invoke(wish);
        }

        var prompt = await (_parts.Memory.Messages switch
        {
            [] => _parts.Memory.BuildOpeningAsync(ct),
            [.., { Role: ChatRole.User }] => _parts.Memory.BuildPromptAsync(ct, wish),
            _ => _parts.Memory.BuildGoingOnAsync(ct),
        }).ConfigureAwait(false);
        clock?.Mark("prompt");
        await foreach (var piece in _parts.Chat.StreamReplyAsync(prompt, KnownNames.Protect(_parts.Sampler, prompt, _parts.Memory.Names), ct).ConfigureAwait(false))
        {
            yield return piece;
        }
    }

    /// <summary>What the user wants the character to do. A slow engine is not asked: the answer would have to wait too long.</summary>
    private async Task<CharacterAction?> FindWishAsync(CancellationToken ct)
    {
        var memory = _parts.Memory;
        if (memory is not { TracksPlace: true, Actions: { Count: > 0 } actions } || memory.Messages is not [.., { Role: ChatRole.User }] said)
        {
            return null;
        }

        await memory.GetReadyAsync(ct).ConfigureAwait(false);
        return await FindActionAsync("The user wants", () => CharacterAction.FindWishAsync(_parts.Chat, _parts.Sampler, memory.Character, _parts.UserName, actions, memory.Surroundings, said, ct)).ConfigureAwait(false);
    }

    /// <summary>Finds out whether the character does something now, by what it said, and tells the game.</summary>
    /// <param name="answer">What the character has written just now.</param>
    private async Task ActAsync(string answer, CancellationToken ct)
    {
        var memory = _parts.Memory;
        if (_hasActed || _parts.Cast is not null || memory.Actions is not { Count: > 0 } actions || memory.Messages is not { Count: > 0 } said || ReplyMood.Remove(answer).Length == 0)
        {
            return;
        }

        if (await FindActionAsync("The character does", () => CharacterAction.ChooseAsync(_parts.Chat, _parts.Sampler, memory.Character, _parts.UserName, actions, memory.Surroundings,
            [.. said, new ChatMessage(ChatRole.Assistant, answer)], ct)).ConfigureAwait(false) is { } action)
        {
            ActionChosen?.Invoke(action);
        }
    }

    /// <summary>A conversation goes on without it. An engine that is really broken says so at the next reply.</summary>
    private static async Task<CharacterAction?> FindActionAsync(string what, Func<Task<CharacterAction?>> ask)
    {
        try
        {
            var started = TimeProvider.System.GetTimestamp();
            var action = await ask().ConfigureAwait(false);
            DetailLog.Write("Game", string.Create(CultureInfo.InvariantCulture, $"{what}: {action?.Id ?? "nothing"}, found out in {TimeProvider.System.GetElapsedTime(started).TotalMilliseconds:F0} ms"));
            return action;
        }
        catch (EngineException e)
        {
            DebugLog.Write("Game", "It was not found out what the character is to do", e.Message);
            return null;
        }
    }

    /// <summary>What everybody whose turn it is in the scene says, one after another.</summary>
    private async IAsyncEnumerable<(Character? Speaker, string Text)> WriteSceneAsync(TurnClock? clock, [EnumeratorCancellation] CancellationToken ct)
    {
        var (prompt, speakers) = await _parts.Memory.BuildSceneTurnAsync(ct).ConfigureAwait(false);
        clock?.Mark("prompt");
        var reader = new SceneReader(_parts.Cast!, speakers, _parts.UserName, MostSentences);
        await foreach (var line in reader.ReadAsync(_parts.Chat.StreamReplyAsync(prompt, KnownNames.Protect(_parts.Sampler, prompt, _parts.Memory.Names), ct), ct).ConfigureAwait(false))
        {
            yield return (line.Speaker, line.Text);
        }
    }

    /// <summary>What the only character says. Asides answer a question about it; only its own words can run away.</summary>
    private async IAsyncEnumerable<(Character? Speaker, string Text)> WriteOwnAsync(
        Func<CancellationToken, IAsyncEnumerable<string>> write, PictureRequest picture, bool isAside, [EnumeratorCancellation] CancellationToken ct)
    {
        var guard = new ReplyGuard(_parts.Memory.Character.Name, _parts.UserName, MostSentences);
        var isPlain = !isAside && _parts.Memory.IsPlainNext;
        IAsyncEnumerable<string> WriteReply()
        {
            var reply = picture.TakeMarkAsync(write(ct), ct);
            return guard.LimitAsync(isPlain ? PlainAnswers.LeaveOutNarrationAsync(reply, ct) : reply, ct);
        }

        await foreach (var piece in (isAside ? write(ct) : WriteReply()).WithCancellation(ct).ConfigureAwait(false))
        {
            yield return (null, piece);
        }
    }

    private int? MostSentences => _parts.Memory.AnswerSentences is { } wanted ? ReplyGuard.Limit(wanted) : null;

    /// <summary>What one character says in a reply. Only a scene has more than one of them.</summary>
    private sealed record ReplyPart(int Id, Participant? By, Character Character, MemberVoice Voice)
    {
        public StringBuilder Written { get; } = new();

        public List<string> Spoken { get; } = [];

        /// <summary>The words on their way to the voice.</summary>
        public Channel<string> Pieces { get; } = Channel.CreateUnbounded<string>();
    }

    /// <summary>What the voices say, one part after another.</summary>
    private async IAsyncEnumerable<SpokenLine> ReadPartsAsync(ChannelReader<ReplyPart> parts, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var said = _parts.Memory.Messages;
        var isRead = _parts.Memory.Character.Narrates || (said.Count > 0 && Happening.IsReaction(said, said.Count - 1));
        var number = 0;
        await foreach (var part in parts.ReadAllAsync(ct).ConfigureAwait(false))
        {
            var manner = _parts.Voice.FollowsManner ? part.Character.Voice?.Manner ?? "" : null;
            await foreach (var line in ReadAloud.LinesAsync(part.Pieces.Reader.ReadAllAsync(CancellationToken.None), part.Voice.VoiceId, isRead ? part.Voice.NarratorId : null, manner,
                _parts.NarratorFollowsMood, _parts.Voice.Sounds, ct).ConfigureAwait(false))
            {
                yield return line with { Part = number, Speed = line.IsNarration ? _parts.Speed : part.Voice.Speed };
            }

            number++;
        }
    }

    /// <summary>Shows and speaks a reply while it is being written.</summary>
    /// <param name="write">What the only character says; null in a scene, where <see cref="SceneTurns"/> says who speaks.</param>
    /// <param name="isUnasked">Nobody wanted it but the character; see <see cref="GoesOnAfter"/>.</param>
    private async Task ReplyAsync(
        Func<CancellationToken, IAsyncEnumerable<string>>? write, (long Ended, TimeSpan? Transcribed, TurnClock Clock)? timing, CancellationToken ct, bool isAside = false, bool isUnasked = false)
    {
        if (_parts.IsOnlyForAdults && !_parts.Memory.Rules.AllowsExplicit)
        {
            SetStep(ConversationState.Idle);
            if (!_hasAskedForUsualModel)
            {
                _hasAskedForUsualModel = true;
                DebugLog.Write("Content", "The uncensored model does not answer any more");
                UsualModelNeeded?.Invoke();
            }

            return;
        }

        using var reply = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var isAnswer = _parts.Memory.Messages is [.., { Role: ChatRole.User }];
        lock (_lock)
        {
            _reply = reply;
            _unasked = isUnasked ? _unasked + 1 : 0;
            if (_userSpeaks || _buttonDown)
            {
                reply.Cancel();
            }
        }

        SetStep(ConversationState.Thinking);
        var parts = new List<ReplyPart>();
        var waiting = Channel.CreateUnbounded<ReplyPart>();
        ReplyPart Begin(Character? speaker)
        {
            var voice = speaker is not null && _parts.MemberVoices.TryGetValue(speaker.Id, out var own) ? own : new MemberVoice(_parts.VoiceId, _parts.Speed, _parts.NarratorId);
            var part = new ReplyPart(++_lastId, speaker is null ? null : new Participant(speaker.Id, speaker.Name), speaker ?? _parts.Memory.Character, voice);
            lock (parts)
            {
                // The one before has said everything.
                parts.LastOrDefault()?.Pieces.Writer.TryComplete();
                parts.Add(part);
            }

            waiting.Writer.TryWrite(part);
            return part;
        }

        TimeSpan? firstWord = null, firstSound = null;
        TimeSpan? Elapsed() => timing is { } t ? TimeProvider.System.GetElapsedTime(t.Ended) : null;
        void Report()
        {
            if (timing is { } t)
            {
                TimingsChanged?.Invoke(new ReplyTimings(t.Transcribed, firstWord, firstSound));
            }
        }

        void OnSentence(SpokenLine line)
        {
            lock (parts)
            {
                // Kept as it was written, so an interrupted reply is remembered with its narration.
                parts[line.Part].Spoken.Add(line.IsNarration ? $"*{line.Text.TrimEnd('.')}.*" : line.Text);
                firstSound ??= Elapsed();
            }

            DetailLog.Write("Speakers", "Playing", line.Text);
            timing?.Clock.Heard();

            SetStep(ConversationState.Speaking);
            Report();
        }

        // In a scene it is not clear yet who begins.
        var current = write is null ? null : Begin(null);
        var speaking = _parts.Speaker.SpeakAsync(_parts.Voice, ReadPartsAsync(waiting.Reader), _parts.Speed, OnSentence, reply.Token);
        var finished = false;
        var picture = new PictureRequest();
        var guard = new ContentGuard(_parts.Memory.Rules, [.. _parts.Memory.Messages.Select(m => m.Text)]);
        try
        {
            var stream = guard.ReadAsync(write is null ? WriteSceneAsync(timing?.Clock, reply.Token) : WriteOwnAsync(write, picture, isAside, reply.Token), reply.Token);
            await foreach (var (speaker, piece) in stream.WithCancellation(reply.Token).ConfigureAwait(false))
            {
                current = current is null || speaker?.Id != current.By?.Id ? Begin(speaker) : current;
                if (firstWord is null)
                {
                    firstWord = Elapsed();
                    timing?.Clock.Mark("first word");
                    Report();
                }

                current.Written.Append(piece);
                MessageChanged?.Invoke(new ConversationMessage(current.Id, ChatRole.Assistant, ReplyMood.Remove(current.Written.ToString(), isWriting: true), IsComplete: false) { IsAside = isAside, By = current.By });
                current.Pieces.Writer.TryWrite(piece);
                if (speaking.IsFaulted)
                {
                    break;
                }
            }

            if (guard.HasRefused)
            {
                await reply.CancelAsync().ConfigureAwait(false);
                reply.Token.ThrowIfCancellationRequested();
            }

            End();

            // The model is done long before the voice is, which is a good time for other work. Not after an aside,
            // which has its own; a summary then would only make the voice wait, and the next reply starts one anyway.
            if (!isAside)
            {
                // First, because that can be seen.
                await ActAsync(string.Concat(parts.Select(p => p.Written)), reply.Token).ConfigureAwait(false);
                _parts.Memory.Tidy();
            }

            await speaking.ConfigureAwait(false);
            finished = true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Interrupted by the user, or left out.
        }
        finally
        {
            lock (_lock)
            {
                _reply = null;
            }

            timing?.Clock.Stop();
            End();
            await reply.CancelAsync().ConfigureAwait(false);
            await ((Task)speaking).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            // Whoever was not interrupted has said everything, also when the one after them was.
            var interrupted = finished ? parts.Count : parts.FindLastIndex(p => p.Spoken.Count > 0);
            for (var i = 0; i < parts.Count; i++)
            {
                if (guard.HasRefused)
                {
                    MessageRemoved?.Invoke(parts[i].Id);
                    continue;
                }

                await FinishAsync(parts[i], i < interrupted ? parts[i].Written.ToString().Trim() : GetSpokenPart(parts[i].Spoken), isAside).ConfigureAwait(false);
            }

            _parts.Memory.Rules = _parts.Memory.Rules.After(guard.Written);
            if (guard.HasRefused)
            {
                DebugLog.Write("Content", "An answer was left out");
                ContentRefused?.Invoke();
            }

            if (finished && !isAside && _parts.Memory.GivesMoods && !_hasWarnedOfMoods)
            {
                // Whoever only does something has no tone of voice.
                foreach (var part in parts.Where(p => Happening.Find(p.Written.ToString()) is null))
                {
                    NoteMood(part.Written.ToString().TrimStart().StartsWith('['));
                }
            }

            // Somebody who is interrupted sends nothing, and nobody asked for what the character says by itself.
            if (finished && picture.IsAccepted && isAnswer && _parts.Memory.SendsPictures)
            {
                PictureOffered?.Invoke(_parts.Memory.Messages);
            }

            if (!finished && !isAside && !ct.IsCancellationRequested)
            {
                // Whoever interrupts often needs the summary just as much.
                _parts.Memory.Tidy();
            }

            if (!isAside && !ct.IsCancellationRequested)
            {
                _parts.Memory.NotePlace();
                if (finished && _parts.Memory is { Actions.Count: > 0, TracksPlace: false })
                {
                    // The question took the conversation's place in an engine that keeps only one of them.
                    _parts.Memory.ReadAhead();
                }
            }

            DetailLog.Write("Reply", finished ? "Said to the end" : "Ended early");
            SetStep(ConversationState.Idle);
        }

        void End()
        {
            lock (parts)
            {
                parts.LastOrDefault()?.Pieces.Writer.TryComplete();
            }

            waiting.Writer.TryComplete();
        }
    }

    /// <summary>Warns once per conversation, which is enough to be heard and not so often that it annoys.</summary>
    private void NoteMood(bool hadMood)
    {
        _moods.Add(hadMood);
        if (ModelAdvice.ForgetsMoods(_moods))
        {
            _hasWarnedOfMoods = true;
            MoodsForgotten?.Invoke();
        }
    }

    /// <summary>The character only remembers what it got to say, like the user does.</summary>
    private static string GetSpokenPart(List<string> spoken) => spoken.Count == 0 ? "" : string.Join(' ', spoken).TrimEnd('.', ',', ' ') + "…";

    private async Task FinishAsync(ReplyPart part, string text, bool isAside)
    {
        if (ReplyMood.Remove(text).Length == 0)
        {
            MessageRemoved?.Invoke(part.Id);
            return;
        }

        // Not cancelled: what was said counts, also when the app is closing.
        int? position = null;
        if (!isAside)
        {
            await _parts.Memory.AddAsync(new ChatMessage(ChatRole.Assistant, text) { By = part.By }, CancellationToken.None).ConfigureAwait(false);
            position = _parts.Memory.Messages.Count - 1;
        }

        MessageChanged?.Invoke(new ConversationMessage(part.Id, ChatRole.Assistant, ReplyMood.Remove(text), IsComplete: true) { IsAside = isAside, Position = position, By = part.By });
    }

    private bool IsUserActive()
    {
        lock (_lock)
        {
            return _userSpeaks || _buttonDown;
        }
    }

    private void SetStep(ConversationState step)
    {
        lock (_lock)
        {
            _step = step;
        }

        ReportState();
    }

    /// <summary>The user's voice counts more than whatever is still going on behind it.</summary>
    private void ReportState()
    {
        ConversationState state;
        lock (_lock)
        {
            state = _userSpeaks || _buttonDown ? ConversationState.Listening : _step;
            if (state == _reported)
            {
                return;
            }

            _reported = state;
            WatchSilence();
        }

        DetailLog.Write("Conversation", state.ToString());
        StateChanged?.Invoke(state);
    }

    private static async IAsyncEnumerable<string> Once(string text)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield return text;
    }

    /// <param name="Ended">When the user finished, as a timestamp.</param>
    private sealed record Turn(float[]? Samples, string? Text, long Ended)
    {
        /// <summary>When the talk button was let go, which is a moment before; null when it was not the button that ended the turn.</summary>
        public long? Released { get; init; }

        /// <summary>How well the microphone heard it; null when it was typed.</summary>
        public SoundReview? Sound { get; init; }

        public bool TakesBack { get; init; }

        /// <summary>The user only listens; see <see cref="GoOn"/>.</summary>
        public bool GoesOn { get; init; }

        /// <summary>The user did not ask for that either; see <see cref="GoesOnAfter"/>.</summary>
        public bool IsUnasked { get; init; }

        /// <summary>The text is something that happened in a game.</summary>
        public bool IsNotice { get; init; }

        /// <summary>The user's message at this position is said again in the words of the turn.</summary>
        public int? EditsFrom { get; init; }
    }
}
