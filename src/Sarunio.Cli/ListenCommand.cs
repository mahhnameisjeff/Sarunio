using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Sarunio.Core.Audio;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.Cli;

/// <summary>The "listen" and "mics" commands: speech recognition without a conversation.</summary>
internal static partial class ListenCommand
{
    private const int SpaceKey = 0x20;

    public static Command CreateMics()
    {
        var command = new Command("mics", "List the microphones.");
        command.SetSafeAction((_, _) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            foreach (var device in AudioDevices.ListMicrophones())
            {
                Console.WriteLine($"{(device.IsDefault ? "*" : " ")} {device.Name}");
            }

            Console.WriteLine("* is the Windows default. Choose another with: listen --mic <part of its name>");
            return Task.FromResult(0);
        });
        command.Add(CreateTest());
        return command;
    }

    private static Command CreateTest()
    {
        var mic = new Option<string?>("--mic") { Description = "Part of the microphone's name; see: mics" };
        var file = new Option<string?>("--file") { Description = "Test a WAV file instead of a microphone. It has to begin with at least three seconds without speech." };
        var model = new Option<string?>("--model") { Description = "Id of the speech recognition model; see: models list" };
        var language = new Option<string?>("--language") { Description = "Two-letter code, or auto. Default: the model's setting, or en." };
        var data = Commands.CreateDataOption();
        var command = new Command("test", "Find out whether a microphone is good enough.") { mic, file, model, language, data };
        command.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
            var library = await ModelLibrary.LoadAsync(Path.GetFullPath(result.GetValue(data)!), backends, ct);
            IAudioInput input = result.GetValue(file) is { } path ? new WavInput(path) : new MicCapture(result.GetValue(mic));
            await using var models = await Commands.CreateManagerAsync(backends, ct);
            var detector = await models.LoadDetectorAsync(ct);
            Console.WriteLine("Please be quiet for a moment...");
            var heard = await MicrophoneTest.RunAsync(input, detector, () => Console.WriteLine("Now say a sentence or two."), ct: ct);
            string? understood = null;
            if (heard.Speech.Length > 0)
            {
                var speech = await models.LoadSpeechToTextAsync(FindModel(library, result.GetValue(model)), ct);
                understood = (await speech.Engine.TranscribeAsync(heard.Speech, result.GetValue(language) ?? speech.Entry.Settings.Language ?? "en", ct)).Text;
            }

            var verdict = MicrophoneTest.Describe(heard.Sound, understood);
            Console.WriteLine();
            Console.WriteLine(verdict.Title);
            Console.WriteLine(verdict.Text);
            return verdict.IsGood ? 0 : 1;
        });
        return command;
    }

    public static Command CreateListen()
    {
        var button = new Option<bool>("--push-to-talk") { Description = "Hold Space to talk, instead of speaking freely." };
        var mic = new Option<string?>("--mic") { Description = "Part of the microphone's name; see: mics" };
        var file = new Option<string?>("--file") { Description = "Listen to a WAV file instead of a microphone." };
        var model = new Option<string?>("--model") { Description = "Id of the speech recognition model; see: models list" };
        var language = new Option<string?>("--language") { Description = "Two-letter code, or auto. Default: the model's setting, or en." };
        var pause = new Option<int>("--pause") { Description = "Milliseconds of silence that end your turn.", DefaultValueFactory = _ => 800 };
        pause.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() is < 100 or > 10_000)
            {
                result.AddError("The pause must be between 100 and 10000 milliseconds.");
            }
        });
        var plain = new Option<bool>("--any-pause") { Description = "Every long pause ends your turn, also when the sentence sounds unfinished." };
        var data = Commands.CreateDataOption();
        var command = new Command("listen", "Write down what you say. Ctrl+C ends.") { button, mic, file, model, language, pause, plain, data };
        command.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
            var library = await ModelLibrary.LoadAsync(Path.GetFullPath(result.GetValue(data)!), backends, ct);
            IAudioInput input = result.GetValue(file) is { } path ? new WavInput(path) : new MicCapture(result.GetValue(mic));
            await using var models = await Commands.CreateManagerAsync(backends, ct);
            var detector = await models.LoadDetectorAsync(ct);
            var speech = await models.LoadSpeechToTextAsync(FindModel(library, result.GetValue(model)), ct);
            var spoken = result.GetValue(language) ?? speech.Entry.Settings.Language ?? "en";
            Console.WriteLine($"{speech.Entry.Id} on the {(speech.UsesGpu ? "GPU" : "processor (slower)")}, language {spoken}");
            var ending = result.GetValue(plain) ? null : await models.LoadTurnEndDetectorAsync(spoken, ct);
            var settings = new ListeningSettings { EndOfSpeechDelay = TimeSpan.FromMilliseconds(result.GetValue(pause)) };
            var listener = new Listener(input, detector, settings, ending: ending) { HandsFree = !result.GetValue(button) };
            await RunAsync(listener, speech.Engine, spoken, ct);
            return 0;
        });
        return command;
    }

    private static async Task RunAsync(Listener listener, ISpeechToText engine, string language, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watching = listener.HandsFree ? Task.CompletedTask : Task.Run(() => WatchSpaceAsync(listener, stop.Token), CancellationToken.None);
        Console.WriteLine(listener.HandsFree ? "Speak whenever you like." : "Hold Space to talk.");
        try
        {
            await foreach (var turn in listener.ListenAsync(ct))
            {
                var clock = Stopwatch.StartNew();
                var transcript = await engine.TranscribeAsync(turn, language, ct);
                var seconds = (double)turn.Length / SpeechFormat.SampleRate;
                Console.Write($"> {(transcript.Text.Length > 0 ? transcript.Text : "(nothing understood)")}");
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  [{seconds:F1} s of sound, {listener.TurnSound?.Distance:F0} dB above the noise, recognised in {clock.Elapsed.TotalSeconds:F2} s]"));
                Console.ResetColor();
            }
        }
        finally
        {
            await stop.CancelAsync();
            await watching;
        }
    }

    /// <summary>The console only reports that a key was pressed, so Windows has to say when it is released.</summary>
    private static async Task WatchSpaceAsync(Listener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!Console.IsInputRedirected && Console.KeyAvailable && Console.ReadKey(intercept: true).Key == ConsoleKey.Spacebar)
            {
                listener.StartTalking();
                while (!ct.IsCancellationRequested && (GetAsyncKeyState(SpaceKey) & 0x8000) != 0)
                {
                    await Task.Delay(10, CancellationToken.None);
                }

                listener.StopTalking();
                while (Console.KeyAvailable)
                {
                    Console.ReadKey(intercept: true);
                }
            }

            await Task.Delay(10, CancellationToken.None);
        }
    }

    private static ModelEntry FindModel(ModelLibrary library, string? id)
    {
        var entry = id is null ? library.Entries.FirstOrDefault(e => e.Role == ModelRole.Stt) : library.Find(id);
        return entry switch
        {
            { Role: ModelRole.Stt } => entry,
            null when id is null => throw new ModelLibraryException("The library has no speech recognition model. Add one with: models add <file>"),
            null => throw new ModelLibraryException($"There is no model '{id}' in the library. See: models list"),
            _ => throw new ModelLibraryException($"'{id}' is not a speech recognition model."),
        };
    }

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial short GetAsyncKeyState(int key);

    /// <summary>A recording, followed by enough silence to end its last turn.</summary>
    private sealed class WavInput(string path) : IAudioInput
    {
        public async IAsyncEnumerable<float[]> CaptureAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await using var reader = new WaveFileReader(path);
            var source = reader.ToSampleProvider();
            if (source.WaveFormat.Channels == 2)
            {
                source = new StereoToMonoSampleProvider(source);
            }

            source = new WdlResamplingSampleProvider(source, SpeechFormat.SampleRate);
            var block = new float[SpeechFormat.SampleRate / 10];
            for (var count = source.Read(block); count > 0; count = source.Read(block))
            {
                ct.ThrowIfCancellationRequested();
                yield return block[..count];
            }

            yield return new float[SpeechFormat.SampleRate * 11];
        }
    }
}
