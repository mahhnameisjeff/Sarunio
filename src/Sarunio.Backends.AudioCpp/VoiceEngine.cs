using System.Runtime.InteropServices;
using Sarunio.Core;
using Sarunio.Core.Models;
using Sarunio.Core.Voice;

namespace Sarunio.Backends.AudioCpp;

/// <summary>Speaks with a voice model of any family, as far as its file and <see cref="VoiceHabits"/> say how.</summary>
/// <param name="samplesFolder">Where the voices that ship with the app are.</param>
internal sealed class VoiceEngine(string samplesFolder) : ITextToSpeech
{
    private readonly Dictionary<string, (SpeechAudio Sample, string Text)> _samples = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<VoiceInfo> _voices = [];
    private SampleVoices _shipped = new();
    private VoiceHabits _habits = new();
    private VoiceModelInfo _info = new([]);
    private AudioModel? _model;
    private string? _language;

    private AudioModel Model => _model ?? throw new InvalidOperationException("No model is loaded.");

    public IReadOnlyList<VoiceInfo> Voices
    {
        get
        {
            lock (_voices)
            {
                return [.. _voices];
            }
        }
    }

    public int SampleRate { get; private set; } = 24_000;

    public bool FollowsManner => _info.FollowsManner;

    public IReadOnlyList<VoiceSound> Sounds => _info.Sounds;

    public bool CopiesVoices => _info.CopiesVoices;

    public bool DesignsVoices => _info.DesignsVoices;

    public bool Speaks(string language) => Model.Shape.Knows(language);

    public void UseLanguage(string? language) => _language = language;

    public async Task LoadAsync(string modelPath, CancellationToken ct)
    {
        _model = await AudioModel.LoadAsync(modelPath, usesGpu: true, ct).ConfigureAwait(false);
        _habits = VoiceHabits.Of(_model.Shape);
        _shipped = await Task.Run(() => SampleVoices.Load(samplesFolder), ct).ConfigureAwait(false);
        _info = _shipped.Describe(_model.Shape);
        lock (_voices)
        {
            _voices.AddRange(_info.Voices);
        }

        // The first sentence builds the graphs on the GPU. Better now than while the user waits.
        await SynthesizeAsync("Hello there, nice to see you.", Voices[0].Id, 1, ct).ConfigureAwait(false);
    }

    public Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, CancellationToken ct) => SynthesizeAsync(text, voiceId, speed, null, ct);

    public async Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, string? manner, CancellationToken ct)
    {
        var mood = Clean(manner ?? "");
        text = VoiceMarks.WriteSounds(Model.Shape.Family, text);
        var (settings, sample) = (new List<(string Name, string Value)>(), ((SpeechAudio Sample, string Text)?)null);
        if (_habits.IsAlwaysDescribed)
        {
            settings.Add((_habits.MoodSetting, string.Join(". ", new[] { FindShipped(voiceId).Description, mood }.Where(t => t.Length > 0))));
        }
        else if (_habits.Voices.Contains(voiceId, StringComparer.OrdinalIgnoreCase))
        {
            settings.Add(("voice_id", voiceId));
        }
        else if (_habits.Copies)
        {
            sample = await GetSampleAsync(voiceId, ct).ConfigureAwait(false);
        }

        if (mood.Length > 0 && !_habits.IsAlwaysDescribed)
        {
            switch (_habits.Mood)
            {
                case MoodWay.Setting:
                    settings.Add((_habits.MoodSetting, mood));
                    settings.AddRange(_habits.WithMood);
                    break;
                case MoodWay.Word when _habits.FindMoodWord(mood) is { } word:
                    settings.Add((_habits.MoodSetting, word));
                    break;
                case MoodWay.Brackets:
                    text = $"({mood}){text}";
                    break;
                case MoodWay.Tag:
                    text = $"[{mood}] {text}";
                    break;
                case MoodWay.Marks:
                    text = VoiceMarks.WriteMood(mood) + text;
                    break;
            }
        }
        else if (sample is not null && _language is { } language && language != _shipped.Language)
        {
            settings.AddRange(_habits.OtherLanguage);
        }

        var audio = await SpeakAsync(ChooseTask(sample is not null), text, sample, settings, ct).ConfigureAwait(false);
        return TimeStretch.Apply(audio, speed);
    }

    /// <summary>
    /// Some models take a voice sample while they speak as usual, and others only in a task of its own. Each task takes
    /// memory, so a model that makes voices while it speaks does not get a second one.
    /// </summary>
    private string ChooseTask(bool hasSample) => hasSample && Model.Can("clon") && !(Model.Can("tts") && (Model.Shape.SpeaksLikeSample || _habits.Design == DesignWay.Brackets)) ? "clon"
        : Model.Can("tts") ? "tts" : "vdes";

    /// <summary>A voice that is made says something in the language of the samples, whatever is spoken otherwise.</summary>
    public Task<SpeechAudio> DesignVoiceAsync(string description, string text, CancellationToken ct) => _habits.Design switch
    {
        DesignWay.Brackets => SpeakAsync("tts", $"({Clean(description)}){text}", null, NewVoice(), ct, _shipped.Language),
        DesignWay.Setting => SpeakAsync("vdes", text, null, [("instruct", description.Trim()), .. NewVoice()], ct, _shipped.Language),
        _ => throw new EngineException($"{Model.Shape.Name} cannot make voices from a description."),
    };

    /// <summary>The same number makes the same voice from the same description, and whoever tries again wants another one.</summary>
    private IReadOnlyList<(string Name, string Value)> NewVoice() =>
        Model.Shape.Request.ContainsKey("seed") ? [("seed", Random.Shared.Next().ToString(System.Globalization.CultureInfo.InvariantCulture))] : [];

    public void AddVoice(VoiceInfo voice, SpeechAudio sample, string sampleText)
    {
        lock (_voices)
        {
            _samples[voice.Id] = (sample, sampleText);
            _voices.RemoveAll(v => v.Id.Equals(voice.Id, StringComparison.OrdinalIgnoreCase));
            _voices.Add(voice);
        }
    }

    public ValueTask DisposeAsync() => _model?.DisposeAsync() ?? ValueTask.CompletedTask;

    /// <summary>Brackets would end a mood or a description early.</summary>
    private static string Clean(string text) => string.Concat(text.Select(c => c is '(' or ')' or '[' or ']' ? ',' : c)).Trim(' ', ',');

    private SampleVoice FindShipped(string voiceId) => _shipped.Samples.FirstOrDefault(s => s.Id.Equals(voiceId, StringComparison.OrdinalIgnoreCase))
        ?? throw new EngineException($"{Model.Shape.Name} has no voice '{voiceId}'. Choose another voice in the character's settings.");

    private async Task<(SpeechAudio Sample, string Text)> GetSampleAsync(string voiceId, CancellationToken ct)
    {
        lock (_voices)
        {
            if (_samples.TryGetValue(voiceId, out var known))
            {
                return known;
            }
        }

        var voice = FindShipped(voiceId);
        try
        {
            var sample = (await Task.Run(() => WavFile.Read(Path.Combine(samplesFolder, $"{voice.Id}.wav")), ct).ConfigureAwait(false), voice.Text);
            lock (_voices)
            {
                _samples[voice.Id] = sample;
            }

            return sample;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new EngineException($"The voice '{voice.Name}' that comes with Sarunio is missing or damaged. Install Sarunio again.", e);
        }
    }

    /// <param name="sample">The voice to copy.</param>
    /// <param name="language">Instead of that of the conversation.</param>
    private Task<SpeechAudio> SpeakAsync(string task, string text, (SpeechAudio Sample, string Text)? sample, IReadOnlyList<(string Name, string Value)> settings, CancellationToken ct, string? language = null)
    {
        var shape = Model.Shape;
        void Fill(nint request)
        {
            var failure = $"{shape.Name} could not take this sentence.";
            AudioLibrary.Check(AudioLibrary.RequestSetText(request, text, null), failure);
            if ((language ?? _language) is { } code && shape.FindLanguage(code) is { } name)
            {
                AudioLibrary.Check(AudioLibrary.RequestSetTextLanguage(request, name), failure);
                settings = shape.Request.ContainsKey("language") ? [.. settings, ("language", name)] : settings;
            }

            if (sample is { } voice)
            {
                unsafe
                {
                    fixed (float* samples = voice.Sample.Samples)
                    {
                        AudioLibrary.Check(AudioLibrary.RequestSetVoiceAudio(request, samples, (nuint)voice.Sample.Samples.Length, voice.Sample.SampleRate, 1),
                            $"{shape.Name} could not take the voice sample.");
                    }
                }

                settings = _habits.SampleText is { } words ? [.. settings, (words, voice.Text)] : settings;
            }

            foreach (var (setting, value) in settings)
            {
                AudioLibrary.Check(AudioLibrary.RequestSetOption(request, setting, value), $"{shape.Name} could not take the setting '{setting}'.");
            }
        }

        return Model.RunAsync(task, Fill, Read, $"{shape.Name} could not say this sentence.", ct);
    }

    private SpeechAudio Read(nint result)
    {
        AudioLibrary.Check(AudioLibrary.ResultAudio(result, out var samples, out var frames, out var rate, out var channels), $"{Model.Shape.Name} made no sound.");
        var mono = new float[(int)frames];
        unsafe
        {
            var all = new ReadOnlySpan<float>((void*)samples, checked((int)frames * channels));
            for (var i = 0; i < mono.Length; i++)
            {
                mono[i] = all[i * channels];
            }
        }

        SampleRate = rate;
        return new SpeechAudio(mono, rate);
    }
}
