using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using NAudio.Wave;
using Sarunio.Core;
using Sarunio.Core.Characters;
using Sarunio.Core.Audio;
using Sarunio.Core.Conversation;
using Sarunio.Core.Models;
using Sarunio.Core.Voice;

namespace Sarunio.Cli;

/// <summary>The "speak" and "voices" commands, to try voices without a conversation.</summary>
internal static class SpeakCommand
{
    public static Option<int> CreateVolumeOption()
    {
        var volume = new Option<int>("--volume") { Description = "Volume from 0 to 100.", DefaultValueFactory = _ => 100 };
        volume.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() is < 0 or > 100)
            {
                result.AddError("The volume must be between 0 and 100.");
            }
        });
        return volume;
    }

    public static Command CreateSpeak()
    {
        var text = new Argument<string>("text") { Description = "What to say." };
        var model = new Option<string?>("--model") { Description = "Id of the voice model; see: voices" };
        var voice = new Option<string?>("--voice") { Description = "Id of the voice; see: voices" };
        var speed = new Option<double>("--speed") { Description = "1 is normal speed.", DefaultValueFactory = _ => 1 };
        speed.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<double>() is < 0.5 or > 2)
            {
                result.AddError("The speed must be between 0.5 and 2.");
            }
        });
        var manner = new Option<string?>("--manner") { Description = "How to speak, for example \"tense, whispering\"; for voices that follow it." };
        var language = new Option<string?>("--language") { Description = "Two-letter code of the language of the text, for voices that speak several and cannot tell them apart." };
        var narrator = new Option<string?>("--narrator") { Description = "Who reads *narration*: the id of a voice of the same model, \"same\" for the voice that speaks, or \"other\" for one unlike it. Without it, narration is left out." };
        var followsMood = new Option<bool>("--narrator-mood") { Description = "The narrator reads in the mood of the text, such as [tense], and not always calmly." };
        var save = new Option<string?>("--save") { Description = "Write a WAV file instead of playing." };
        var volume = CreateVolumeOption();
        var data = Commands.CreateDataOption();
        var character = new Option<string?>("--character") { Description = "Id of a character whose pronunciation list comes first." };
        var command = new Command("speak", "Say a text out loud.") { text, model, voice, language, speed, manner, narrator, followsMood, character, save, volume, data };
        command.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
            var library = await ModelLibrary.LoadAsync(Path.GetFullPath(result.GetValue(data)!), backends, ct);
            await using var models = await Commands.CreateManagerAsync(backends, ct);
            var loaded = await models.LoadVoiceAsync(FindModel(library, result.GetValue(model)), ct);
            loaded.Engine.UseLanguage(result.GetValue(language));
            var chosen = FindVoice(loaded, result.GetValue(voice));
            var id = chosen.Id;
            var how = result.GetValue(manner);
            if (how is not null && !loaded.Engine.FollowsManner)
            {
                throw new ModelLibraryException($"'{loaded.Entry.Id}' cannot be told how to speak. Leave out --manner, or choose another voice model.");
            }

            Console.WriteLine($"{loaded.Entry.Id}, {chosen.Name} {(chosen.Language.Length > 0 ? $" ({chosen.Language})" : "")}{(how is null ? "" : $", {how}")}");
            var reader = result.GetValue(narrator) switch
            {
                null => null,
                "same" => id,
                "other" => NarratorVoice.Unlike.FindId(id, loaded.Engine.Voices),
                var narratorId => FindVoice(loaded, narratorId).Id,
            };
            var lines = ReadAloud.LinesAsync(Once(result.GetValue(text)!), id, reader, loaded.Engine.FollowsManner ? how ?? "" : null, result.GetValue(followsMood), loaded.Engine.Sounds, ct);
            var speakable = await LoadSpeakableAsync(Path.GetFullPath(result.GetValue(data)!), result.GetValue(character), ct);
            return result.GetValue(save) is { } file
                ? await SaveAsync(loaded.Engine, lines, result.GetValue(speed), speakable, file, ct)
                : await PlayAsync(loaded.Engine, lines, result.GetValue(speed), speakable, result.GetValue(volume), ct);
        });
        return command;
    }

    /// <summary>What a voice gets of a text: stutters and stretched words smoothed, and the pronunciation lists applied.</summary>
    public static Command CreatePronounce()
    {
        var text = new Argument<string>("text") { Description = "What a character might write." };
        var character = new Option<string?>("--character") { Description = "Id of a character whose own list comes first." };
        var data = Commands.CreateDataOption();
        var command = new Command("pronounce", "Show what the voice is given to say, without speaking.") { text, character, data };
        command.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var speakable = await LoadSpeakableAsync(Path.GetFullPath(result.GetValue(data)!), result.GetValue(character), ct);
            Console.WriteLine($"Written: {result.GetValue(text)}");
            Console.WriteLine($"Said:    {speakable.Prepare(result.GetValue(text)!)}");
            return 0;
        });
        return command;
    }

    /// <summary>The lists of the character, when given, and of the settings.</summary>
    private static async Task<Speakable> LoadSpeakableAsync(string folder, string? characterId, CancellationToken ct)
    {
        var settings = await AppSettings.LoadAsync(folder, ct);
        var character = characterId is null ? null
            : await new CharacterStore(folder).LoadAsync(characterId, ct) ?? throw new ModelLibraryException($"There is no character '{characterId}'. See: characters list");
        return Speakable.For(character?.Pronunciations, settings.Pronunciations);
    }

    public static Command CreateVoices()
    {
        var data = Commands.CreateDataOption();
        var command = new Command("voices", "List the voices of every voice model in the library.") { data };
        command.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
            var library = await ModelLibrary.LoadAsync(Path.GetFullPath(result.GetValue(data)!), backends, ct);
            await using var models = await Commands.CreateManagerAsync(backends, ct);
            foreach (var entry in library.Entries.Where(e => e.Role == ModelRole.Tts))
            {
                var voices = models.DescribeVoice(entry).Voices;
                Console.WriteLine($"{entry.Id} ({entry.Backend}), {voices.Count} voices");
                foreach (var language in voices.GroupBy(v => v.Language))
                {
                    Console.WriteLine($"  {language.Key,-6} {string.Join(", ", language.Select(v => v.Id))}");
                }
            }

            return 0;
        });
        return command;
    }

    private static ModelEntry FindModel(ModelLibrary library, string? id)
    {
        var entry = id is null ? VoiceSelection.FindModel(null, library.Entries) : library.Find(id);
        return entry switch
        {
            { Role: ModelRole.Tts } => entry,
            null when id is null => throw new ModelLibraryException("The library has no voice model. Add one with: models add <file>"),
            null => throw new ModelLibraryException($"There is no model '{id}' in the library. See: models list"),
            _ => throw new ModelLibraryException($"'{id}' is not a voice model."),
        };
    }

    private static VoiceInfo FindVoice(LoadedVoiceModel model, string? id)
    {
        var voice = VoiceSelection.FindVoice(id, model.Engine.Voices);
        return id is null || voice.Id.Equals(id, StringComparison.OrdinalIgnoreCase)
            ? voice
            : throw new ModelLibraryException($"'{model.Entry.Id}' has no voice called '{id}'. See: voices");
    }

    private static async Task<int> PlayAsync(ITextToSpeech engine, IAsyncEnumerable<SpokenLine> lines, double speed, Speakable speakable, int volume, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var speaker = new Speaker(new AudioPlayer { Volume = volume / 100f }) { Speakable = speakable };
        await speaker.SpeakAsync(engine, lines, speed, line => Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {clock.Elapsed.TotalSeconds,5:F2} s  {Describe(line, speakable)}")), ct);
        return 0;
    }

    private static async Task<int> SaveAsync(ITextToSpeech engine, IAsyncEnumerable<SpokenLine> lines, double speed, Speakable speakable, string file, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        await using var writer = new WaveFileWriter(file, WaveFormat.CreateIeeeFloatWaveFormat(engine.SampleRate, 1));
        var seconds = 0.0;
        await foreach (var line in lines.WithCancellation(ct))
        {
            var started = clock.Elapsed;
            var audio = Speaker.SetPauses(await engine.SynthesizeAsync(speakable.Prepare(line.Text), line.VoiceId, speed, line.Manner, ct), line.Text);
            writer.WriteSamples(audio.Samples, 0, audio.Samples.Length);
            seconds += audio.Duration.TotalSeconds;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {audio.Duration.TotalSeconds:F1} s of speech in {(clock.Elapsed - started).TotalSeconds:F2} s: {Describe(line, speakable)}"));
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Saved {seconds:F1} s to {Path.GetFullPath(file)}"));
        return 0;
    }

    private static string Describe(SpokenLine line, Speakable speakable) =>
        $"{line.VoiceId}{(line.Manner is { Length: > 0 } m ? $" ({m})" : "")}: {line.Text}{(speakable.Prepare(line.Text) is var said && said != line.Text ? $"  (said: {said})" : "")}";

    private static async IAsyncEnumerable<string> Once(string text)
    {
        await Task.CompletedTask;
        yield return text;
    }
}
