using System.IO;
using Sarunio.Core.Setup;
using Sarunio.Core;
using Sarunio.Core.Audio;
using Sarunio.Core.Characters;
using Sarunio.Core.Content;
using Sarunio.Core.Conversation;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Privacy;
using Sarunio.Core.Recall;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.App.Services;

/// <summary>A conversation that is ready to run, and what the chat screen shows about it.</summary>
public sealed record PreparedConversation(
    ConversationLoop Loop, ConversationMemory Memory, Listener Listener, Character Character, TalkModels Models, AppSettings Settings, string Details)
{
    /// <summary>Everybody who is there, when it is a scene; <see cref="Character"/> then stands for all of them.</summary>
    public Cast? Cast { get; init; }

    /// <summary>Models that do not work well together, explained; empty when all is well.</summary>
    public IReadOnlyList<string> Advice { get; init; } = [];

    /// <summary>The files are protected, and the user has not written down the key that opens them elsewhere.</summary>
    public bool NeedsRecoveryKey { get; init; }

    /// <summary>Where the conversation is stored.</summary>
    public long ConversationId { get; init; }

    /// <summary>Pictures drawn in it before, when it was opened.</summary>
    public IReadOnlyList<SavedPicture> Pictures { get; init; } = [];

    /// <summary>When each message before was said; null where that is not known.</summary>
    public IReadOnlyList<DateTimeOffset?> SaidAt { get; init; } = [];

    /// <summary>Says the replies; it takes a new pronunciation list at once.</summary>
    public Speaker? Speaker { get; init; }
}

/// <param name="Path">Where the picture is, among the character's pictures.</param>
/// <param name="Position">How many messages came before it.</param>
/// <param name="HasPaused">The conversation had to give up its models, so it has to be started again.</param>
public sealed record DrawnScene(string Path, int Position, bool HasPaused);

/// <summary>What a picture in the chat is of.</summary>
public enum PictureSubject
{
    /// <summary>What is happening now, with the user's wishes.</summary>
    Moment,

    /// <summary>Something else, which the chat model thinks up from a few words of the user.</summary>
    Words,

    /// <summary>Something else, which the user describes for the image model themselves.</summary>
    ExactWords,
}

/// <summary>Loads what a conversation needs.</summary>
/// <param name="openMicrophone">Stand-in for tests; null uses the microphone of the settings.</param>
/// <param name="openSpeakers">Stand-in for tests; null uses the speakers of the settings.</param>
public sealed class ConversationService(
    AppServices services, Func<AppSettings, IAudioInput>? openMicrophone = null, Func<AppSettings, EchoGuard, IAudioOutput>? openSpeakers = null)
{
    /// <summary>Characters speak first, in their own words.</summary>
    internal bool CharactersSpeakFirst { get; init; } = true;

    /// <summary>Stand-in for tests: tells how long nobody has said anything.</summary>
    internal TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Conversations in which an age under 18 came up, also in words that were left out and so are nowhere else.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, bool> _withMinor = [];

    /// <summary>From now on a usual chat model answers in this conversation.</summary>
    public void NoteMinor(long conversationId) => _withMinor[conversationId] = true;

    public string ModelsUsedFor => services.ModelsUsedFor;

    public Task<IDisposable> UseModelsAsync(CancellationToken ct) => services.UseModelsAsync("the conversation is ready", ct);

    /// <summary>A chat model that failed is loaded again next time.</summary>
    public async Task ForgetChatModelAsync() => await (await services.GetModelsAsync()).UnloadChatAsync(CancellationToken.None);

    /// <summary>Everyone there is to talk to.</summary>
    public static Task<IReadOnlyList<Character>> ListCharactersAsync(CancellationToken ct) => Task.Run(async () =>
    {
        var store = new CharacterStore(AppFolders.Data);
        var characters = new List<Character>();
        foreach (var id in store.ListIds())
        {
            try
            {
                if (await store.LoadAsync(id, ct) is { } character)
                {
                    characters.Add(character);
                }
            }
            catch (InvalidDataException)
            {
                // The Characters screen says what is wrong with it.
            }
        }

        return (IReadOnlyList<Character>)characters;
    }, ct);

    public static Task ChooseCharacterAsync(string id) => Task.Run(() => AppSettings.UpdateAsync(AppFolders.Data, s => s with { Character = id }));

    public static Task<IReadOnlyList<Scene>> ListScenesAsync(CancellationToken ct) => new ChatHistoryStore(AppFolders.Data).ListScenesAsync(ct);

    /// <summary>Stores a new or changed scene.</summary>
    public static Task SaveSceneAsync(Scene scene) => new ChatHistoryStore(AppFolders.Data).SaveSceneAsync(scene);

    /// <summary>Deletes a scene with everything that was said in it.</summary>
    public static Task DeleteSceneAsync(string id) => new ChatHistoryStore(AppFolders.Data).DeleteSceneAsync(id);

    /// <returns>The scene chosen last; null when it was a character, or the scene is gone.</returns>
    public static Task<Scene?> LoadSceneAsync(CancellationToken ct) => Task.Run(async () =>
    {
        var chosen = (await AppSettings.LoadAsync(AppFolders.Data, ct)).Character;
        return Scene.IsScene(chosen) ? await new ChatHistoryStore(AppFolders.Data).LoadSceneAsync(chosen!, ct) : null;
    }, ct);

    /// <returns>The character chosen last, else the first one, or null when there is none yet.</returns>
    public static Task<Character?> LoadCharacterAsync(CancellationToken ct) => Task.Run(async () =>
    {
        var store = new CharacterStore(AppFolders.Data);
        var ids = store.ListIds();
        var chosen = (await AppSettings.LoadAsync(AppFolders.Data, ct)).Character;
        var id = ids.Contains(chosen) ? chosen : ids.FirstOrDefault();
        return id is null ? null : await store.LoadAsync(id, ct);
    }, ct);

    public static Task<AppSettings> LoadSettingsAsync(CancellationToken ct) => Task.Run(() => AppSettings.LoadAsync(AppFolders.Data, ct), ct);

    /// <summary>Notices what has changed on this PC, and lets Setup's own choice follow. Talking must not fail because of it.</summary>
    public Task<SetupReview> ReviewSetupAsync(CancellationToken ct) => Task.Run(async () =>
    {
        try
        {
            var library = await ModelLibrary.LoadAsync(AppFolders.Data, await services.GetBackendsAsync(), ct);
            return await (await services.GetSetupKeeperAsync(ct)).ReviewAsync(library, ct);
        }
        catch (Exception e) when (AppServices.IsExpected(e))
        {
            DebugLog.Write("Setup", "Could not look for changes", e.Message);
            return SetupReview.Nothing;
        }
    }, ct);

    /// <summary>The models the character would talk with now, after all changes to the library and the profiles.</summary>
    /// <param name="cast">Everybody in the scene; null for one character.</param>
    public Task<TalkModels> ChooseModelsAsync(Character character, Cast? cast, SetupReview review, CancellationToken ct) => Task.Run(async () =>
    {
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await services.GetBackendsAsync(), ct);
        var profiles = await Profiles.LoadAsync(AppFolders.Data, ct);
        return cast is null ? TalkModels.Choose(character, library, profiles, review.Fits) : TalkModels.Choose(cast, library, profiles, review.Fits);
    }, ct);

    /// <summary>The character forgets the conversation and starts with the greeting again.</summary>
    public static Task StartOverAsync(string characterId, CancellationToken ct) => new ChatHistoryStore(AppFolders.Data).StartNewAsync(characterId, ct);

    /// <summary>The conversation a character or a scene goes on with, only to look at it; null when nothing was said yet.</summary>
    public static Task<SavedConversation?> FindConversationAsync(string characterId, CancellationToken ct) =>
        Task.Run(() => new ChatHistoryStore(AppFolders.Data).FindAsync(characterId, ct), ct);

    public static Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(string characterId, CancellationToken ct) =>
        new ChatHistoryStore(AppFolders.Data).ListAsync(characterId, ct);

    public static Task ReopenAsync(string characterId, long conversationId, CancellationToken ct) =>
        new ChatHistoryStore(AppFolders.Data).ReopenAsync(characterId, conversationId, ct);

    public static Task DeleteConversationAsync(string characterId, long conversationId, CancellationToken ct) =>
        new ChatHistoryStore(AppFolders.Data).DeleteAsync(characterId, conversationId, ct);

    /// <summary>Changes a character from the chat. Reads it again first, because it may have been edited meanwhile.</summary>
    public static Task<Character> ChangeAsync(Character character, Func<Character, Character> change) => Task.Run(async () =>
    {
        var store = new CharacterStore(AppFolders.Data);
        var changed = change(await store.LoadAsync(character.Id) ?? character);
        await store.SaveAsync(changed);
        return changed;
    });

    public static Task DeleteAllConversationsAsync(CancellationToken ct) => new ChatHistoryStore(AppFolders.Data).DeleteAllAsync(ct);

    /// <summary>
    /// Draws the newest moment of a conversation, or something else: the chat model describes it, and the image model draws
    /// it next to the talk models when the GPU has room for all of them. Otherwise the conversation pauses while it draws.
    /// </summary>
    /// <param name="wishes">What the user wants in the picture; may be empty for a moment.</param>
    /// <param name="keepsFace">Start from the portrait, so the character looks the same; see <see cref="FaceKeeping"/>.</param>
    /// <param name="isNoticed">The character knows from now on that the user took this picture; see <see cref="PromptBuilder.PictureTaken"/>. Only for a moment: of anything else it learns when it is shown.</param>
    /// <param name="offered">The conversation up to where the character agreed to send this picture; null when the user draws it.</param>
    /// <param name="pause">Stops the conversation, so its models can make room.</param>
    /// <param name="status">Says in a few words what happens.</param>
    /// <param name="progress">How far the drawing is, from 0 to 1.</param>
    public async Task<DrawnScene> DrawSceneAsync(PreparedConversation conversation, PictureSubject subject, string wishes, bool keepsFace, bool isNoticed, IReadOnlyList<ChatMessage>? offered,
        Func<Task> pause, IProgress<string> status, IProgress<double> progress, CancellationToken ct)
    {
        var library = await Task.Run(async () => await ModelLibrary.LoadAsync(AppFolders.Data, await services.GetBackendsAsync(), ct), ct);
        var image = await Task.Run(async () => TalkModels.ChooseImage(library, await Profiles.LoadAsync(AppFolders.Data, ct)), ct);
        using var use = await services.UseModelsAsync("the picture is drawn", ct);
        var models = await services.GetModelsAsync();
        var memory = conversation.Memory;
        var character = memory.Directed;

        status.Report(offered is not null ? $"{character.Name} is getting a picture for you…" : subject == PictureSubject.Moment ? "Describing what is happening…" : "Thinking of the picture…");
        var scene = subject == PictureSubject.ExactWords ? await Task.Run(() => ScenePrompter.UseWords(wishes), ct) : await Task.Run(async () =>
        {
            var chat = await models.LoadChatAsync(conversation.Models.Chat, ct);
            if (subject == PictureSubject.Words)
            {
                return await ScenePrompter.WriteFromWordsAsync(chat.Engine, chat.Entry.Sampler ?? new SamplerSettings(), character, conversation.Settings.UserName, character.PortraitPrompt, wishes, ct,
                    conversation.Settings.AboutUser);
            }

            var (sampler, size, messages) = (chat.Entry.Sampler ?? new SamplerSettings(), chat.Fit.ContextSize ?? FitEstimator.DefaultContextSize, offered ?? memory.Messages);
            var look = await ScenePrompter.FindLookAsync(chat.Engine, sampler, character, conversation.Settings.UserName, character.PortraitPrompt, memory.Notes, messages, memory.Look, size, ct);
            DebugLog.Write("Picture", $"What {character.Name} looks like now", string.Join("; ", new[] { look.Person, look.Clothes, look.Marks }.Where(p => p.Length > 0)));
            await memory.KeepLookAsync(look);
            return await ScenePrompter.WriteAsync(chat.Engine, sampler, character, conversation.Settings.UserName, look, memory.Notes, messages, wishes, size, ct, conversation.Settings.AboutUser,
                isSent: offered is not null);
        }, ct);
        DebugLog.Write("Picture", "Scene described", scene.Prompt);

        status.Report("Getting ready to draw…");
        var settings = await LoadSettingsAsync(ct);
        var hasPaused = false;
        if (await Task.Run(() => models.TryLoadImageBesideAsync(image, settings.ImageQuality == ImageQuality.Best, ct), ct) is not { } loaded)
        {
            // The talk models and the image model do not fit together. The conversation goes on afterwards.
            hasPaused = true;
            await pause();
            loaded = await Task.Run(() => models.LoadImageAsync(image, ct), ct);
        }

        var portrait = await Task.Run(() => FaceKeeping.LoadPortrait(new CharacterStore(AppFolders.Data).FindPortrait(character.Id)), ct);
        var (request, note) = FaceKeeping.Apply(settings.ToImageRequest(scene.Prompt, ScenePrompter.NegativePrompt, image.Image, isScene: true), loaded.Engine.FaceWays, portrait, keepsFace && scene.HasCharacter,
            scene.IsCloseUp);
        DebugLog.Write("Picture", $"Drawing {FaceKeeping.Describe(request.FaceWay)}", note ?? "");
        status.Report((hasPaused ? "Drawing… The conversation goes on when it is done." : loaded.UsesGpuMemory ? "Drawing…" : "Drawing slowly, because GPU memory is short…")
            + (note is null ? "" : $" {note}"));
        var png = await Task.Run(() => loaded.Engine.GeneratePngAsync(request, progress, ct), ct);

        // Saved even when the user cancels now: drawing took long.
        var position = memory.Messages.Count;
        var path = await new CharacterStore(AppFolders.Data).AddPictureAsync(character.Id, png, CancellationToken.None);
        var isOther = subject != PictureSubject.Moment;
        var picture = new SavedPicture(position, System.IO.Path.GetFileName(path), isNoticed || isOther || offered is not null ? scene.Shows : null,
            // Unless the answer was taken back meanwhile.
            SentWith: offered?.Count <= position ? offered.Count - 1 : null, IsOther: isOther);
        await new ChatHistoryStore(AppFolders.Data).AddPictureAsync(conversation.ConversationId, picture, CancellationToken.None);
        memory.AddPicture(picture);
        return new DrawnScene(path, position, hasPaused);
    }

    /// <summary>
    /// Makes sure that the user asked for the picture a character is about to send; see <see cref="PictureRequest"/>.
    /// </summary>
    /// <param name="messages">The conversation up to the character's answer.</param>
    public Task<bool> IsPictureAskedForAsync(PreparedConversation conversation, IReadOnlyList<ChatMessage> messages, CancellationToken ct) => Task.Run(async () =>
    {
        using var use = await services.UseModelsAsync("the character has answered", ct);
        var chat = await (await services.GetModelsAsync()).LoadChatAsync(conversation.Models.Chat, ct);
        var memory = conversation.Memory;
        var isAsked = await PictureRequest.IsAskedForAsync(chat.Engine, chat.Entry.Sampler ?? new SamplerSettings(), memory.Character.Name, conversation.Settings.UserName, messages, ct);
        if (!isAsked)
        {
            DebugLog.Write("Picture", "Not sent, because it was not asked for");

            // The question took the conversation's place in the engine.
            memory.ReadAhead();
        }

        return isAsked;
    }, ct);

    /// <summary>The user has allowed explicit talk, and it is not possible here all the same.</summary>
    /// <param name="atFirst">The rules before anything was said.</param>
    private static string DescribeLimit(ContentRules atFirst, string language, string names) =>
        !ContentRules.Knows(language) ? $"Explicit talk stays off in {Languages.NameOf(language)}, because Sarunio cannot keep its limits there."
        : atFirst.AllowsExplicit ? "Explicit talk is off in this conversation, because an age under 18 has come up in it. If nobody who takes part was meant, start a new conversation."
        : $"Explicit talk stays off with {names}, because it is not clear that everybody is 18 or older. If they are, write their age into “Who they are” on the Characters screen, and leave out children who take no part.";

    /// <summary>A note when the three models were not checked together; nothing when they were.</summary>
    private static async Task<IReadOnlyList<string>> DescribeUnverifiedAsync(TalkModels choice, CancellationToken ct)
    {
        var verified = await VerifiedSets.LoadAsync(AppFolders.Starter, ct);
        return verified.Find(choice.Chat, choice.SpeechToText, choice.Voice) switch
        {
            { Passed: true } => [],
            { } failed => [$"These models were checked together and did not pass: {failed.Problems}. A smaller chat model or another voice works better; the verified combinations are on the Models screen, under Profiles."],
            null => [$"These models are unverified together: {choice.Chat.Id}, {choice.SpeechToText.Id} and {choice.Voice.Id}. They may work well; the verified combinations are on the Models screen, under Profiles."],
        };
    }

    /// <summary>
    /// Loads the model for remembering by meaning, when there is one and the character has something to recall. Talking
    /// works without it, so a failure is only written to the debug log.
    /// </summary>
    private static async Task<LoadedEmbeddingModel?> LoadEmbeddingAsync(ModelManager models, TalkModels choice, Character character, IProgress<string> progress,
        CancellationToken ct)
    {
        if (choice.Embedding is not { } entry || (!character.RemembersUser && !character.Lore.Any(l => l.Keys.Count > 0)))
        {
            return null;
        }

        progress.Report($"Helping {character.Name} remember…");
        try
        {
            return await models.LoadEmbeddingAsync(entry, ct);
        }
        catch (Exception e) when (e is ModelLibraryException or EngineException or InvalidDataException or IOException)
        {
            DebugLog.Write("Memory", $"Remembering by meaning is off: {entry.Id} could not be loaded", e.Message);
            return null;
        }
    }

    /// <summary>Goes on with the conversation the character had last, or the one the user went back to.</summary>
    /// <param name="cast">Everybody in the scene; null for one character.</param>
    /// <param name="lastMessageId">Highest message id the screen has used for this conversation.</param>
    /// <param name="review">When it has news, that says enough about the models.</param>
    /// <param name="progress">Says in a few words what is being loaded.</param>
    public Task<PreparedConversation> PrepareAsync(Character character, Cast? cast, TalkModels choice, SetupReview review, int lastMessageId,
        AppSettings settings, IProgress<string> progress, CancellationToken ct) => Task.Run(async () =>
    {
        var store = new ChatHistoryStore(AppFolders.Data);
        var characters = new CharacterStore(AppFolders.Data);
        var saved = cast is null ? await store.OpenAsync(character.Id, ct) : await store.OpenSceneAsync(cast, ct);
        var models = await services.GetModelsAsync();
        var language = settings.Language ?? choice.SpeechToText.Settings.Language ?? "en";
        var members = cast?.Members ?? [character with { Changes = [.. character.Changes, .. saved.Directions] }];
        ContentRules SinceThen(ContentRules rules) => _withMinor.ContainsKey(saved.Id) ? new ContentRules { HasMinor = true } : rules.After([.. saved.Messages.Select(m => m.Text), saved.Notes.ToString()]);
        async Task<TalkModels> WithUsualChatAsync() => !UncensoredModels.Is(choice.Chat) ? choice : choice.WithUsualChat(await ModelLibrary.LoadAsync(AppFolders.Data, await services.GetBackendsAsync(), ct), await Profiles.LoadAsync(AppFolders.Data, ct));
        var atFirst = ContentRules.FindAtOnce(members, settings.UserName, settings.AllowsUncensored, language);
        if (!SinceThen(atFirst ?? new ContentRules { AllowsExplicit = true }).AllowsExplicit)
        {
            choice = await WithUsualChatAsync();
        }

        // A loaded image model may stay: the talk models make it leave when they do not fit next to it.
        await models.UnloadExceptAsync(
            [choice.SpeechToText, choice.Chat, choice.Voice, .. models.LoadedImage is { } image ? [image] : Array.Empty<ModelEntry>(), .. choice.Embedding is { } e ? [e] : Array.Empty<ModelEntry>()],
            ct);

        progress.Report("Getting ready to listen…");
        var detector = await models.LoadDetectorAsync(ct);
        var speech = await models.LoadSpeechToTextAsync(choice.SpeechToText, ct);
        var ending = settings.WaitsWhileThinking ? await models.LoadTurnEndDetectorAsync(language, ct) : null;
        progress.Report(cast is null ? $"Finding {character.Name}'s voice…" : "Finding a voice for everyone…");
        var voice = await models.LoadVoiceAsync(choice.Voice, ct);

        // Last, because only the chat model can be split to fit into the memory that is left.
        progress.Report($"Waking up {character.Name}…");
        var chat = await models.LoadChatAsync(choice.Chat, ct);
        atFirst ??= await ContentRules.FindAsync(members, settings.UserName, [settings.AboutUser, .. saved.Memory, .. saved.Pinned], settings.AllowsUncensored, language, chat.Engine, chat.Entry.Sampler ?? new SamplerSettings(), ct);
        var rules = SinceThen(atFirst);
        if (!rules.AllowsExplicit)
        {
            choice = await WithUsualChatAsync();
            chat = await models.LoadChatAsync(choice.Chat, ct);
        }

        // In a scene nothing is remembered by meaning: it would be clear to all of them what only one knows.
        var embedding = cast is null ? await LoadEmbeddingAsync(models, choice, character, progress, ct) : null;
        var sampler = chat.Entry.Sampler ?? new SamplerSettings();
        var memory = new ConversationMemory(character, settings.UserName, chat.Engine, sampler,
            chat.Fit.ContextSize ?? FitEstimator.DefaultContextSize, chat.ThinkingTokens, saved, store, cast)
        {
            GivesMoods = voice.Engine.FollowsManner,
            AnswerSentences = settings.AnswerSentences,
            Language = language,
            AboutUser = settings.AboutUser,
            SendsPictures = cast is null && settings.CharactersSendPictures && choice.CanDraw && ModelAdvice.KnowsWhenToSendPictures(chat),
            TracksPlace = chat.CanAskBetweenTurns,
            HasPicture = file => characters.FindPicture(character.Id, file) is not null,
            Recall = embedding?.CreateIndex(character, settings.UserName, saved.Id, store),
            Rules = rules,
        };
        await memory.CheckDescriptionAsync(ct);
        var voices = cast is null ? null : await Task.Run(() => CastVoices.Prepare(cast, choice.Voice, voice.Engine, characters.FolderOf, language, member => NarratorVoice.Of(settings, member)), ct);
        var voiceId = voices is null ? await Task.Run(() => OwnVoice.Prepare(character, voice.Engine, characters.FolderOf(character.Id), language), ct) : voices.ByMember[cast!.Members[0].Id].VoiceId;
        var echo = new EchoGuard();
        var listener = new Listener(openMicrophone?.Invoke(settings) ?? new MicCapture(settings.Microphone), detector, settings.ToListeningSettings(), echo, ending);
        var speaker = new Speaker(openSpeakers?.Invoke(settings, echo) ?? new AudioPlayer { Echo = echo, Volume = settings.Volume, Device = settings.Speaker })
        {
            Speakable = Speakable.For(character.Pronunciations, settings.Pronunciations),
        };
        var loop = new ConversationLoop(new ConversationParts
        {
            Character = character,
            Cast = cast,
            MemberVoices = voices?.ByMember ?? new Dictionary<string, MemberVoice>(),
            UserName = settings.UserName,
            Listener = listener,
            SpeechToText = speech.Engine,
            Language = language,
            Chat = chat.Engine,
            Sampler = sampler,
            IsOnlyForAdults = UncensoredModels.Is(choice.Chat),
            Voice = voice.Engine,
            VoiceId = voiceId,
            NarratorId = voices is null ? NarratorVoice.Of(settings, character).FindId(voiceId, voice.Engine.Voices, language) : voices.ByMember[cast!.Members[0].Id].NarratorId,
            NarratorFollowsMood = settings.NarratorFollowsMood,
            Speed = character.Voice?.Speed ?? 1,
            Memory = memory,
            OpensItself = CharactersSpeakFirst,
            LastMessageId = Math.Max(lastMessageId, saved.Messages.Count),
            Speaker = speaker,
            Time = Time,
        })
        {
            GoesOnAfter = settings.GoesOnAfter,
        };
        return new PreparedConversation(loop, memory, listener, character, choice, settings,
            $"{chat.Entry.Id} · {speech.Entry.Id} · {voice.Entry.Id}" + (embedding is null ? "" : $" · {embedding.Entry.Id}")
            + (chat.ReducedFrom is null ? "" : $" · context reduced to {chat.Fit.ContextSize:N0} to fit into memory"))
        {
            Cast = cast,
            ConversationId = saved.Id,
            Pictures = saved.Pictures,
            SaidAt = saved.SaidAt,
            Speaker = speaker,
            NeedsRecoveryKey = Vault.Of(AppFolders.Data).IsOn && !settings.HasSeenRecoveryKey,
            Advice =
            [
                .. AudioDevices.ExplainMissing(settings.Microphone, settings.Speaker),
                .. choice.LeftOut is { } wanted ? [$"{ModelsInUse.ShortNameOf(wanted)} is an uncensored model, so another one answers for now. To use it, read and accept the {UsageTerms.Place}."] : Array.Empty<string>(),
                .. settings.AllowsUncensored && !memory.Rules.AllowsExplicit ? [DescribeLimit(atFirst, language, cast?.Names ?? character.Name) + (choice.StandsInFor is null ? "" : $" {ModelsInUse.ShortNameOf(choice.Chat)} answers here, because uncensored models are only for adults.")] : Array.Empty<string>(),
                .. voices is { SoundAlike.Count: > 0 } alike ? [ModelAdvice.DescribeSameVoices(alike.SoundAlike, settings.ChoosesModels ? voice.Entry.Id : null)] : Array.Empty<string>(),
                .. review.News is null ? ModelAdvice.Check(character.Name, language, voice, chat, settings.ChoosesModels, speech) : [],
                .. review.News is null && !review.IsAutomatic && settings.ChoosesModels ? await DescribeUnverifiedAsync(choice, ct) : [],
            ],
        };
    }, ct);
}
