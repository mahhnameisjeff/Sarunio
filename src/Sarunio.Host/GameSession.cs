using System.Text.Json;
using System.Threading.Channels;
using Sarunio.Bridge;
using Sarunio.Core;
using Sarunio.Core.Audio;
using Sarunio.Core.Characters;
using Sarunio.Core.Content;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Privacy;
using Sarunio.Core.Speech;

namespace Sarunio.Host;

/// <summary>The conversations of a game, one after another, from its first message until it goes away. The models are loaded for them and unloaded after them.</summary>
/// <param name="createEngines">Called once, when the game may talk, and so is <paramref name="createStarter"/>.</param>
internal sealed class GameSession(BridgeConnection game, Func<SharedEngines> createEngines, Func<SharedEngines, ConversationStarter> createStarter)
{
    /// <summary>For a game that does not read what it is told.</summary>
    private static readonly TimeSpan LongestGoodbye = TimeSpan.FromSeconds(5);

    /// <summary>What the game still has to be told. Events come from several threads, and none of them may wait for the game.</summary>
    private readonly Channel<HostMessage> _news = Channel.CreateUnbounded<HostMessage>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>From where the player hears whoever speaks.</summary>
    private readonly SoundPlace _place = new();

    /// <summary>Ends when the game is gone, or was told why there is no conversation.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // Not the same: when the conversation is over, the game still has to be told why.
        using var silence = new CancellationTokenSource();
        var sending = SendNewsAsync(stop, silence.Token);
        try
        {
            await TalkAsync(stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The game is gone, or this program ends.
        }
        catch (Exception e) when (e is RefusedException or JsonException || PlainWords.IsExpected(e))
        {
            var message = e is JsonException ? "The game said something that this version of Sarunio does not understand." : PlainWords.Describe(e, choosesModels: true);
            DebugLog.Write("Game", message, e.ToString());
            Tell(new Problem(message));
        }
        catch (Exception e)
        {
            CrashLog.Write(AppFolders.Data, "Talking in a game", e);
            Tell(new Problem($"Something unexpected went wrong ({e.GetType().Name}). Details are in {CrashLog.PathIn(AppFolders.Data)}."));
        }
        finally
        {
            _news.Writer.Complete();
            silence.CancelAfter(LongestGoodbye);
            await sending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void Tell(HostMessage message) => _news.Writer.TryWrite(message);

    private async Task SendNewsAsync(CancellationTokenSource stop, CancellationToken ct)
    {
        try
        {
            await foreach (var message in _news.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            {
                await game.SendAsync(message, ct).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            await stop.CancelAsync().ConfigureAwait(false);
        }
    }

    private async Task TalkAsync(CancellationTokenSource stop)
    {
        var ct = stop.Token;
        if (await game.ReadFromGameAsync(ct).ConfigureAwait(false) is not { } first)
        {
            return;
        }

        if (first is not Start start || start.Version != BridgeConnection.Version)
        {
            throw new RefusedException("This game was made for another version of Sarunio.");
        }

        // From here on somebody always listens to the game, because that is how its end is noticed, also while the models are loaded.
        var visits = Channel.CreateUnbounded<Visit>();
        var reading = ReadWishesAsync(visits.Writer, start, stop);
        try
        {
            using var instance = new SingleInstance(isForGame: true);
            if (!instance.IsFirst)
            {
                throw new RefusedException(instance.IsUsedByGame ? "Another game talks with a character right now. Close it first." : "Sarunio is open. Close it first, because only one of them can use the graphics card.");
            }

            if (Vault.Of(AppFolders.Data).IsLocked)
            {
                throw new RefusedException("The characters are protected, and this PC cannot open them. Open Sarunio once and enter the recovery key.");
            }

            var engines = createEngines();
            await using var _ = engines.ConfigureAwait(false);
            engines.UseGraphicsCard((await AppSettings.LoadAsync(AppFolders.Data, ct).ConfigureAwait(false)).GraphicsCard);
            var starter = createStarter(engines);
            await foreach (var visit in visits.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (!visit.IsOver)
                {
                    await ConverseAsync(starter, visit, ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await reading.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Ends when the player turns to somebody else.</summary>
    private async Task ConverseAsync(ConversationStarter starter, Visit visit, CancellationToken ct)
    {
        // Models are loaded to the end, also when the player turns away meanwhile: most of the time the next character needs the same.
        var conversation = await PrepareAsync(starter, visit.Start, ct).ConfigureAwait(false);
        using var loop = conversation.Loop;
        if (visit.IsOver)
        {
            return;
        }

        Connect(conversation);
        Tell(new Ready(conversation.Character.Name, conversation.Memory.Messages.Count == 0));
        foreach (var advice in conversation.Advice)
        {
            Tell(new Note(advice));
        }

        // What the game has told already counts for the first words.
        var wishes = visit.Wishes.Reader;
        while (wishes.TryPeek(out var early) && early is Abilities or Surroundings or VoicePlace && wishes.TryRead(out early))
        {
            Learn(early, conversation.Memory);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var running = loop.RunAsync(stop.Token);
        var following = FollowAsync(wishes, loop, conversation.Memory, stop.Token);
        try
        {
            await await Task.WhenAny(running, following).ConfigureAwait(false);
        }
        finally
        {
            // What was said is stored before the next conversation, and before the models go.
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(running, following).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Takes over what the game says about its world.</summary>
    /// <exception cref="RefusedException">The game says more than fits.</exception>
    private void Learn(GameMessage message, ConversationMemory memory)
    {
        switch (message)
        {
            case Abilities { Actions: var actions }:
                if (actions is null || actions.Count > Abilities.MostActions || actions.Any(a => string.IsNullOrWhiteSpace(a?.Id) || string.IsNullOrWhiteSpace(a.Text) || a.Text.Length > GameAction.LongestText || a.Id.Length > GameAction.LongestId)
                    || actions.DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase).Count() < actions.Count)
                {
                    throw new RefusedException($"The game says wrongly what the character can do. It may name {Abilities.MostActions} actions, each with an id of its own, of at most {GameAction.LongestId} characters, and a text of at most {GameAction.LongestText}.");
                }

                memory.Actions = [.. actions.Select(a => new CharacterAction(a.Id, a.Text))];
                break;

            case Surroundings { Text: var text }:
                memory.Surroundings = CheckLength(text ?? "", Surroundings.LongestText);
                break;

            case VoicePlace place:
                _place.Move(place.Volume, place.Side);
                break;
        }
    }

    private static string CheckLength(string text, int longest) => text.Length <= longest ? text
        : throw new RefusedException($"The game tells the character too much at once: {text.Length} characters instead of at most {longest}.");

    private async Task FollowAsync(ChannelReader<GameMessage> wishes, ConversationLoop loop, ConversationMemory memory, CancellationToken ct)
    {
        await foreach (var wish in wishes.ReadAllAsync(ct).ConfigureAwait(false))
        {
            switch (wish)
            {
                case PressTalk:
                    loop.StartTalking();
                    break;

                case ReleaseTalk:
                    loop.StopTalking();
                    break;

                case Say { Text: var text } when !string.IsNullOrWhiteSpace(text):
                    loop.Say(text);
                    break;

                case Interrupt:
                    loop.Interrupt();
                    break;

                case Abilities or Surroundings or VoicePlace:
                    Learn(wish, memory);
                    break;

                case Happened { Text: var what } when !string.IsNullOrWhiteSpace(what):
                    loop.Notice(CheckLength(what, Happened.LongestText));
                    break;
            }
        }
    }

    private async Task ReadWishesAsync(ChannelWriter<Visit> visits, Start first, CancellationTokenSource stop)
    {
        var visit = new Visit(first);
        visits.TryWrite(visit);
        try
        {
            while (await game.ReadFromGameAsync(stop.Token).ConfigureAwait(false) is { } wish)
            {
                if (wish is Start next)
                {
                    visit.End();
                    visit = new Visit(next);
                    visits.TryWrite(visit);
                }
                else
                {
                    visit.Wishes.Writer.TryWrite(wish);
                }
            }

            await stop.CancelAsync().ConfigureAwait(false);
        }
        catch (JsonException e)
        {
            visit.Wishes.Writer.Complete(e);
        }
    }

    private async Task<PreparedConversation> PrepareAsync(ConversationStarter starter, Start start, CancellationToken ct)
    {
        // Explicit talk and pictures belong into the app, which can tell the user about their limits.
        // So does advice about single models, for those who choose them.
        var settings = await AppSettings.LoadAsync(AppFolders.Data, ct).ConfigureAwait(false) with { AcceptedTerms = 0, CharactersSendPictures = false, ChoosesModels = false };
        settings = settings with { AnswerLength = start.IsShort ? AnswerLength.Short : settings.AnswerLength };
        DebugLog.IsOn = settings.KeepsDebugLog;
        var character = await FindAsync(start.Character, ct).ConfigureAwait(false);
        var review = await starter.ReviewSetupAsync(ct).ConfigureAwait(false);
        character = review.HasChangedCharacters ? await FindAsync(start.Character, ct).ConfigureAwait(false) : character;
        var models = await starter.ChooseModelsAsync(character, null, review, ct).ConfigureAwait(false);
        var conversation = await starter.PrepareAsync(character, null, models, review, 0, settings, new Progress(text => Tell(new Loading(text))), ct).ConfigureAwait(false);

        // A game has sounds of its own, so only the button says when the player talks.
        conversation.Listener.HandsFree = false;
        return conversation;
    }

    private static async Task<Character> FindAsync(string id, CancellationToken ct)
    {
        var store = new CharacterStore(AppFolders.Data);
        var ids = store.ListIds();
        return (ids.Contains(id) ? await store.LoadAsync(id, ct).ConfigureAwait(false) : null)
            ?? throw new RefusedException($"There is no character \"{id}\" in Sarunio. There are: {string.Join(", ", ids.DefaultIfEmpty("none"))}.");
    }

    private void Connect(PreparedConversation conversation)
    {
        var loop = conversation.Loop;
        loop.StateChanged += state => Tell(new StateChanged((TalkState)state));
        loop.MessageChanged += message =>
        {
            // The game knows what has happened in it.
            if (!message.IsNotice)
            {
                Tell(new Words(message.Id, message.Role == ChatRole.User, message.Text, message.IsComplete));
            }
        };
        loop.ActionChosen += action => Tell(new Act(action.Id));
        loop.MessageRemoved += id => Tell(new WordsRemoved(id));
        loop.ListeningFailed += problem => Tell(new Note($"{problem.Message} Until then you can type."));
        loop.HardToHear += isLost => Tell(new Note(MicrophoneTest.DescribeLoss(isLost)));
        loop.ContentRefused += () => Tell(new Note(ContentRules.Refused));
        conversation.Speaker!.Place = _place;
        conversation.Speaker.Playing += (line, audio) => Tell(new Sentence(ReplyMood.Remove(line.Text), Math.Round(audio.Duration.TotalSeconds, 2), Loudness.Measure(audio), line.Mood, line.IsNarration));
    }

    /// <summary>The player is with one character, until turning to another.</summary>
    private sealed class Visit(Start start)
    {
        private volatile bool _isOver;

        public Start Start => start;

        /// <summary>What the game says meanwhile. Complete when the visit is over.</summary>
        public Channel<GameMessage> Wishes { get; } = Channel.CreateUnbounded<GameMessage>();

        public bool IsOver => _isOver;

        public void End()
        {
            _isOver = true;
            Wishes.Writer.Complete();
        }
    }

    /// <summary>In order, unlike <see cref="Progress{T}"/>.</summary>
    private sealed class Progress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    /// <summary>There can be no conversation. The message is for the player.</summary>
    private sealed class RefusedException(string message) : Exception(message);
}
