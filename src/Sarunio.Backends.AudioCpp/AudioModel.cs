using System.Runtime.InteropServices;
using Sarunio.Core;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;

namespace Sarunio.Backends.AudioCpp;

/// <summary>A model in audio.cpp's memory. It does one thing at a time.</summary>
internal sealed class AudioModel : IAsyncDisposable
{
    /// <summary>How many voice samples stay ready for use: those of a few characters and the narrator.</summary>
    private const int KeptSamples = 4;

    /// <summary>What the families call the number of voice samples they keep.</summary>
    private static readonly string[] SampleSlots =
        ["reference_cache_slots", "prompt_cache_slots", "voice_prompt_cache_slots", "voice_cache_slots", "voice_state_cache_slots", "speaker_cache_slots", "conditionals_cache_slots"];

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, nint> _sessions = [];
    private readonly string _backend;
    private nint _registry;
    private nint _model;

    private AudioModel(AudioModelShape shape, bool usesGpu) => (Shape, _backend) = (shape, usesGpu ? "vulkan" : "cpu");

    public AudioModelShape Shape { get; }

    /// <summary>Reads what a file is. Quick, but not for the UI thread.</summary>
    /// <exception cref="EngineException">It is no model for audio.cpp.</exception>
    public static AudioModelShape Read(string path)
    {
        try
        {
            return ModelFileInspector.Inspect(path).Audio ?? throw new EngineException("This file is not a model for audio.cpp.");
        }
        catch (InvalidDataException e)
        {
            throw new EngineException(e.Message, e);
        }
    }

    public static async Task<AudioModel> LoadAsync(string path, bool usesGpu, CancellationToken ct)
    {
        var shape = await Task.Run(() => Read(path), ct).ConfigureAwait(false);
        var model = new AudioModel(shape, usesGpu);
        try
        {
            await Task.Run(() => model.Open(path), ct).ConfigureAwait(false);
            return model;
        }
        catch
        {
            await model.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private void Open(string path)
    {
        AudioLibrary.EnsureLoaded();
        AudioLibrary.Check(AudioLibrary.RegistryCreate(null, out _registry), $"The part \"{AudioLibrary.PartName}\" could not start.");
        var family = Marshal.StringToCoTaskMemUTF8(Shape.Family);
        try
        {
            AudioLibrary.Check(AudioLibrary.ModelLoad(_registry, path, new AudioLibrary.ModelConfig { Family = family }, 0, out _model), $"This {Shape.Name} model could not be loaded.");
        }
        finally
        {
            Marshal.FreeCoTaskMem(family);
        }
    }

    public bool Can(string task) => AudioLibrary.ModelSupports(_model, task, "offline") == 1;

    /// <summary>Lets the model do one thing.</summary>
    /// <param name="task">In audio.cpp's own words, such as "tts" and "asr".</param>
    /// <param name="fill">Tells the request what to do.</param>
    /// <param name="read">Takes what is needed out of the result, which is gone afterwards.</param>
    /// <param name="failure">What to tell the user when it does not work.</param>
    public async Task<T> RunAsync<T>(string task, Action<nint> fill, Func<nint, T> read, string failure, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_model == 0, this);
            return await Task.Run(() => Run(task, fill, read, failure), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private T Run<T>(string task, Action<nint> fill, Func<nint, T> read, string failure)
    {
        if (!_sessions.TryGetValue(task, out var session))
        {
            _sessions[task] = session = Start(task);
        }

        var request = AudioLibrary.RequestCreate();
        var result = (nint)0;
        try
        {
            fill(request);
            AudioLibrary.Check(AudioLibrary.SessionRun(session, request, out result), failure);
            return read(result);
        }
        finally
        {
            AudioLibrary.ResultFree(result);
            AudioLibrary.RequestFree(request);
        }
    }

    private nint Start(string task)
    {
        var backend = Marshal.StringToCoTaskMemUTF8(_backend);
        var options = AudioLibrary.OptionsCreate();
        try
        {
            foreach (var (name, value) in ListSettings())
            {
                AudioLibrary.Check(AudioLibrary.OptionsSet(options, name, value), $"{Shape.Name} could not be set up.");
            }

            AudioLibrary.Check(AudioLibrary.SessionCreate(_model, task, "offline", new AudioLibrary.BackendConfig { Backend = backend, Threads = 4 }, options, out var session),
                $"{Shape.Name} could not be started on the {(_backend == "cpu" ? "processor" : "graphics card")}.");
            return session;
        }
        finally
        {
            AudioLibrary.OptionsFree(options);
            Marshal.FreeCoTaskMem(backend);
        }
    }

    private IEnumerable<(string Name, string Value)> ListSettings()
    {
        foreach (var slots in SampleSlots.Where(s => Shape.Session.TryGetValue(s, out var known) && (!int.TryParse(known.Default, out var number) || number < KeptSamples)))
        {
            yield return (slots, $"{KeptSamples}");
        }

        foreach (var setting in VoiceHabits.ListSetup(Shape).Where(s => Shape.Session.ContainsKey(s.Name)))
        {
            yield return setting;
        }

        // Some families know how words sound from a dictionary that another part of the app brings.
        if (Shape.Session.ContainsKey("espeak_library_path"))
        {
            const string library = "libespeak-ng.dll", data = "espeak-ng-data";
            var folder = AppFolders.ListTools("espeak-ng").FirstOrDefault(f => File.Exists(Path.Combine(f, library)))
                ?? throw new EngineException($"{Shape.Name} needs eSpeak NG to know how words sound. It comes along with every voice for one language on the Models screen, under More voices.")
                {
                    Plain = PlainWords.NoPartFor(ModelRole.Tts),
                };
            yield return ("espeak_library_path", Path.Combine(folder, library));
            yield return ("espeak_data_path", Path.Combine(folder, data));
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Waits for a sentence that is still being made.
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var session in _sessions.Values)
            {
                AudioLibrary.SessionFree(session);
            }

            _sessions.Clear();
            if (_registry != 0)
            {
                // Without a registry the library may not even be there.
                AudioLibrary.ModelFree(_model);
                AudioLibrary.RegistryFree(_registry);
            }

            (_model, _registry) = (0, 0);
        }
        finally
        {
            _gate.Release();
        }
    }
}
