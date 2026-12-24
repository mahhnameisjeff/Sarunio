using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Sarunio.Core.Content;
using Sarunio.Core.Audio;
using Sarunio.Core;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Recall;
using Sarunio.Core.Voice;
using static Sarunio.Cli.Output;

namespace Sarunio.Cli;

/// <summary>The "chat" command: a typed conversation with a character, or a scene with several, who can answer out loud.</summary>
internal static class ChatCommand
{
    public static Command Create()
    {
        var characters = new Argument<string[]>("character") { Description = "Character to talk to. Leave out when there is only one. Name several for a scene.", Arity = ArgumentArity.ZeroOrMore };
        var setting = new Option<string>("--setting") { Description = "In a scene: where everybody is and what is happening.", DefaultValueFactory = _ => "" };
        var model = new Option<string?>("--model") { Description = "Id of the chat model; see: models list" };
        var context = new Option<int?>("--context") { Description = "Context size, instead of the model's own setting." };
        var user = new Option<string>("--user") { Description = "What the character calls you.", DefaultValueFactory = _ => "Traveler" };
        var language = new Option<string>("--language") { Description = "What the character speaks, as a two-letter code.", DefaultValueFactory = _ => "en" };
        var speak = new Option<bool>("--speak") { Description = "Say the replies out loud. Esc interrupts." };
        var volume = SpeakCommand.CreateVolumeOption();
        var data = Commands.CreateDataOption();
        var chat = new Command("chat", "Talk to a character by typing. /go lets the character go on by itself. An empty line or /exit ends the conversation.") 
        {
            characters, setting, model, context, user, language, speak, volume, data,
        };
        chat.SetSafeAction((result, ct) => RunAsync(
            Path.GetFullPath(result.GetValue(data)!), result.GetValue(characters)!, result.GetValue(setting)!, result.GetValue(model), result.GetValue(context), result.GetValue(user)!,
            result.GetValue(language)!, result.GetValue(speak), result.GetValue(volume), ct));
        return chat;
    }

    private static async Task<int> RunAsync(string dataFolder, string[] characterIds, string setting, string? modelId, int? context, string userName,
        string language, bool speak, int volume, CancellationToken ct)
    {
        // Without this, letters outside the Windows code page arrive as question marks.
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;

        var characters = new CharacterStore(dataFolder);
        var members = new List<Character>();
        foreach (var id in characterIds.DefaultIfEmpty(null))
        {
            members.Add(await LoadCharacterAsync(characters, id, ct));
        }

        var cast = members.Count > 1 ? Cast.Of(new Scene { Id = Scene.CreateId(), CharacterIds = [.. members.Select(m => m.Id)], Setting = setting }, members) : null;
        var character = members[0];
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(dataFolder, backends, ct);
        var entry = await ChooseModelAsync(library, backends, modelId ?? character.ModelOverrides.Chat, ct);
        if (context is not null)
        {
            entry = entry with { Settings = entry.Settings with { ContextSize = context } };
        }

        await using var models = await Commands.CreateManagerAsync(backends, ct);
        var clock = Stopwatch.StartNew();
        Console.Write($"Loading {entry.Id} ... ");
        var loaded = await models.LoadChatAsync(entry, ct);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"ready in {clock.Elapsed.TotalSeconds:F1} s ({loaded.Fit.GpuLayers} of {loaded.Fit.TotalLayers} layers on the GPU, context {Number(loaded.Fit.ContextSize ?? 0)})"));
        if (cast is not null)
        {
            var voices = speak ? await LoadVoicesAsync(models, characters, library, cast, language, volume, ct) : null;
            Console.WriteLine();
            await RunSceneAsync(new ConversationMemory(cast, userName, loaded.Engine, entry.Sampler ?? new SamplerSettings(),
                loaded.Fit.ContextSize ?? FitEstimator.DefaultContextSize, loaded.ThinkingTokens, await new ChatHistoryStore(dataFolder).OpenSceneAsync(cast, ct))
            {
                Language = language,
                AboutUser = (await AppSettings.LoadAsync(dataFolder, ct)).AboutUser,
                TracksPlace = loaded.CanAskBetweenTurns,
            }, cast, loaded, userName, voices, ct);
            return 0;
        }

        var speech = speak ? await LoadSpeechAsync(models, library, character.Voice, language, volume, ct) : null;
        var recall = await LoadRecallAsync(models, dataFolder, library, character, userName, ct);
        Console.WriteLine();

        // Only in memory: trying something here must not end up in the app's conversations. What was said in them can be
        // recalled, though.
        var memory = new ConversationMemory(character, userName, loaded.Engine, entry.Sampler ?? new SamplerSettings(),
            loaded.Fit.ContextSize ?? FitEstimator.DefaultContextSize, loaded.ThinkingTokens)
        {
            Language = language,
            AboutUser = (await AppSettings.LoadAsync(dataFolder, ct)).AboutUser,
            TracksPlace = loaded.CanAskBetweenTurns,
            Recall = recall,
        };
        if (PromptBuilder.Greeting(character, userName) is { } greeting)
        {
            await memory.AddAsync(greeting, ct);
            WriteSpeaker(character.Name, ConsoleColor.Cyan);
            Console.WriteLine(greeting.Text);
        }

        while (await ReadLineAsync(userName, ct) is { } line)
        {
            var goesOn = line == "/go" && memory.Messages is [.., { Role: ChatRole.Assistant }];
            if (!goesOn)
            {
                await memory.AddAsync(new ChatMessage(ChatRole.User, Read(line)), ct);
            }

            var prompt = await (goesOn ? memory.BuildGoingOnAsync(ct) : memory.BuildPromptAsync(ct));
            foreach (var hit in memory.LastRecall)
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  [recalled {hit.Score:F2}, {hit.Origin}: {hit.Text.ReplaceLineEndings(" ")}]"));
                Console.ResetColor();
            }

            await memory.AddAsync(new ChatMessage(ChatRole.Assistant, await ReplyAsync(loaded, memory, prompt, character.Name, speech, ct)), ct);
            memory.Tidy();
            memory.NotePlace();
        }

        await memory.StopTidyingAsync();
        return 0;
    }

    /// <summary>Everybody answers in turn. "/go" lets them talk with each other.</summary>
    private static async Task RunSceneAsync(ConversationMemory memory, Cast cast, LoadedChatModel model, string userName, SceneSpeech? speech, CancellationToken ct)
    {
        Console.WriteLine($"{cast.Names} are here. /go lets them talk with each other.");
        await memory.CheckDescriptionAsync(ct);
        var goesOn = true;
        do
        {
            var clock = Stopwatch.StartNew();
            var (prompt, speakers) = await memory.BuildSceneTurnAsync(ct);
            TimeSpan? first = null;
            var parts = new List<(Character Speaker, StringBuilder Text)>();
            var pieces = model.Engine.StreamReplyAsync(prompt, KnownNames.Protect(model.Entry.Sampler ?? new SamplerSettings(), prompt, memory.Names), ct);
            await foreach (var (speaker, text) in new SceneReader(cast, speakers, userName, null).ReadAsync(pieces, ct))
            {
                first ??= clock.Elapsed;
                if (parts.Count == 0 || parts[^1].Speaker != speaker)
                {
                    Console.Write(parts.Count == 0 ? "" : Environment.NewLine);
                    WriteSpeaker(speaker.Name, ConsoleColor.Cyan);
                    parts.Add((speaker, new StringBuilder()));
                }

                parts[^1].Text.Append(text);
                Console.Write(text);
            }

            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  [asked: {string.Join(", ", speakers.Select(s => s.Name))}; first words after {(first ?? clock.Elapsed).TotalSeconds:F2} s, all after {clock.Elapsed.TotalSeconds:F2} s]"));
            Console.ResetColor();
            foreach (var (speaker, text) in parts)
            {
                await memory.AddAsync(new ChatMessage(ChatRole.Assistant, text.ToString().Trim()) { By = new Participant(speaker.Id, speaker.Name) }, ct);
            }

            memory.Tidy();
            memory.NotePlace();
            if (speech is not null)
            {
                using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var speaking = speech.Speaker.SpeakAsync(speech.Engine, ReadAsync(parts, speech.Voices), 1, null, interrupt.Token);
                await WatchForEscapeAsync(interrupt, speaking);
                await ((Task)speaking).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            var line = await ReadLineAsync(userName, ct);
            goesOn = line is not null;
            if (goesOn && line != "/go")
            {
                await memory.AddAsync(new ChatMessage(ChatRole.User, Read(line!)), ct);
            }
        }
        while (goesOn);

        await memory.StopTidyingAsync();
    }

    /// <summary>"Narration: I spill my drink" tells what happens, as in the app.</summary>
    private static string Read(string line) => Happening.TryRead(line, out var what) && what.Length > 0 ? Happening.Write(what) : line;

    private static async IAsyncEnumerable<SpokenLine> ReadAsync(IEnumerable<(Character Speaker, StringBuilder Text)> parts, CastVoices voices)
    {
        foreach (var (speaker, text) in parts)
        {
            var voice = voices.ByMember[speaker.Id];
            await foreach (var sentence in SentenceSplitter.SplitAsync(new[] { text.ToString() }.ToAsyncEnumerable()))
            {
                yield return new SpokenLine(sentence, voice.VoiceId) { Speed = voice.Speed };
            }
        }
    }

    private static async Task<SceneSpeech> LoadVoicesAsync(ModelManager models, CharacterStore characters, ModelLibrary library, Cast cast, string language, int volume, CancellationToken ct)
    {
        var entry = cast.Members.Select(m => VoiceSelection.FindModel(m.Voice, library.Entries)).OfType<ModelEntry>().GroupBy(e => e.Id).MaxBy(g => g.Count())?.First()
            ?? throw new ModelLibraryException("The library has no voice model. Add one with: models add <file>");
        var engine = (await models.LoadVoiceAsync(entry, ct)).Engine;
        var voices = CastVoices.Prepare(cast, entry, engine, characters.FolderOf, language);
        Console.WriteLine($"Speaking with {entry.Id}: {string.Join(", ", cast.Members.Select(m => $"{m.Name} as {VoiceSelection.FindVoice(voices.ByMember[m.Id].VoiceId, engine.Voices).Name}"))}. Esc interrupts.");
        return new SceneSpeech(engine, new Speaker(new AudioPlayer { Volume = volume / 100f }), voices);
    }

    /// <summary>With an embedding model in the library, the character recalls by meaning what was said in the app's conversations.</summary>
    private static async Task<RecallIndex?> LoadRecallAsync(ModelManager models, string dataFolder, ModelLibrary library, Character character, string userName,
        CancellationToken ct)
    {
        if (await RecallCommand.ChooseAsync(dataFolder, library, null, ct) is not { } entry)
        {
            return null;
        }

        var recall = (await models.LoadEmbeddingAsync(entry, ct)).CreateIndex(character, userName, 0, new ChatHistoryStore(dataFolder));
        await recall.LoadAsync(ct);
        Console.WriteLine($"Remembering by meaning with {entry.Id}: {recall.Count.Ready} texts ready, {recall.Count.Waiting} wait for a vector.");
        return recall;
    }

    private static async Task<Speech> LoadSpeechAsync(ModelManager models, ModelLibrary library, CharacterVoice? wanted, string? language, int volume, CancellationToken ct)
    {
        var entry = VoiceSelection.FindModel(wanted, library.Entries)
            ?? throw new ModelLibraryException("The library has no voice model. Add one with: models add <file>");
        var engine = (await models.LoadVoiceAsync(entry, ct)).Engine;
        engine.UseLanguage(language is Sarunio.Core.Speech.Languages.Automatic ? null : language);
        var id = VoiceSelection.FindVoiceId(wanted, engine.Voices, language);
        var voice = VoiceSelection.FindVoice(id, engine.Voices);
        Console.WriteLine($"Speaking with {voice.Name} ({entry.Id}, {voice.Language}). Esc interrupts.");
        return new Speech(engine, new Speaker(new AudioPlayer { Volume = volume / 100f }), id, wanted?.Speed ?? 1);
    }

    private static async Task<string> ReplyAsync(
        LoadedChatModel model, ConversationMemory memory, IReadOnlyList<ChatMessage> prompt, string name, Speech? speech, CancellationToken ct)
    {
        WriteSpeaker(name, ConsoleColor.Cyan);
        using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var clock = Stopwatch.StartNew();
        TimeSpan? firstSound = null;
        var pieces = Channel.CreateUnbounded<string>();
        var speaking = speech?.Speaker.SpeakAsync(speech.Engine, SentenceSplitter.SplitAsync(pieces.Reader.ReadAllAsync(CancellationToken.None), ct),
            speech.VoiceId, speech.Speed, _ => firstSound ??= clock.Elapsed, interrupt.Token) ?? Task.FromResult(true);
        var watching = speech is null ? Task.CompletedTask : WatchForEscapeAsync(interrupt, speaking);

        var reply = new StringBuilder();
        TimeSpan? first = null;
        var count = 0;
        var writing = TimeSpan.Zero;
        try
        {
            var written = model.Engine.StreamReplyAsync(prompt, KnownNames.Protect(model.Entry.Sampler ?? new SamplerSettings(), prompt, memory.Names), interrupt.Token);
            await foreach (var piece in memory.IsPlainNext ? PlainAnswers.LeaveOutNarrationAsync(written, interrupt.Token) : written)
            {
                first ??= clock.Elapsed;
                count++;
                reply.Append(piece);
                Console.Write(piece);
                pieces.Writer.TryWrite(piece);
            }

            writing = clock.Elapsed - (first ?? clock.Elapsed);
            pieces.Writer.TryComplete();
            await speaking;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Console.Write(" [interrupted]");
        }
        finally
        {
            // Also after an error: nobody should keep talking in the background.
            pieces.Writer.TryComplete();
            await interrupt.CancelAsync();
            await ((Task)speaking).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await watching;
        }

        Console.WriteLine();
        Console.ForegroundColor = ConsoleColor.DarkGray;
        var sound = firstSound is { } heard && first is { } begun ? string.Create(CultureInfo.InvariantCulture, $", speaking {(heard - begun).TotalSeconds:F2} s later") : "";
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  [first words after {(first ?? clock.Elapsed).TotalSeconds:F2} s{sound}, {(writing > TimeSpan.Zero ? (count - 1) / writing.TotalSeconds : 0):F0} tokens/s]"));
        Console.ResetColor();
        return reply.ToString().Trim();
    }

    private static async Task WatchForEscapeAsync(CancellationTokenSource interrupt, Task speaking)
    {
        while (!Console.IsInputRedirected && !speaking.IsCompleted && !interrupt.IsCancellationRequested)
        {
            if (Console.KeyAvailable && Console.ReadKey(intercept: true).Key == ConsoleKey.Escape)
            {
                await interrupt.CancelAsync();
            }

            await Task.Delay(20);
        }
    }

    internal static async Task<Character> LoadCharacterAsync(CharacterStore store, string? id, CancellationToken ct)
    {
        var ids = store.ListIds();
        id ??= ids.Count switch
        {
            1 => ids[0],
            0 => throw new InvalidDataException($"There are no characters yet. Create one as {Path.Combine(store.Folder, "<name>", "character.json")}"),
            _ => throw new InvalidDataException($"Say who to talk to: {string.Join(", ", ids)}"),
        };
        return await store.LoadAsync(id, ct)
            ?? throw new InvalidDataException($"There is no character '{id}'. Available: {string.Join(", ", ids.DefaultIfEmpty("none"))}");
    }

    /// <summary>Takes the wanted model, or else the first one that fits entirely on the GPU.</summary>
    internal static async Task<ModelEntry> ChooseModelAsync(ModelLibrary library, BackendRegistry backends, string? wanted, CancellationToken ct)
    {
        if (wanted is not null)
        {
            return library.Find(wanted) switch
            {
                { Role: ModelRole.Chat } found => Commands.Allow(found),
                null => throw new ModelLibraryException($"There is no model '{wanted}' in the library. See: models list"),
                var other => throw new ModelLibraryException($"'{other.Id}' is not a chat model."),
            };
        }

        var candidates = library.Entries.Where(e => e.Role == ModelRole.Chat && !UncensoredModels.Is(e)).ToList();
        if (candidates.Count <= 1)
        {
            return candidates.FirstOrDefault() ?? throw new ModelLibraryException("The library has no chat model. Add one with: models add <file>");
        }

        var budget = MemoryBudget.From(await Commands.DetectAsync(ct));
        var choice = candidates[0];
        foreach (var candidate in candidates)
        {
            var (load, _) = await Commands.InspectAsync(candidate, backends, null, ct);
            if (load is not null && FitEstimator.Estimate(load, budget).Level == FitLevel.Green)
            {
                choice = candidate;
                break;
            }
        }

        Console.WriteLine($"Using {choice.Id}. Others: {string.Join(", ", candidates.Where(c => c != choice).Select(c => $"--model {c.Id}"))}");
        return choice;
    }

    /// <returns>Null when the user is done.</returns>
    private static async Task<string?> ReadLineAsync(string userName, CancellationToken ct)
    {
        WriteSpeaker(userName, ConsoleColor.Green);

        // Reading from the console cannot be cancelled, so Ctrl+C has to stop waiting for it instead.
        var line = (await Task.Run(Console.ReadLine, CancellationToken.None).WaitAsync(ct))?.Trim();
        if (Console.IsInputRedirected)
        {
            Console.WriteLine(line);
        }

        return string.IsNullOrEmpty(line) || line.Equals("/exit", StringComparison.OrdinalIgnoreCase) ? null : line;
    }

    private static void WriteSpeaker(string name, ConsoleColor colour)
    {
        Console.ForegroundColor = colour;
        Console.Write($"{name}: ");
        Console.ResetColor();
    }

    private sealed record Speech(ITextToSpeech Engine, Speaker Speaker, string VoiceId, double Speed);

    private sealed record SceneSpeech(ITextToSpeech Engine, Speaker Speaker, CastVoices Voices);
}
