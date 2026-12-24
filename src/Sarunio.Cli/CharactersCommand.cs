using System.CommandLine;
using System.Text;
using Sarunio.Core;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Privacy;
using Sarunio.Core.Voice;

namespace Sarunio.Cli;

/// <summary>The "characters" commands: list, generate, import and export.</summary>
internal static class CharactersCommand
{
    private static readonly Option<string> DataOption = Commands.CreateDataOption();

    public static Command Create()
    {
        var list = new Command("list", "List the characters.");
        list.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var store = new CharacterStore(Folder(result));
            foreach (var id in store.ListIds())
            {
                Console.WriteLine($"{id,-30} {(await store.LoadAsync(id, ct))?.Name}");
            }

            return 0;
        });

        var world = new Argument<string>("world") { Description = "One line about the game or world." };
        var description = new Argument<string>("character") { Description = "Who the character is, in as many words as you like." };
        var model = new Option<string?>("--model") { Description = "Id of the chat model; see: models list" };
        var narration = new Option<NarrationAmount?>("--narration") { Description = "How much the character describes: none, sometimes or always. Without it, as in the settings." };
        var name = new Option<string>("--name") { Description = "The character's name.", DefaultValueFactory = _ => "" };
        var gender = new Option<VoiceGender?>("--voice") { Description = "female or male. Without it, the model chooses." };
        var role = new Option<string>("--you-are") { Description = "Who you are to the character, for example \"her new apprentice\".", DefaultValueFactory = _ => "" };
        var closeness = new Option<int>("--closeness") { Description = $"How the character feels about you at the start, from {Relationship.Lowest} (hostile) to {Relationship.Highest} (very close)." };
        var looks = new Option<string>("--looks") { Description = "What the character looks like.", DefaultValueFactory = _ => "" };
        var speech = new Option<string>("--talks") { Description = "How the character talks.", DefaultValueFactory = _ => "" };
        var facts = new Option<string[]>("--fact") { Description = "Something the character knows. Can be given several times.", DefaultValueFactory = _ => [] };
        var generate = new Command("generate", "Let the chat model write a character. What the options say is kept word for word.")
        {
            world, description, model, narration, name, gender, role, closeness, looks, speech, facts,
        };
        generate.SetSafeAction((result, ct) => GenerateAsync(Folder(result), new CharacterNotes(result.GetValue(description)!)
        {
            World = result.GetValue(world)!,
            Name = result.GetValue(name)!,
            Gender = result.GetValue(gender),
            UserRole = result.GetValue(role)!,
            Closeness = result.GetValue(closeness),
            Looks = result.GetValue(looks)!,
            Speech = result.GetValue(speech)!,
            Facts = string.Join('\n', result.GetValue(facts)!),
        }, result.GetValue(model), result.GetValue(narration), ct));

        var files = new Argument<string[]>("files") { Description = "Character cards (PNG or JSON), or whole characters from Sarunio (ZIP).", Arity = ArgumentArity.OneOrMore };
        var import = new Command("import", "Import whole characters, or character cards from SillyTavern or KoboldCpp.") { files };
        import.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var store = new CharacterStore(Folder(result));
            foreach (var file in result.GetValue(files)!)
            {
                if (CharacterPack.IsPack(file))
                {
                    var whole = await CharacterPack.ReadAsync(file, store, await new ChatHistoryStore(Folder(result)).ListCharactersAsync(ct), ct);
                    Console.WriteLine($"{whole.Id}: {whole.Name}, {store.ListPictures(whole.Id).Count} pictures");
                    continue;
                }

                var (character, picture) = await TavernCard.ReadAsync(file, ct);
                var id = await SaveAsync(store, character, ct);
                if (picture is not null)
                {
                    await store.SavePortraitAsync(id, picture, ct);
                }
            }

            return 0;
        });

        var id = new Argument<string>("id") { Description = "Id of the character; see: characters list" };
        var target = new Argument<string>("file") { Description = "Where to write it. A name that ends with .zip gets the whole character, with all pictures and its own voice. Otherwise it is a card: a PNG when the character has a picture, else JSON." };
        var export = new Command("export", "Write a character to a file: the whole one, or a card that SillyTavern and KoboldCpp can read.") { id, target };
        export.SetSafeAction(async (result, ct) =>
        {
            var store = new CharacterStore(Folder(result));
            var character = await store.LoadAsync(result.GetValue(id)!, ct) ?? throw new IOException($"There is no character '{result.GetValue(id)}'. See: characters list");
            if (Path.GetFullPath(result.GetValue(target)!) is var pack && Path.GetExtension(pack).Equals(CharacterPack.FileType, StringComparison.OrdinalIgnoreCase))
            {
                await CharacterPack.WriteAsync(store, character, pack, ct);
                Console.WriteLine($"Wrote {pack}");
                return 0;
            }

            var portrait = store.FindPortrait(character.Id);
            var file = Path.ChangeExtension(Path.GetFullPath(result.GetValue(target)!), portrait is null ? ".json" : ".png");
            await File.WriteAllBytesAsync(file, TavernCard.Write(character, portrait is null ? null : await PrivateFiles.ReadAsync(portrait, ct)), ct);
            Console.WriteLine($"Wrote {file}");
            return 0;
        });
        return new Command("characters", "Manage the characters.") { DataOption, list, generate, import, export };
    }

    private static string Folder(ParseResult result) => Path.GetFullPath(result.GetValue(DataOption)!);

    private static async Task<int> GenerateAsync(string dataFolder, CharacterNotes notes, string? modelId, NarrationAmount? narration, CancellationToken ct)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(dataFolder, backends, ct);
        var entry = Commands.Allow(modelId is null
            ? TalkModels.ChooseChat(library, await Profiles.LoadAsync(dataFolder, ct))
            : library.Find(modelId) ?? throw new ModelLibraryException($"There is no model '{modelId}' in the library. See: models list"));
        await using var models = await Commands.CreateManagerAsync(backends, ct);
        var voice = VoiceSelection.FindModel(null, library.Entries) is { } tts ? await models.LoadVoiceAsync(tts, ct) : null;
        Console.WriteLine($"{entry.Id} is writing ...");
        var chat = await models.LoadChatAsync(entry, ct);
        var settings = await AppSettings.LoadAsync(dataFolder, ct);
        var character = await CharacterGenerator.GenerateAsync(
            chat.Engine, entry.Sampler ?? new SamplerSettings(), notes, voice?.Engine.Voices ?? [], voice?.Entry.Backend, settings.Language, ct);
        character = character.With(narration ?? settings.Narration);
        var store = new CharacterStore(dataFolder);
        var id = await SaveAsync(store, character, ct);
        if (Relationship.Of(notes.Closeness, "") is { IsNone: false } relationship)
        {
            await new ChatHistoryStore(dataFolder).ChangeRelationshipAsync(id, relationship, ct);
        }

        Console.WriteLine(Encoding.UTF8.GetString(await PrivateFiles.ReadAsync(Path.Combine(store.Folder, id, "character.json"), ct)));
        return 0;
    }

    /// <returns>The new character's id.</returns>
    private static async Task<string> SaveAsync(CharacterStore store, Character character, CancellationToken ct)
    {
        var id = store.CreateId(character.Name, await new ChatHistoryStore(Path.GetDirectoryName(store.Folder)!).ListCharactersAsync(ct));
        await store.SaveAsync(character with { Id = id }, ct);
        Console.WriteLine($"Saved {character.Name} in {Path.Combine(store.Folder, id)}");
        return id;
    }
}
