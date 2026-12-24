using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sarunio.Core;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using static Sarunio.Cli.Output;

namespace Sarunio.Cli;

/// <summary>
/// The "portrait" command: the chat model describes a character, and an image model draws it. With --scene it draws the
/// newest moment of the character's conversation instead, and with --words something else, as the chat does.
/// </summary>
internal static class PortraitCommand
{
    public static Command Create()
    {
        var character = new Argument<string?>("character") { Description = "Character to draw. Leave out when there is only one.", Arity = ArgumentArity.ZeroOrOne };
        var prompt = new Option<string?>("--prompt") { Description = "What to draw, instead of letting the chat model describe the character." };
        var model = new Option<string?>("--model") { Description = "Id of the image model; see: models list" };
        var steps = new Option<int?>("--steps") { Description = "Drawing steps. Turbo models need 4 to 8." };
        var guidance = new Option<double?>("--guidance") { Description = "How closely to follow the words. Turbo models need 1 to 2." };
        var size = new Option<int?>("--size") { Description = "Width and height in pixels." };
        var seed = new Option<long?>("--seed") { Description = "The same number gives the same picture." };
        var output = new Option<string?>("--out") { Description = "Where to write the PNG. Without it, the picture is kept with the character: a portrait becomes the portrait, a scene joins the conversation." };
        var scene = new Option<bool>("--scene") { Description = "Draw what is happening now in the character's conversation, not a portrait." };
        var wishes = new Option<string?>("--wishes") { Description = "With --scene: what you want in the picture, for example \"at night, close-up\"." };
        var words = new Option<string?>("--words") { Description = "Something else than this moment, in a few plain words, for example \"old photo of you\". The chat model thinks up the rest." };
        var quality = new Option<ImageQuality?>("--quality") { Description = "Fast, Balanced or Best; without it, the one from the settings." };
        var shape = new Option<PictureShape?>("--shape") { Description = "Square, Wide or Tall; without it, square for portraits and the settings' shape for scenes." };
        var sampler = new Option<string?>("--sampler") { Description = "The engine's name of a sampler, such as euler_a or dpm++2m." };
        var schedule = new Option<string?>("--schedule") { Description = "The engine's name of a noise schedule, such as karras or sgm_uniform." };
        var face = new Option<bool?>("--face") { Description = "With --scene: keep the face of the portrait (true), or draw from the words alone (false); without it, as in the settings." };
        var data = Commands.CreateDataOption();
        var portrait = new Command("portrait", "Draw a character, or with --scene the moment of its conversation.")
        {
            character, prompt, model, steps, guidance, size, seed, output, scene, wishes, words, quality, shape, sampler, schedule, face, data,
        };
        portrait.SetSafeAction((result, ct) => RunAsync(Path.GetFullPath(result.GetValue(data)!), result.GetValue(character), result.GetValue(prompt), result.GetValue(model),
            new ImageSettings { Steps = result.GetValue(steps), Guidance = result.GetValue(guidance), Size = result.GetValue(size), Sampler = result.GetValue(sampler), Schedule = result.GetValue(schedule) },
            result.GetValue(seed), result.GetValue(output), result.GetValue(scene) || result.GetValue(words) is not null, result.GetValue(wishes) ?? "", result.GetValue(words), result.GetValue(quality), result.GetValue(shape), result.GetValue(face), ct));
        return portrait;
    }

    private static async Task<int> RunAsync(string dataFolder, string? characterId, string? prompt, string? modelId, ImageSettings wanted, long? seed, string? output,
        bool isScene, string wishes, string? words, ImageQuality? quality, PictureShape? shape, bool? keepsFace, CancellationToken ct)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var store = new CharacterStore(dataFolder);
        var character = await ChatCommand.LoadCharacterAsync(store, characterId, ct);
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(dataFolder, backends, ct);
        var profiles = await Profiles.LoadAsync(dataFolder, ct);
        var entry = Commands.Allow(modelId is null
            ? TalkModels.ChooseImage(library, profiles)
            : library.Find(modelId) ?? throw new ModelLibraryException($"There is no model '{modelId}' in the library. See: models list"));
        await using var models = await Commands.CreateManagerAsync(backends, ct);
        var appSettings = await AppSettings.LoadAsync(dataFolder, ct);
        var history = new ChatHistoryStore(dataFolder);
        // Something else has nothing to do with the conversation, unless the picture is kept in it.
        var conversation = isScene && (words is null || output is null) ? await history.OpenAsync(character.Id, ct) : null;

        // A prompt of the user's own is taken as a whole scene with the character in it, unless it says that it is a close-up.
        var (hasCharacter, isCloseUp) = (true, prompt is not null && ScenePrompter.IsCloseUp(prompt));
        string? shows = null;
        if (string.IsNullOrWhiteSpace(prompt))
        {
            var chat = await models.LoadChatAsync(Commands.Allow(TalkModels.ChooseChat(library, profiles)), ct);
            var sampling = chat.Entry.Sampler ?? new SamplerSettings();
            if (!string.IsNullOrWhiteSpace(words))
            {
                var described = await ScenePrompter.WriteFromWordsAsync(chat.Engine, sampling, character, appSettings.UserName, character.PortraitPrompt, words, ct, appSettings.AboutUser);
                (prompt, isCloseUp, hasCharacter, shows) = (described.Prompt, described.IsCloseUp, described.HasCharacter, described.Shows);
            }
            else if (conversation is null)
            {
                prompt = await PortraitPrompter.WriteAsync(chat.Engine, sampling, character, ct);
            }
            else
            {
                var size = chat.Fit.ContextSize ?? FitEstimator.DefaultContextSize;
                var look = await ScenePrompter.FindLookAsync(chat.Engine, sampling, character, appSettings.UserName, character.PortraitPrompt, conversation.Notes, conversation.Messages, conversation.Look, size, ct);
                await history.SaveLookAsync(conversation.Id, look, ct);
                var described = await ScenePrompter.WriteAsync(chat.Engine, sampling, character, appSettings.UserName, look, conversation.Notes, conversation.Messages, wishes, size, ct, appSettings.AboutUser);
                (prompt, isCloseUp, hasCharacter) = (described.Prompt, described.IsCloseUp, described.HasCharacter);
            }
        }

        Console.WriteLine($"Prompt: {prompt}");
        var clock = Stopwatch.StartNew();
        var loaded = await models.TryLoadImageBesideAsync(entry, (quality ?? appSettings.ImageQuality) == ImageQuality.Best, ct) ?? await models.LoadImageAsync(entry, ct);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Loaded {entry.Id} in {clock.Elapsed.TotalSeconds:F1} s ({(loaded.UsesGpuMemory ? "on the GPU" : "from RAM, slower")})"));
        clock.Restart();
        var request = appSettings.ToImageRequest(prompt, isScene ? ScenePrompter.NegativePrompt : PortraitPrompter.NegativePrompt, wanted.Or(entry.Image), isScene);
        request = request with { Seed = seed, Quality = quality ?? request.Quality, Shape = shape ?? request.Shape };
        if (isScene)
        {
            // Only scenes keep the face: a new portrait is drawn from the description.
            var portrait = await Task.Run(() => FaceKeeping.LoadPortrait(store.FindPortrait(character.Id)), ct);
            (request, var note) = FaceKeeping.Apply(request, loaded.Engine.FaceWays, portrait, (keepsFace ?? appSettings.KeepsFace) && hasCharacter, isCloseUp);
            Console.WriteLine(note ?? $"Drawing {FaceKeeping.Describe(request.FaceWay)}.");
        }

        Console.WriteLine($"Quality {request.Quality}, shape {request.Shape}{(request.Settings.Sampler is { Length: > 0 } s ? $", sampler {s}" : "")}");
        var png = await loaded.Engine.GeneratePngAsync(request, new Progress(), ct);
        if (output is null && conversation is not null)
        {
            output = await store.AddPictureAsync(character.Id, png, ct);
            await history.AddPictureAsync(conversation.Id, new SavedPicture(conversation.Messages.Count, Path.GetFileName(output), shows, IsOther: shows is not null), ct);
        }
        else if (output is null)
        {
            await store.SavePortraitAsync(character.Id, png, ct);
            output = store.FindPortrait(character.Id)!;
        }
        else
        {
            await File.WriteAllBytesAsync(output, png, ct);
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"\nDrawn in {clock.Elapsed.TotalSeconds:F1} s: {Path.GetFullPath(output)}"));
        return 0;
    }

    private sealed class Progress : IProgress<double>
    {
        public void Report(double value) => Console.Write($"\r{value,5:P0}");
    }
}
