using System.IO;
using Sarunio.Core;
using Sarunio.Core.Audio;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.App.Services;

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

/// <summary>What the chat screen needs besides the conversation itself.</summary>
/// <inheritdoc cref="ConversationStarter"/>
public sealed class ConversationService(
    AppServices services, Func<AppSettings, IAudioInput>? openMicrophone = null, Func<AppSettings, EchoGuard, IAudioOutput>? openSpeakers = null)
    : ConversationStarter(services, openMicrophone, openSpeakers)
{
    private readonly AppServices _services = services;

    public string ModelsUsedFor => _services.ModelsUsedFor;

    public Task<IDisposable> UseModelsAsync(CancellationToken ct) => _services.UseModelsAsync("the conversation is ready", ct);

    /// <summary>A chat model that failed is loaded again next time.</summary>
    public async Task ForgetChatModelAsync() => await (await _services.GetModelsAsync()).UnloadChatAsync(CancellationToken.None);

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
        var library = await Task.Run(async () => await ModelLibrary.LoadAsync(AppFolders.Data, await _services.GetBackendsAsync(), ct), ct);
        var image = await Task.Run(async () => TalkModels.ChooseImage(library, await Profiles.LoadAsync(AppFolders.Data, ct)), ct);
        using var use = await _services.UseModelsAsync("the picture is drawn", ct);
        var models = await _services.GetModelsAsync();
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
        using var use = await _services.UseModelsAsync("the character has answered", ct);
        var chat = await (await _services.GetModelsAsync()).LoadChatAsync(conversation.Models.Chat, ct);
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
}
