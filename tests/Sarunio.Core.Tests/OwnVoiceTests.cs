using Sarunio.Core.Characters;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

public sealed class OwnVoiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sarunio-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public OwnVoiceTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Samples_SurviveTheDisk()
    {
        var path = Path.Combine(_folder, "voice.wav");
        await WavFile.WriteAsync(path, new SpeechAudio([0f, 0.5f, -0.5f, 1f, -1f, 2f], 48_000), Ct);
        var read = WavFile.Read(path);
        Assert.Equal(48_000, read.SampleRate);
        Assert.Equal([0f, 0.5f, -0.5f, 1f, -1f, 1f], read.Samples.Select(s => MathF.Round(s, 3)));
        File.WriteAllText(path, "not a wave");
        Assert.Throws<InvalidDataException>(() => WavFile.Read(path));
    }

    [Fact]
    public async Task ACharactersOwnVoice_IsGivenToTheEngine_OnlyWhenItCanUseIt()
    {
        var mira = new Character { Id = "mira", Name = "Mira", Voice = new CharacterVoice { VoiceId = OwnVoice.Id, SampleText = "Hello there.", Description = "warm" } };
        var designer = new Designer();

        // Not made yet: the engine's first voice that is not the narrator's.
        Assert.Equal("woman", OwnVoice.Prepare(mira, designer, _folder, "en"));

        await WavFile.WriteAsync(OwnVoice.PathOf(_folder), new SpeechAudio([0.1f, 0.2f], 48_000), Ct);
        Assert.Equal("own:mira", OwnVoice.Prepare(mira, designer, _folder, "en"));
        Assert.Equal(("Mira's own voice", "Hello there.", 2), (designer.Voices[^1].Name, designer.Added!.Value.Text, designer.Added.Value.Sample.Samples.Length));

        // A voice made for the narrator is the narrator, also for a character with its own voice.
        Assert.Equal("narrator", VoiceSelection.FindNarratorId("own:mira", designer.Voices, "en"));
        Assert.Equal("woman", OwnVoice.Prepare(mira with { Voice = mira.Voice with { VoiceId = "woman" } }, designer, _folder, "en"));
    }

    [Fact]
    public async Task CharactersSavedWithTheOldLivelierSwitch_StillLoad()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "characters", "mira"));
        await File.WriteAllTextAsync(Path.Combine(_folder, "characters", "mira", "character.json"),
            """{ "id": "mira", "name": "Mira", "voice": { "engine": "kokoro", "voiceId": "af_heart", "isLivelier": true } }""", Ct);
        var mira = await new CharacterStore(_folder).LoadAsync("mira", Ct);
        Assert.Equal("af_heart", mira!.Voice!.VoiceId);
    }

    [Fact]
    public async Task ACharactersOwnVoice_WorksWithEveryEngineThatCopies_AlsoWhenItMakesNone()
    {
        var mira = new Character { Id = "mira", Name = "Mira", Voice = new CharacterVoice { VoiceId = OwnVoice.Id, SampleText = "Hello there." } };
        await WavFile.WriteAsync(OwnVoice.PathOf(_folder), new SpeechAudio([0.1f, 0.2f], 48_000), Ct);
        var (copier, plain) = (new Designer { DesignsVoices = false }, new Designer { DesignsVoices = false, CopiesVoices = false });

        Assert.Equal("own:mira", OwnVoice.Prepare(mira, copier, _folder, "lv"));
        Assert.Equal("woman", OwnVoice.Prepare(mira, plain, _folder, Speech.Languages.Automatic));
        Assert.Equal(("lv", null), (copier.Language, plain.Language));
    }

    private sealed class Designer : ITextToSpeech
    {
        private readonly List<VoiceInfo> _voices = [new("narrator", "Narrator", "", VoiceGender.Male), new("woman", "Woman", "", VoiceGender.Female)];

        public (SpeechAudio Sample, string Text)? Added { get; private set; }

        public IReadOnlyList<VoiceInfo> Voices => _voices;

        public int SampleRate => 48_000;

        public bool DesignsVoices { get; init; } = true;

        public bool CopiesVoices { get; init; } = true;

        public string? Language { get; private set; }

        public void UseLanguage(string? language) => Language = language;

        public void AddVoice(VoiceInfo voice, SpeechAudio sample, string sampleText)
        {
            _voices.Add(voice);
            Added = (sample, sampleText);
        }

        public Task LoadAsync(string modelPath, CancellationToken ct) => Task.CompletedTask;

        public Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
