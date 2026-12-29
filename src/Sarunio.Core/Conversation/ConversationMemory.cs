using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sarunio.Core.Characters;
using Sarunio.Core.Content;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Recall;

namespace Sarunio.Core.Conversation;

/// <summary>
/// Everything said in a conversation, and which part of it the chat model gets to see. Old messages are condensed into
/// a summary in the background, long before the model's context is full, so a reply never has to wait for that.
/// </summary>
public sealed class ConversationMemory
{
    /// <summary>Summarise once the prompt takes more of the context than this.</summary>
    private const double SoftLimit = 0.7;

    /// <summary>What chat templates add around a message and around the whole prompt, generously rounded up.</summary>
    private const int TokensPerMessage = 8;
    private const int TokensPerPrompt = 64;

    /// <summary>Background may take this share of the context at most, and this share of what the description leaves free.</summary>
    private const double LoreShare = 0.2;
    private const double LoreShareOfRoom = 0.3;

    /// <summary>The same for the notes about older messages.</summary>
    private const double NotesShare = 0.15;
    private const double NotesShareOfRoom = 0.25;

    /// <summary>The same for what the character remembers from earlier conversations, and the most it may ever take.</summary>
    private const double MemoryShare = 0.1;
    private const double MemoryShareOfRoom = 0.15;
    private const int LargestMemory = 800;

    /// <summary>The same for what the user wants the character never to forget. It has room of its own, so it pushes nothing out.</summary>
    private const double PinnedShare = 0.1;
    private const double PinnedShareOfRoom = 0.15;
    private const int LargestPinned = 800;

    /// <summary>The most that what those who speak next in a scene remember may take together. It is read again before every reply.</summary>
    private const int LargestSceneMemory = 300;

    /// <summary>The same for what is recalled by meaning before each reply; see <see cref="Recall"/>.</summary>
    private const double RecallShare = 0.1;
    private const double RecallShareOfRoom = 0.15;
    private const int LargestRecall = 600;

    /// <summary>The same for pictures the character noticed; see <see cref="LookAtPicturesAsync"/>.</summary>
    private const double PicturesShare = 0.1;
    private const double PicturesShareOfRoom = 0.1;

    /// <summary>The first reply waits this long for the stored vectors to be read. Later replies never wait for them.</summary>
    private static readonly TimeSpan LongestRecallLoad = TimeSpan.FromSeconds(2);

    /// <summary>The first reply waits this long for what was said in the conversation before. The greeting usually hides it.</summary>
    private static readonly TimeSpan LongestCatchUp = TimeSpan.FromSeconds(5);

    /// <summary>A description that takes more than this share of the limit leaves no room for a conversation.</summary>
    private const double LargestDescription = 0.7;

    /// <summary>Three to four in most languages; the lower number is the safe one.</summary>
    private const int CharactersPerToken = 3;

    /// <summary>After so many interrupted summaries in a row, the next reply waits for one. Otherwise a slow PC would never finish any.</summary>
    private const int InterruptionsUntilWaiting = 2;

    /// <summary>After an interrupted summary the engine has to read the whole prompt again, so not at every turn.</summary>
    private const int MessagesUntilRetry = 6;

    /// <summary>What one of the characters knows from other conversations. There is one of them, unless it is a scene.</summary>
    private sealed class Mind(Character character, Knowledge known)
    {
        public Character Character { get; set; } = character;

        public Knowledge Known { get; set; } = character.RemembersUser ? known : Knowledge.None;
    }

    private Character _character;
    private IReadOnlyList<string> _directions;
    private KnownLook? _look;
    private Cast? _cast;
    private readonly string _userName;
    private readonly ILlmEngine _chat;
    private readonly SamplerSettings _sampler;
    private readonly int _contextSize;
    private readonly ChatHistoryStore? _store;
    private readonly long _conversationId;
    private readonly int _hardLimit;
    private readonly int _softLimit;

    private readonly Lock _lock = new();
    private readonly List<ChatMessage> _messages = [];
    private readonly List<SavedPicture> _pictures;
    private readonly ActiveLore _lore;
    private readonly PlaceTracker _places = new();
    private readonly Dictionary<int, int> _tokens = [];
    private (string Text, int Tokens) _instructions = ("", 0);
    private int? _descriptionTokens;
    private IReadOnlyList<CharacterAction> _actions = [];
    private string? _surroundings;
    private int _interruptions;
    private ConversationNotes _notes;
    private int _summarizedCount;
    private int _firstSent;
    private int _retryAt;
    private readonly IReadOnlyList<Mind> _minds;
    private int _catchUpAt;
    private bool _hasWaitedForMemory;
    private readonly TaskCompletionSource _caughtUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? _stopTidying;
    private Task _tidying = Task.CompletedTask;
    private CancellationTokenSource? _stopIndexing;
    private Task _indexing = Task.CompletedTask;

    /// <summary>The voice follows a tone of voice, so the model is asked to start each answer with one.</summary>
    public bool GivesMoods { get; init; }

    /// <summary>The voice can laugh and sigh as well, so the model is told how to write it. Only together with <see cref="GivesMoods"/>.</summary>
    public bool MakesSounds { get; init; }

    /// <summary>The character may send a picture when the user asks for one, because there is an image model to draw it; see <see cref="PictureRequest"/>.</summary>
    public bool SendsPictures { get; init; }

    /// <summary>About how many sentences an answer should have; null leaves it to the character. Longer replies are cut, see <see cref="ReplyGuard"/>.</summary>
    public int? AnswerSentences { get; init; }

    /// <summary>What the user speaks, as a two-letter code; null or "auto" leaves it to the character.</summary>
    public string? Language { get; init; }

    /// <summary>What the user wrote about themselves for every character. Left out for characters that are not to know it.</summary>
    public string AboutUser { get; init; } = "";

    /// <summary>What may be talked about. It becomes stricter when an age comes up; see <see cref="ContentRules.After"/>.</summary>
    public ContentRules Rules { get; set; } = ContentRules.Standard;

    /// <summary>
    /// How long a reply waits for a summary that was interrupted too often. Long enough for most summaries, short
    /// enough that the user does not think the character froze; what does not fit is then left out for now.
    /// </summary>
    internal TimeSpan LongestWait { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Finds earlier conversations, lasting facts and lore about what the user just said, whatever words were used then.
    /// Null without an embedding model: then only the keys of lore count, as before.
    /// </summary>
    public RecallIndex? Recall { get; init; }

    /// <summary>What was recalled for the last reply, best first.</summary>
    public IReadOnlyList<RecallHit> LastRecall { get; private set; } = [];

    /// <summary>
    /// Asks the model after each reply where they are now; see <see cref="NotePlace"/>. In a game, it is asked before each reply what the user
    /// wants the character to do; see <see cref="CharacterAction"/>. Only for an engine that is quick enough
    /// (<see cref="Models.LoadedChatModel.CanAskBetweenTurns"/>): otherwise the next reply would have to wait for it.
    /// </summary>
    public bool TracksPlace { get; init; }

    /// <summary>What the character can do besides talking, in a game. Empty everywhere else. Whoever changes it often makes the engine read the whole prompt again.</summary>
    public IReadOnlyList<CharacterAction> Actions
    {
        get
        {
            lock (_lock)
            {
                return _actions;
            }
        }

        set
        {
            lock (_lock)
            {
                (_actions, _descriptionTokens) = ([.. value], null);
            }
        }
    }

    /// <summary>
    /// What the character sees and does right now, told by a game; null everywhere else. It is part of the next prompt only, and
    /// counts instead of what was said about where they are.
    /// </summary>
    public string? Surroundings
    {
        get
        {
            lock (_lock)
            {
                return _surroundings;
            }
        }

        set
        {
            lock (_lock)
            {
                _surroundings = string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }
    }

    /// <summary>Whether a picture is still there, by its file name: the character does not know of deleted ones. Null when all are.</summary>
    public Func<string, bool>? HasPicture { get; init; }

    /// <summary>Tells how long ago something was said.</summary>
    internal Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.Now;

    /// <param name="contextSize">The context the model was loaded with, which can be smaller than its setting.</param>
    /// <param name="thinkingTokens">See <see cref="Models.ModelSettings.ThinkingTokens"/>.</param>
    /// <param name="saved">What was said before.</param>
    /// <param name="store">Where to save new messages; null keeps them in memory only.</param>
    /// <param name="cast">Everybody in a scene, and then <paramref name="character"/> stands for all of them; see <see cref="Cast.ToCharacter"/>.</param>
    public ConversationMemory(Character character, string userName, ILlmEngine chat, SamplerSettings sampler, int contextSize, int thinkingTokens = 0,
        SavedConversation? saved = null, ChatHistoryStore? store = null, Cast? cast = null)
    {
        _cast = cast;
        _minds = cast is null
            ? [new Mind(character, saved is null ? Knowledge.None : new Knowledge(saved.Memory, saved.Pinned, saved.Relationship))]
            : [.. cast.Members.Select(m => new Mind(m, saved?.Members.GetValueOrDefault(m.Id) ?? Knowledge.None))];
        (_character, _userName, _chat, _sampler, _contextSize, _store) = (character, userName, chat, sampler, contextSize, store);
        _conversationId = saved?.Id ?? 0;
        _notes = saved?.Notes ?? new ConversationNotes();
        _summarizedCount = _firstSent = saved?.SummarizedCount ?? 0;
        _pictures = [.. saved?.Pictures ?? []];
        _directions = saved?.Directions ?? [];
        _look = saved?.Look;
        if (store is null || !character.RemembersUser)
        {
            _caughtUp.SetResult();
        }

        _lore = new ActiveLore(character);
        foreach (var message in saved?.Messages ?? [])
        {
            // Somebody may have got another name since.
            var speaker = message.By is { } by ? cast?.Members.FirstOrDefault(m => m.Id == by.Id) : null;
            _messages.Add(speaker is null ? message : message with { By = new Participant(speaker.Id, speaker.Name) });
            _lore.Add(message.Text);
        }

        _hardLimit = Math.Max(contextSize - sampler.MaxReplyTokens - Math.Max(0, thinkingTokens) - TokensPerPrompt, contextSize / 4);
        _softLimit = Math.Min((int)(contextSize * SoftLimit), _hardLimit);
    }

    /// <summary>For a scene with several characters; see <see cref="BuildSceneTurnAsync"/>.</summary>
    public ConversationMemory(Cast cast, string userName, ILlmEngine chat, SamplerSettings sampler, int contextSize, int thinkingTokens = 0,
        SavedConversation? saved = null, ChatHistoryStore? store = null)
        : this(cast.ToCharacter(), userName, chat, sampler, contextSize, thinkingTokens, saved, store, cast)
    {
    }

    /// <summary>Everything said so far, including what was summarised.</summary>
    public IReadOnlyList<ChatMessage> Messages
    {
        get
        {
            lock (_lock)
            {
                return [.. _messages];
            }
        }
    }

    /// <summary>What happened in the first <see cref="SummarizedCount"/> messages.</summary>
    public ConversationNotes Notes
    {
        get
        {
            lock (_lock)
            {
                return _notes;
            }
        }
    }

    /// <summary>Everybody's names, which may come again and again; see <see cref="KnownNames"/>.</summary>
    public IReadOnlyList<string> Names => [.. _minds.Select(m => m.Character.Name), _userName];

    /// <summary>The next answer is to have no narration; see <see cref="PlainAnswers"/>.</summary>
    public bool IsPlainNext
    {
        get
        {
            lock (_lock)
            {
                return PlainAnswers.IsNext(_character, _messages);
            }
        }
    }

    public int SummarizedCount
    {
        get
        {
            lock (_lock)
            {
                return _summarizedCount;
            }
        }
    }

    /// <summary>Roughly how many tokens the last prompt took.</summary>
    public int PromptTokens { get; private set; }

    /// <exception cref="IOException">The message could not be saved.</exception>
    public async Task AddAsync(ChatMessage message, CancellationToken ct = default)
    {
        int position;
        lock (_lock)
        {
            position = _messages.Count;
            _messages.Add(message);
            _lore.Add(message.Text);
        }

        DetailLog.Write("Memory", $"Message {position + 1} of the conversation, from the {message.Role.ToString().ToLowerInvariant()}", message.Text);
        if (message.Role == ChatRole.Assistant)
        {
            // The user answers it next, and then its vector helps to find what that is about.
            Recall?.Prepare(message.Text);
        }

        if (_store is not null)
        {
            await _store.AddMessageAsync(_conversationId, position, message, ct).ConfigureAwait(false);
            if (_cast is { } cast)
            {
                if (cast.Members.Where(m => !m.RemembersUser).Select(m => m.Id).ToList() is { Count: > 0 } forgetful)
                {
                    await _store.SkipLearningInSceneAsync(_conversationId, forgetful, position + 1, ct).ConfigureAwait(false);
                }
            }
            else if (!_character.RemembersUser)
            {
                await _store.SkipLearningAsync(_conversationId, position + 1, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The user wants the character never to forget something: it knows it from the next reply on, and in every later
    /// conversation. In a scene, that is everybody who remembers the user.
    /// </summary>
    /// <param name="fact">With names, as people read it.</param>
    /// <returns>False when nobody here remembers the user, or there was nothing to remember.</returns>
    /// <exception cref="IOException">It could not be saved.</exception>
    public async Task<bool> PinAsync(string fact, CancellationToken ct = default)
    {
        var isPinned = false;
        foreach (var mind in _minds.Where(m => m.Character.RemembersUser))
        {
            var stored = LastingMemory.ToStored(fact, mind.Character.Name, _userName);
            if (stored.Length == 0)
            {
                return false;
            }

            if (_store is not null)
            {
                await _store.SetPinnedAsync(mind.Character.Id, stored, isPinned: true, ct).ConfigureAwait(false);
            }

            lock (_lock)
            {
                var known = mind.Known;
                mind.Known = known with { Memory = [.. known.Memory.Where(f => f != stored)], Pinned = known.Pinned.Contains(stored) ? known.Pinned : [.. known.Pinned, stored] };
            }

            isPinned = true;
        }

        return isPinned;
    }

    /// <summary>
    /// A picture was drawn. If the character noticed (<see cref="SavedPicture.Shows"/>), it knows of it from its next
    /// reply on, but knows what is in it only once the user has shown it, or when it sent the picture itself. Of a picture
    /// that is not of this moment it knows nothing before.
    /// </summary>
    public void AddPicture(SavedPicture picture)
    {
        lock (_lock)
        {
            _pictures.Add(picture);
        }
    }

    /// <summary>What the character looked like when it was last drawn; null when it was not, or when that was taken back.</summary>
    public KnownLook? Look
    {
        get
        {
            lock (_lock)
            {
                return _look;
            }
        }
    }

    /// <summary>Keeps what the character looks like now for the next picture; see <see cref="ScenePrompter.FindLookAsync"/>.</summary>
    /// <exception cref="IOException">It could not be saved.</exception>
    public async Task KeepLookAsync(KnownLook look)
    {
        lock (_lock)
        {
            // Messages may have been taken back meanwhile, and a picture the character sends is of an earlier moment.
            if (look == _look || look.Count > _messages.Count || (look.Origin == _look?.Origin && look.Count < _look.Count))
            {
                return;
            }

            _look = look;
        }

        if (_store is not null)
        {
            await _store.SaveLookAsync(_conversationId, look).ConfigureAwait(false);
        }
    }

    /// <summary>The file names of pictures that can be shown to the character, because it has not seen them.</summary>
    public IReadOnlyList<string> UnseenPictures
    {
        get
        {
            lock (_lock)
            {
                return [.. _pictures.Where(p => p is { Shows: not null, SeenAt: null, SentWith: null }).Select(p => p.FileName)];
            }
        }
    }

    /// <summary>
    /// The user shows the character a picture. It learns what is in it with the user's next words. Not guessed from what
    /// the user says: small models took "got it, thank you" for showing it, and missed "see?".
    /// </summary>
    /// <exception cref="IOException">It could not be saved.</exception>
    public async Task ShowPictureAsync(string fileName)
    {
        int position;
        lock (_lock)
        {
            var index = _pictures.FindIndex(p => p.FileName == fileName && p is { Shows: not null, SeenAt: null, SentWith: null });
            if (index < 0)
            {
                return;
            }

            position = _messages.Count;
            _pictures[index] = _pictures[index] with { SeenAt = position };
        }

        if (_store is not null)
        {
            await _store.SetPictureSeenAsync(_conversationId, fileName, position).ConfigureAwait(false);
        }
    }

    /// <summary>Forgets the user's last message and everything after it, so it can be said again.</summary>
    /// <returns>What the user had said, or null when there is nothing that can be taken back.</returns>
    /// <exception cref="IOException">The change could not be saved.</exception>
    public async Task<string?> TakeBackAsync() => (await TakeBackFromAsync(null).ConfigureAwait(false))?.Text;

    /// <summary>
    /// Forgets one of the user's messages and everything after it, so it can be said again in other words. Messages
    /// that are already part of the notes cannot be taken back: the notes would still tell what they said.
    /// </summary>
    /// <param name="position">How many messages came before it; null for the user's last message.</param>
    /// <returns>Where it was and what the user had said, or null when it cannot be taken back.</returns>
    /// <exception cref="IOException">The change could not be saved.</exception>
    public async Task<(int Position, string Text)?> TakeBackFromAsync(int? position)
    {
        // The summary counts messages from the start, so it must not be written meanwhile.
        await StopTidyingAsync().ConfigureAwait(false);
        string text;
        int from;
        lock (_lock)
        {
            from = position ?? _messages.FindLastIndex(m => m.Role == ChatRole.User);
            if (from < _summarizedCount || from >= _messages.Count || _messages[from].Role != ChatRole.User)
            {
                return null;
            }

            text = _messages[from].Text;
            _messages.RemoveRange(from, _messages.Count - from);
            _pictures.RemoveAll(p => p.Position > from);
            for (var i = 0; i < _pictures.Count; i++)
            {
                _pictures[i] = _pictures[i].SeenAt >= from ? _pictures[i] with { SeenAt = null } : _pictures[i];
            }

            _firstSent = Math.Min(_firstSent, from);
            _places.Forget(from);
            _look = _look?.Count > from ? null : _look;
            foreach (var index in _tokens.Keys.Where(k => k >= from).ToList())
            {
                _tokens.Remove(index);
            }
        }

        if (_store is not null)
        {
            await _store.DeleteFromAsync(_conversationId, from).ConfigureAwait(false);
        }

        return (from, text);
    }

    public Character Character
    {
        get
        {
            lock (_lock)
            {
                return _character;
            }
        }
    }

    /// <summary>How the user directs the character in this conversation only, oldest first, as it is stored; see <see cref="OutOfCharacter"/>.</summary>
    public IReadOnlyList<string> Directions
    {
        get
        {
            lock (_lock)
            {
                return _directions;
            }
        }
    }

    /// <summary>The character the way it is played now. Not to be stored: <see cref="Directions"/> are among its rules.</summary>
    public Character Directed
    {
        get
        {
            lock (_lock)
            {
                return _directions.Count == 0 ? _character : _character with { Changes = [.. _character.Changes, .. _directions] };
            }
        }
    }

    /// <summary>One more direction, from the next reply on. It counts more than those before.</summary>
    /// <exception cref="IOException">It could not be saved.</exception>
    public Task DirectAsync(string direction) => ChangeDirectionsAsync(before => OutOfCharacter.Add(before, direction, OutOfCharacter.MostDirections));

    /// <summary>The character no longer follows a direction, from the next reply on.</summary>
    /// <exception cref="IOException">It could not be saved.</exception>
    public Task RemoveDirectionAsync(string direction) => ChangeDirectionsAsync(before => [.. before.Where(d => d != direction)]);

    private async Task ChangeDirectionsAsync(Func<IReadOnlyList<string>, IReadOnlyList<string>> change)
    {
        // What it reads ahead would be out of date.
        await StopTidyingAsync().ConfigureAwait(false);
        IReadOnlyList<string> directions;
        lock (_lock)
        {
            (_directions, _descriptionTokens) = (directions = change(_directions), null);
        }

        if (_store is not null)
        {
            await _store.SaveDirectionsAsync(_conversationId, directions).ConfigureAwait(false);
        }
    }

    /// <summary>The same scene with another setting, from the next reply on. Who is in it cannot change that way.</summary>
    public async Task ChangeSceneAsync(Cast cast)
    {
        await StopTidyingAsync().ConfigureAwait(false);
        lock (_lock)
        {
            ForgetPlaceIfNew(cast.ToCharacter());
            (_cast, _character, _descriptionTokens) = (cast, cast.ToCharacter(), null);
        }
    }

    /// <summary>The same character with other rules, from the next reply on.</summary>
    public async Task ChangeCharacterAsync(Character character)
    {
        // It must not be writing notes with the old one.
        await StopTidyingAsync().ConfigureAwait(false);
        lock (_lock)
        {
            ForgetPlaceIfNew(character);
            (_character, _minds[0].Character, _descriptionTokens) = (character, character, null);
        }

        Recall?.ChangeCharacter(character);
    }

    /// <summary>With another scenario, that is where they are.</summary>
    private void ForgetPlaceIfNew(Character character)
    {
        if (character.Scenario != _character.Scenario)
        {
            _places.Clear();
        }
    }

    /// <summary>Says early when the character's description leaves no room for a conversation.</summary>
    /// <exception cref="EngineException">It does not; the message is for the user.</exception>
    public async Task CheckDescriptionAsync(CancellationToken ct)
    {
        var tokens = await CountDescriptionAsync(ct).ConfigureAwait(false);
        var largest = (int)(_hardLimit * LargestDescription);
        if (tokens > largest)
        {
            // About three words in four tokens.
            var (words, fitting) = (tokens * 3 / 4, Math.Max(0, largest * 3 / 4));
            if (_cast is { } cast)
            {
                var problem = $"The descriptions of {cast.Names} are too long together: about {words:N0} words, and {fitting:N0} fit. Shorten them on the Characters screen, or leave somebody out of the scene";
                throw new EngineException($"{problem}, or raise the context size of the chat model on the Models screen.") { IsDescriptionTooLong = true, Plain = problem + "." };
            }

            throw new EngineException($"The description of {_character.Name} is too long for this chat model: about {words:N0} words, and {fitting:N0} fit. "
                + "Shorten it on the Characters screen, or raise the context size of the chat model on the Models screen.")
            {
                IsDescriptionTooLong = true,
                Plain = $"The description of {_character.Name} is too long for this PC: about {words:N0} words, and {fitting:N0} fit. Shorten it on the Characters screen.",
            };
        }
    }

    /// <summary>
    /// The prompt for the next reply, which always leaves room for that reply. Stops a summary that is still being
    /// written, because the user comes first; what does not fit is then left out until the summary is done.
    /// </summary>
    /// <param name="doing">What the user has asked the character to do, and it does already; see <see cref="CharacterAction"/>.</param>
    public async Task<IReadOnlyList<ChatMessage>> BuildPromptAsync(CancellationToken ct, CharacterAction? doing = null)
    {
        await GetReadyAsync(ct).ConfigureAwait(false);
        return await BuildAsync(ct, await RecallAsync(ct).ConfigureAwait(false), doing is null ? null : PromptBuilder.DoesIt(Character, _userName, doing.Text)).ConfigureAwait(false);
    }

    /// <summary>The prompt for a character that goes on by itself, because the user says nothing. Like <see cref="BuildPromptAsync"/> it stops a summary that is being written.</summary>
    public async Task<IReadOnlyList<ChatMessage>> BuildGoingOnAsync(CancellationToken ct)
    {
        await GetReadyAsync(ct).ConfigureAwait(false);
        LastRecall = [];
        return await BuildAsync(ct, turn: PromptBuilder.GoesOn(Character, _userName), standIn: PromptBuilder.Silence(_userName)).ConfigureAwait(false);
    }

    /// <summary>
    /// The prompt for what is said next in a scene, and who says it: an answer when the user spoke last, otherwise they
    /// begin or go on among themselves. Like <see cref="BuildPromptAsync"/> it stops a summary that is being written.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is only one character.</exception>
    public async Task<(IReadOnlyList<ChatMessage> Prompt, IReadOnlyList<Character> Speakers)> BuildSceneTurnAsync(CancellationToken ct)
    {
        await GetReadyAsync(ct).ConfigureAwait(false);
        IReadOnlyList<Character> speakers;
        string known, turn;
        string? standIn;
        lock (_lock)
        {
            speakers = SceneTurns.Choose(_cast ?? throw new InvalidOperationException("This is not a scene."), _messages, Language);
            var isAnswer = _messages is [.., { Role: ChatRole.User }];

            // Pinned facts first: the user chose them. Then the newest of what was learned.
            var room = (int)Math.Min(_contextSize * MemoryShare, LargestSceneMemory) * CharactersPerToken / speakers.Count;
            known = string.Join('\n', speakers.Select(speaker =>
            {
                var knowledge = _minds.First(m => m.Character.Id == speaker.Id).Known;
                var pinned = new ConversationNotes { Facts = knowledge.Pinned }.Shorten(room).Facts;
                var learned = new ConversationNotes { Facts = knowledge.Memory }.Shorten(room - pinned.Sum(f => f.Length + 1)).Facts;
                return PromptBuilder.SceneKnowledge(speaker, _userName, [.. learned, .. pinned], knowledge.Relationship);
            }).Where(k => k.Length > 0));
            turn = PromptBuilder.SceneTurn(speakers, _userName, isAnswer, isReaction: isAnswer && Happening.Find(_messages[^1]) is not null);
            standIn = isAnswer ? null : PromptBuilder.SceneGoesOn(_userName, isOpening: _messages.Count == 0);
        }

        return (await BuildAsync(ct, known.Length == 0 ? null : known, turn, standIn).ConfigureAwait(false), speakers);
    }

    /// <summary>Waits for what the next reply needs, but never for long, and stops the rest. Only for a question that comes before the reply; the prompts do it themselves.</summary>
    internal async Task GetReadyAsync(CancellationToken ct)
    {
        if (!_hasWaitedForMemory)
        {
            _hasWaitedForMemory = true;
            var loading = Recall?.LoadAsync(CancellationToken.None).WaitAsync(LongestRecallLoad, ct) ?? Task.CompletedTask;
            Task remembering = Task.WhenAny(_caughtUp.Task, WaitForTidyingAsync(ct));
            await remembering.WaitAsync(LongestCatchUp, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await loading.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            ct.ThrowIfCancellationRequested();
        }

        if (_interruptions >= InterruptionsUntilWaiting)
        {
            await WaitForTidyingAsync(ct).WaitAsync(LongestWait, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            ct.ThrowIfCancellationRequested();
        }

        await StopTidyingAsync().ConfigureAwait(false);
    }

    /// <summary>The prompt for the first words of a new conversation, which the character speaks.</summary>
    public async Task<IReadOnlyList<ChatMessage>> BuildOpeningAsync(CancellationToken ct)
    {
        var prompt = await BuildPromptAsync(ct).ConfigureAwait(false);
        lock (_lock)
        {
            var known = _minds[0].Known;

            // How close they are can be set for a character that has never met the user. What came out of a conversation has a reason.
            var opening = PromptBuilder.Opening(_character, _userName, known.Memory.Count > 0 || known.Pinned.Count > 0 || known.Relationship.Feeling.Length > 0);
            return [.. prompt, _surroundings is { } around ? opening with { Text = $"{PromptBuilder.SurroundingsNow(_character, _userName, around)}\n\n{opening.Text}" } : opening];
        }
    }

    /// <summary>
    /// Learns from earlier conversations and summarises old messages in the background, if it is time for that. Call it
    /// when the model has nothing else to do.
    /// </summary>
    public void Tidy()
    {
        lock (_lock)
        {
            if (_messages.Count >= _retryAt)
            {
                StartInBackground("learning and summing up, if it is time for that", TidyAsync);
            }

            StartIndexing();
        }
    }

    /// <summary>Makes the vectors that are missing, in the background; see <see cref="Recall"/>. Stopped like tidying.</summary>
    private void StartIndexing()
    {
        if (Recall is not { } recall || !_indexing.IsCompleted)
        {
            return;
        }

        _stopIndexing?.Dispose();
        _stopIndexing = new CancellationTokenSource();
        var ct = _stopIndexing.Token;
        IReadOnlyList<string> facts = [.. _minds[0].Known.Memory, .. _minds[0].Known.Pinned];
        var messages = _messages.ToList();
        _indexing = Task.Run(
            async () =>
            {
                var started = Stopwatch.GetTimestamp();
                try
                {
                    var made = await recall.IndexAsync(messages, facts, ct).ConfigureAwait(false);
                    if (made > 0)
                    {
                        DebugLog.Write("Memory", $"Made {made} vectors for remembering by meaning in {Stopwatch.GetElapsedTime(started).TotalSeconds:F1} s",
                            $"{recall.Count.Ready} texts can be recalled now.");
                    }
                }
                catch (OperationCanceledException)
                {
                    // The user comes first. The rest is made the next time there is nothing else to do.
                }
                catch (Exception e) when (e is EngineException or IOException or InvalidOperationException)
                {
                    DebugLog.Write("Memory", "Vectors for remembering by meaning could not be made", e.Message);
                }
            },
            CancellationToken.None);
    }

    /// <summary>Waits until the vectors that were missing are made. For tests and the Cli.</summary>
    public Task WaitForIndexingAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            return _indexing.WaitAsync(ct);
        }
    }

    /// <summary>
    /// Has the engine read the prompt for the next reply in the background, after something else took its place or its
    /// start changed. Otherwise the next reply waits for that. Call it when the model has nothing else to do.
    /// </summary>
    public void ReadAhead()
    {
        lock (_lock)
        {
            StartInBackground("reading the next prompt ahead", ReadAheadAsync, waits: true);
        }
    }

    /// <summary>
    /// Finds out where they are now, in the background. Call it when the reply is part of the conversation: only then does the
    /// model see that they have arrived. While the voice still speaks it could be interrupted.
    /// </summary>
    public void NotePlace()
    {
        lock (_lock)
        {
            if (TracksPlace && _surroundings is null)
            {
                StartInBackground("finding out where they are now", NotePlaceAsync, waits: true);
            }
        }
    }

    private async Task NotePlaceAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                PlaceTracker.Question? question;
                lock (_lock)
                {
                    question = _places.Next(_messages, _summarizedCount, FindScene(), Everybody, _character.Name, _userName, _contextSize);
                }

                if (question is null)
                {
                    return;
                }

                var place = await PlaceTracker.AskAsync(_chat, _sampler, question, ct).ConfigureAwait(false);
                lock (_lock)
                {
                    _places.Add(question, place);
                }

                DetailLog.Write("Memory", $"Where they are after {question.Count} messages", place);
            }
        }
        catch (Exception e)
        {
            // The next reply does without it, and after that the question is asked about both exchanges.
            DetailLog.Write("Memory", "It was not found out where they are now", e.Message);
        }
    }

    /// <summary>What the instructions call the scene.</summary>
    private string FindScene() => PromptBuilder.FillNames(_notes.FindPlace(_character.Scenario) is { Length: > 0 } place ? place : _character.Scenario, _character, _userName);

    private string Everybody => Cast.Join([.. _cast?.Members.Select(m => m.Name) ?? [_character.Name], _userName]);

    /// <summary>Starts background work unless some is already going on. Stopped like tidying, because the user comes first.</summary>
    /// <param name="waits">Do it after what is going on, instead of not at all.</param>
    private void StartInBackground(string what, Func<CancellationToken, Task> work, bool waits = false)
    {
        var before = _tidying;
        if (before.IsCompleted)
        {
            _stopTidying?.Dispose();
            _stopTidying = new CancellationTokenSource();
        }
        else if (!waits)
        {
            return;
        }

        var ct = _stopTidying!.Token;
        _tidying = Task.Run(
            async () =>
            {
                await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                DetailLog.Write("Memory", $"In the background: {what}");
                var started = Stopwatch.GetTimestamp();
                await work(ct).ConfigureAwait(false);
                DetailLog.Write("Memory", string.Create(CultureInfo.InvariantCulture, $"Background work {(ct.IsCancellationRequested ? "stopped" : "over")} after {Stopwatch.GetElapsedTime(started).TotalSeconds:F1} s"));
            },
            CancellationToken.None);
    }

    /// <summary>Waits until the background work is done.</summary>
    public Task WaitForTidyingAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            return _tidying.WaitAsync(ct);
        }
    }

    /// <summary>Call it before the model is unloaded.</summary>
    public async Task StopTidyingAsync()
    {
        Task tidying, indexing;
        lock (_lock)
        {
            if (!_tidying.IsCompleted)
            {
                DetailLog.Write("Memory", "Stopping the background work, because the user comes first");
                _stopTidying!.Cancel();
            }

            if (!_indexing.IsCompleted)
            {
                _stopIndexing!.Cancel();
            }

            (tidying, indexing) = (_tidying, _indexing);
        }

        await Task.WhenAll(tidying, indexing).ConfigureAwait(false);
    }

    /// <summary>
    /// Finds what the user's latest words are about among earlier conversations, lasting facts that did not fit and lore,
    /// within its share of the context. Lore goes to the other lore; the rest comes back to go before the user's words.
    /// </summary>
    /// <returns>Null when nothing is recalled.</returns>
    private async Task<string?> RecallAsync(CancellationToken ct)
    {
        if (Recall is not { IsLoaded: true } recall)
        {
            LastRecall = [];
            return null;
        }

        string user;
        string? reply;
        IReadOnlyList<string> facts;
        lock (_lock)
        {
            if (_messages.Count == 0 || _messages[^1].Role != ChatRole.User)
            {
                LastRecall = [];
                return null;
            }

            (user, facts) = (Happening.Find(_messages[^1]) ?? _messages[^1].Text, [.. _minds[0].Known.Memory, .. _minds[0].Known.Pinned]);
            reply = _messages.Count > 1 && _messages[^2].Role == ChatRole.Assistant ? _messages[^2].Text : null;
        }

        var look = await LookAsync(ct).ConfigureAwait(false);
        var started = Stopwatch.GetTimestamp();
        IReadOnlyList<RecallHit> hits;
        try
        {
            hits = await recall.FindAsync(user, reply, Math.Max(_firstSent, look.Summarized), facts, look.Memory, look.Lore, Clock(), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is EngineException or InvalidOperationException)
        {
            // Talking goes on without; an engine that is really broken says so in the debug log.
            DebugLog.Write("Memory", "Nothing could be recalled", e.Message);
            LastRecall = [];
            return null;
        }

        var room = (int)Math.Min(Math.Min(_contextSize * RecallShare, LargestRecall), await GetRoomAsync(ct).ConfigureAwait(false) * RecallShareOfRoom) * CharactersPerToken;
        var now = Clock();
        var (lines, used, log) = (new List<string>(), new List<RecallHit>(), new StringBuilder());
        foreach (var hit in hits)
        {
            var line = hit.Kind switch
            {
                RecallKind.Passage => $"- {RecallIndex.DescribeAge(hit.SaidAt, now)}: {hit.Text.Replace('\n', ' ')}",
                _ => $"- {hit.Text}",
            };
            var fits = hit.Kind == RecallKind.Lore || line.Length + 1 <= room;
            log.Append(CultureInfo.InvariantCulture, $"{hit.Score:F2} {hit.Kind.ToString().ToLowerInvariant()}, {hit.Origin}{(hit.SaidAt is null ? "" : ", " + RecallIndex.DescribeAge(hit.SaidAt, now))}{(fits ? "" : " (left out: no room)")}\n   {hit.Text.Replace("\n", "\n   ", StringComparison.Ordinal)}\n");
            if (!fits)
            {
                continue;
            }

            used.Add(hit);
            if (hit.Kind == RecallKind.Lore)
            {
                lock (_lock)
                {
                    _lore.Mention(hit.Text);
                }
            }
            else
            {
                lines.Add(line);
                room -= line.Length + 1;
            }
        }

        LastRecall = used;
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        DebugLog.Write("Memory", hits.Count == 0
            ? string.Create(CultureInfo.InvariantCulture, $"Nothing recalled in {elapsed:F0} ms: nothing came close enough (at least {recall.LastThreshold:F2})")
            : string.Create(CultureInfo.InvariantCulture, $"Recalled {used.Count} by meaning in {elapsed:F0} ms (needed {recall.LastThreshold:F2})"), log.ToString());

        return lines.Count == 0 ? null
            : "(Something you remember that may matter now. Bring it up only if it fits, in your own words, and never say that you were reminded:\n"
                + string.Join('\n', lines) + ")";
    }

    /// <param name="recall">What was recalled for the user's latest words, or null.</param>
    /// <param name="turn">In a scene, who speaks next; for one character, that it goes on by itself.</param>
    /// <param name="standIn">Takes the place of the user's words when there are none.</param>
    private async Task<IReadOnlyList<ChatMessage>> BuildAsync(CancellationToken ct, string? recall = null, string? turn = null, string? standIn = null)
    {
        var (messages, summarized, instructions, _, _) = await LookAsync(ct).ConfigureAwait(false);
        var first = Math.Max(_firstSent, summarized);
        if (turn is null && Actions.Count > 0 && messages is [.., { Role: ChatRole.User } said] && Happening.Find(said) is null)
        {
            turn = PromptBuilder.MayDo(Character, _userName);
        }

        if (turn is null && messages.Count > 0 && Happening.Find(messages[^1]) is not null)
        {
            turn = IsInGame ? PromptBuilder.ReactionInWords(Character) : PromptBuilder.Reaction(Character);
        }
        else if ((standIn is not null || messages is [.., { Role: ChatRole.User }]) && PlainAnswers.IsNext(Character, messages))
        {
            turn = turn is null ? PromptBuilder.PlainAnswer(Character) : $"{turn}\n{PromptBuilder.PlainAnswer(Character)}";
        }

        var size = await CountInstructionsAsync(instructions, ct).ConfigureAwait(false);
        var isTurn = standIn is not null || (messages.Count > 0 && messages[^1].Role == ChatRole.User);
        recall = isTurn ? recall : null;
        string? place = null;
        lock (_lock)
        {
            if (isTurn && _surroundings is { } around)
            {
                place = PromptBuilder.SurroundingsNow(_character, _userName, around);
            }
            else if (isTurn && _places.FindOutside(FindScene(), messages, Everybody) is { } outside)
            {
                place = PromptBuilder.PlaceNow(Everybody, outside);
            }
        }

        if (string.Join('\n', new[] { recall, place, standIn, turn }.OfType<string>()) is { Length: > 0 } notes)
        {
            size += await _chat.CountTokensAsync(notes, ct).ConfigureAwait(false);
        }

        var (pictures, picturesSize) = await LookAtPicturesAsync(ct).ConfigureAwait(false);
        size += picturesSize;
        for (var i = first; i < messages.Count; i++)
        {
            size += await CountAsync(messages, i, ct).ConfigureAwait(false);
        }

        if (size > _hardLimit)
        {
            // In one large step: each change at the start makes the engine read everything again.
            while (first < messages.Count - 1 && (size > _softLimit || messages[first].Role == ChatRole.Assistant))
            {
                size -= await CountAsync(messages, first, ct).ConfigureAwait(false);
                first++;
            }
        }

        (_firstSent, PromptTokens) = (first, size);
        IEnumerable<ChatMessage> recent = RepeatedPassages.LeaveOut(messages, first);
        if (!Character.Narrates)
        {
            // Otherwise the model goes on with it, after the user has turned it off. What it did when something happened stays.
            recent = recent.Select((m, i) => m.Role == ChatRole.Assistant && !Happening.IsReaction(messages, first + i) ? m with { Text = Narration.RemoveFrom(m.Text) } : m);
        }

        if (!GivesMoods)
        {
            // After a switch to a voice without moods, the model would go on writing them.
            recent = recent.Select(m => m.Role == ChatRole.Assistant ? m with { Text = ReplyMood.Remove(m.Text) } : m);
        }

        var sent = recent.Select(m => m with { Text = TextToSend(m) }).ToList();
        foreach (var picture in pictures)
        {
            // Newest first, and each goes before what is there, so they end up in the order they happened.
            if (picture.SentWith is { } answered)
            {
                // The mark was taken out of the answer. A model that does not see it there soon forgets to write it.
                if (SendsPictures && answered >= first && answered - first < sent.Count && sent[answered - first] is { Role: ChatRole.Assistant } answer)
                {
                    sent[answered - first] = answer with { Text = $"{PictureRequest.Mark} {answer.Text}" };
                }

                Tell(PromptBuilder.PictureSent(Character, _userName, picture.Shows!, isEarlier: picture.Position < first), picture.Position);
                continue;
            }

            if (picture is { IsOther: true, SeenAt: { } shown })
            {
                Tell(PromptBuilder.OtherPictureShown(Character, _userName, picture.Shows!, isEarlier: shown < first), shown);
                continue;
            }

            if (picture.SeenAt is { } seen)
            {
                Tell(PromptBuilder.PictureShown(Character, _userName, picture.Shows!, isEarlier: seen < first), seen);
            }

            if (picture.SeenAt is null || picture.Position >= first)
            {
                Tell(PromptBuilder.PictureTaken(Character, _userName, isEarlier: picture.Position < first), picture.Position);
            }
        }

        // Before what the user said next, where it stays. A picture taken after the last reply waits for that.
        void Tell(string note, int position)
        {
            var next = Math.Max(position - first, 0);
            while (next < sent.Count && sent[next].Role != ChatRole.User)
            {
                next++;
            }

            if (next < sent.Count || sent is [.., { Role: ChatRole.User }])
            {
                next = Math.Min(next, sent.Count - 1);
                sent[next] = sent[next] with { Text = $"{note}\n\n{sent[next].Text}" };
            }
        }

        // Last, because the pictures are counted by messages.
        for (var i = sent.Count - 1; i > 0; i--)
        {
            if (FollowsSilence(messages, first + i))
            {
                sent.Insert(i, new ChatMessage(ChatRole.User, PromptBuilder.Silence(_userName)));
            }
        }

        if (standIn is not null)
        {
            sent.Add(new ChatMessage(ChatRole.User, standIn));
        }

        if (turn is not null)
        {
            sent[^1] = sent[^1] with { Text = $"{sent[^1].Text}\n\n{turn}" };
        }

        // Before the user's words, which change at every turn anyway, so what the engine read before stays valid.
        // In the next prompt they come without it, and only the last exchange is read again.
        foreach (var note in new[] { place, recall }.OfType<string>())
        {
            sent[^1] = sent[^1] with { Text = $"{note}\n\n{sent[^1].Text}" };
        }

        return PromptBuilder.Build(instructions, sent, isContinued: first > 0);
    }

    /// <summary>The pictures the character knows of, newest first, as far as they fit. The newest one always counts.</summary>
    private async Task<(IReadOnlyList<SavedPicture> Pictures, int Tokens)> LookAtPicturesAsync(CancellationToken ct)
    {
        List<SavedPicture> noticed;
        lock (_lock)
        {
            noticed = [.. _pictures.Where(p => p.Shows is not null && p is not { IsOther: true, SeenAt: null })];
        }

        var (pictures, tokens) = (new List<SavedPicture>(), 0);
        var room = (int)Math.Min(_contextSize * PicturesShare, await GetRoomAsync(ct).ConfigureAwait(false) * PicturesShareOfRoom) * CharactersPerToken;
        foreach (var picture in noticed.AsEnumerable().Reverse().Where(p => HasPicture?.Invoke(p.FileName) != false))
        {
            var text = picture.SentWith is not null
                ? PictureRequest.Mark + PromptBuilder.PictureSent(Character, _userName, picture.Shows!, isEarlier: false)
                : picture.IsOther ? PromptBuilder.OtherPictureShown(Character, _userName, picture.Shows!, isEarlier: false)
                : PromptBuilder.PictureTaken(Character, _userName, isEarlier: false) + (picture.SeenAt is null ? "" : "\n\n" + PromptBuilder.PictureShown(Character, _userName, picture.Shows!, isEarlier: false));
            room -= text.Length;
            if (pictures.Count > 0 && room < 0)
            {
                break;
            }

            pictures.Add(picture);
            tokens += await _chat.CountTokensAsync(text, ct).ConfigureAwait(false);
        }

        return (pictures, tokens);
    }

    private async Task TidyAsync(CancellationToken ct)
    {
        var isSummarizing = false;
        try
        {
            var hasLearned = await CatchUpAsync(ct).ConfigureAwait(false);
            isSummarizing = true;
            var hasSummarized = false;
            while (await SummarizeNextPartAsync(ct).ConfigureAwait(false))
            {
                hasSummarized = true;
            }

            _interruptions = 0;
            isSummarizing = hasSummarized;
            if (hasLearned || hasSummarized)
            {
                // The start of the prompt is new. Reading it now saves that time at the next reply.
                await ReadPromptAsync(ct).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            DetailLog.Write("Memory", "Learning or summing up was not finished", e.Message);

            // Nothing is lost: the messages are still there, and a later summary takes them in. An engine that is
            // really broken says so at the next reply.
            lock (_lock)
            {
                if (isSummarizing)
                {
                    _interruptions += e is OperationCanceledException ? 1 : 0;
                    _retryAt = _messages.Count + MessagesUntilRetry;
                }
                else
                {
                    _catchUpAt = _messages.Count + MessagesUntilRetry;
                }
            }
        }
    }

    private async Task ReadAheadAsync(CancellationToken ct)
    {
        try
        {
            await ReadPromptAsync(ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Only time was to be saved. An engine that is really broken says so at the next reply.
        }
    }

    /// <summary>Has the engine read the next prompt, so that it can go on from there at the next reply.</summary>
    private async Task ReadPromptAsync(CancellationToken ct)
    {
        var prompt = await BuildAsync(ct).ConfigureAwait(false);
        await foreach (var _ in _chat.StreamReplyAsync(prompt, _sampler with { MaxReplyTokens = 1 }, ct).ConfigureAwait(false))
        {
        }
    }

    /// <summary>
    /// Learns about the user from the character's other conversations. Not from this one: the character still knows it,
    /// and learning while it goes on would make the engine read the whole prompt again and again.
    /// </summary>
    /// <returns>True when the character remembers more than before, or somebody in the scene does.</returns>
    private async Task<bool> CatchUpAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (_store is null || _caughtUp.Task.IsCompleted || _messages.Count < _catchUpAt)
            {
                return false;
            }
        }

        var hasChanged = false;
        foreach (var mind in _minds.Where(m => m.Character.RemembersUser))
        {
            hasChanged |= await CatchUpAsync(mind, _store, ct).ConfigureAwait(false);
        }

        _caughtUp.TrySetResult();
        return hasChanged;
    }

    private async Task<bool> CatchUpAsync(Mind mind, ChatHistoryStore store, CancellationToken ct)
    {
        var (character, hasChanged) = (mind.Character, false);
        while (await store.FindUnlearnedAsync(character.Id, _conversationId, ct).ConfigureAwait(false) is { } conversation)
        {
            var maxTokens = Math.Max(64, await GetMemoryTokensAsync(ct).ConfigureAwait(false));
            var noted = string.Join('\n', conversation.NotedFacts.Concat(conversation.Pinned));
            var room = _contextSize - Summarizer.OverheadTokens - maxTokens - TokensPerPrompt
                - (noted.Length == 0 ? 0 : await _chat.CountTokensAsync(noted, ct).ConfigureAwait(false) + ((conversation.NotedFacts.Count + conversation.Pinned.Count) * TokensPerMessage));
            room = Math.Max(room, _contextSize / 4);
            var part = new List<ChatMessage>();
            foreach (var message in conversation.Messages)
            {
                var size = await _chat.CountTokensAsync(message.Text, ct).ConfigureAwait(false) + TokensPerMessage;
                if (part.Count > 0 && size > room)
                {
                    break;
                }

                part.Add(size <= room ? message : message with { Text = message.Text[..(int)((long)message.Text.Length * room / size)] });
                room -= size;
            }

            var learned = await LastingMemory.LearnAsync(_chat, _sampler, character.Name, _userName,
                conversation.Known, conversation.Felt, conversation.NotedFacts, part, maxTokens, ct, conversation.Pinned).ConfigureAwait(false);
            if (await store.SaveLearnedAsync(character.Id, conversation, conversation.FirstMessage + part.Count, learned, ct).ConfigureAwait(false))
            {
                lock (_lock)
                {
                    hasChanged |= !mind.Known.Memory.SequenceEqual(learned.Facts) || mind.Known.Relationship != learned.Relationship;
                    mind.Known = mind.Known with { Memory = learned.Facts, Relationship = learned.Relationship };
                }
            }
        }

        return hasChanged;
    }

    /// <returns>False when there is nothing left to do.</returns>
    private async Task<bool> SummarizeNextPartAsync(CancellationToken ct)
    {
        var (messages, summarized, instructions, _, _) = await LookAsync(ct).ConfigureAwait(false);
        var fixedSize = await CountInstructionsAsync(instructions, ct).ConfigureAwait(false) + (await LookAtPicturesAsync(ct).ConfigureAwait(false)).Tokens;
        var sizes = new int[messages.Count];
        for (var i = summarized; i < messages.Count; i++)
        {
            sizes[i] = await CountAsync(messages, i, ct).ConfigureAwait(false);
        }

        if (fixedSize + sizes.Sum() <= _softLimit)
        {
            return false;
        }

        // Keeps the newest messages that fill half of the room, so the next summary is far away.
        var room = Math.Max(_softLimit - fixedSize, _softLimit / 4) / 2;
        var end = messages.Count;
        while (end > summarized && (room -= sizes[end - 1]) >= 0)
        {
            end--;
        }

        // The last exchange always stays word for word, and what stays starts with the user's words.
        var exchange = 1 + (_cast?.Members.Count ?? 1);
        end = Math.Min(end, messages.Count - exchange);
        while (end < messages.Count - exchange && messages[end].Role == ChatRole.Assistant)
        {
            end++;
        }

        if (end <= summarized)
        {
            return false;
        }

        // A long conversation can come back with a model that has a smaller context, so this may take several steps.
        var maxTokens = Math.Max(64, await GetNotesTokensAsync(ct).ConfigureAwait(false));
        var largestPart = Math.Max(_contextSize - Summarizer.OverheadTokens - maxTokens - TokensPerPrompt, _contextSize / 4);
        var part = new List<ChatMessage>();
        var partSize = 0;
        for (var i = summarized; i < end && (part.Count == 0 || partSize + sizes[i] <= largestPart); i++)
        {
            partSize += sizes[i];
            part.Add(sizes[i] <= largestPart ? messages[i] : messages[i] with { Text = messages[i].Text[..(int)((long)messages[i].Text.Length * largestPart / sizes[i])] });
        }

        // Also when this is only a step, what stays starts with the user's words.
        while (part.Count > 1 && summarized + part.Count < end && messages[summarized + part.Count].Role == ChatRole.Assistant)
        {
            part.RemoveAt(part.Count - 1);
        }

        var before = Notes;
        if (await Summarizer.UpdateAsync(_chat, _sampler, _character.Name, _userName, before, part, maxTokens, ct, _character.Scenario).ConfigureAwait(false) is not { } notes)
        {
            throw new EngineException("The chat model wrote no summary.") { Plain = "What was said so far could not be summed up." };
        }

        var count = summarized + part.Count;
        lock (_lock)
        {
            (_notes, _summarizedCount) = (notes, count);
        }

        if (_store is not null && !await _store.SaveNotesAsync(_conversationId, before, notes, count, CancellationToken.None).ConfigureAwait(false))
        {
            // The user corrected the notes while these were written, so they are written again from the corrected ones.
            var corrected = await _store.LoadNotesAsync(_conversationId, CancellationToken.None).ConfigureAwait(false) ?? before;
            lock (_lock)
            {
                (_notes, _summarizedCount) = (corrected, summarized);
            }
        }

        return true;
    }

    /// <returns>Also the lore and lasting facts that are in the instructions.</returns>
    private async Task<(IReadOnlyList<ChatMessage> Messages, int Summarized, string Instructions, IReadOnlyList<string> Lore, IReadOnlyList<string> Memory)> LookAsync(
        CancellationToken ct)
    {
        var room = await GetRoomAsync(ct).ConfigureAwait(false);
        var loreTokens = (int)Math.Min(_contextSize * LoreShare, room * LoreShareOfRoom);
        var notesTokens = await GetNotesTokensAsync(ct).ConfigureAwait(false);
        var memoryTokens = await GetMemoryTokensAsync(ct).ConfigureAwait(false);
        var pinnedTokens = (int)Math.Min(Math.Min(_contextSize * PinnedShare, LargestPinned), room * PinnedShareOfRoom);
        lock (_lock)
        {
            var lore = _lore.GetTexts(loreTokens * CharactersPerToken);

            // Notes can be longer than that when they were written for a larger context.
            var notes = _notes.Shorten(notesTokens * CharactersPerToken);

            // What the user pinned comes last, because later points count more.
            var known = _cast is null ? _minds[0].Known : Knowledge.None;
            IReadOnlyList<string> memory =
            [
                .. new ConversationNotes { Facts = known.Memory }.Shorten(memoryTokens * CharactersPerToken).Facts,
                .. new ConversationNotes { Facts = known.Pinned }.Shorten(pinnedTokens * CharactersPerToken).Facts,
            ];
            return ([.. _messages], _summarizedCount, Instruct(lore, notes.ToString(), memory, known.Relationship, _surroundings is null ? notes.FindPlace(_character.Scenario) : null), lore, memory);
        }
    }

    private string Instruct(IReadOnlyList<string> lore, string notes, IReadOnlyList<string>? memory, Relationship? relationship, string? place = null) => _cast is { } cast
        ? PromptBuilder.BuildSceneInstructions(cast, _userName, lore, notes, GivesMoods, AnswerSentences, Language, AboutUser, place, Rules.Instruction, MakesSounds)
        : PromptBuilder.BuildInstructions(Directed, _userName, lore, notes, memory, GivesMoods, AnswerSentences, relationship, Language, AboutUser, SendsPictures, place, Rules.Instruction, _actions, MakesSounds);

    /// <summary>A game shows what the character does.</summary>
    private bool IsInGame => _actions.Count > 0 || _surroundings is not null;

    /// <summary>What the description leaves free, for background, notes and messages together.</summary>
    private async Task<int> GetRoomAsync(CancellationToken ct) => Math.Max(0, _hardLimit - await CountDescriptionAsync(ct).ConfigureAwait(false));

    private async Task<int> GetNotesTokensAsync(CancellationToken ct) =>
        (int)Math.Min(_contextSize * NotesShare, await GetRoomAsync(ct).ConfigureAwait(false) * NotesShareOfRoom);

    private async Task<int> GetMemoryTokensAsync(CancellationToken ct) =>
        (int)Math.Min(Math.Min(_contextSize * MemoryShare, LargestMemory), await GetRoomAsync(ct).ConfigureAwait(false) * MemoryShareOfRoom);

    /// <summary>The part of the prompt that is always there.</summary>
    private async Task<int> CountDescriptionAsync(CancellationToken ct) => _descriptionTokens ??=
        await _chat.CountTokensAsync(Instruct([], "", null, null), ct).ConfigureAwait(false) + TokensPerPrompt;

    private async Task<int> CountInstructionsAsync(string text, CancellationToken ct)
    {
        if (_instructions.Text != text)
        {
            _instructions = (text, await _chat.CountTokensAsync(text, ct).ConfigureAwait(false));
        }

        return _instructions.Tokens + TokensPerPrompt;
    }

    /// <summary>Messages never change, so each is counted once. Replies and background work never count at the same time.</summary>
    private async Task<int> CountAsync(IReadOnlyList<ChatMessage> messages, int index, CancellationToken ct)
    {
        if (!_tokens.TryGetValue(index, out var tokens))
        {
            _tokens[index] = tokens = await _chat.CountTokensAsync(TextToSend(messages[index]), ct).ConfigureAwait(false) + TokensPerMessage
                + (FollowsSilence(messages, index) ? await _chat.CountTokensAsync(PromptBuilder.Silence(_userName), ct).ConfigureAwait(false) + TokensPerMessage : 0);
        }

        return tokens;
    }

    /// <summary>The only character went on by itself there. In a scene, several speak in one turn anyway.</summary>
    private bool FollowsSilence(IReadOnlyList<ChatMessage> messages, int index) =>
        _cast is null && index > 0 && messages[index].Role == ChatRole.Assistant && messages[index - 1].Role == ChatRole.Assistant;

    /// <summary>What the user tells is a note to the character, so that it does not answer as if it had been said.</summary>
    private string TextToSend(ChatMessage message) => Happening.Find(message) is { } what ? PromptBuilder.Happens(what, _userName) : message.Text;
}
