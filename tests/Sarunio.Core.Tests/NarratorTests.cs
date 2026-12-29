using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Models;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

public sealed class NarratorTests
{
    private static readonly Character Mira = new() { Id = "mira", Name = "Mira", Voice = new CharacterVoice { VoiceId = "anna" } };

    private static readonly VoiceInfo[] Voices =
    [
        new("anna", "Anna", "en-US", VoiceGender.Female), new("li", "Li", "zh-CN", VoiceGender.Male), new("tom", "Tom", "en-GB", VoiceGender.Male), new("bea", "Bea", "en-US", VoiceGender.Female),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void ACharactersChoice_CountsBeforeTheSettings()
    {
        var settings = new AppSettings();
        Assert.Equal(NarratorKind.Nobody, NarratorVoice.Of(settings, Mira).Kind);

        // As it was before the voice could be chosen.
        settings = settings with { ReadsNarration = true };
        Assert.Equal(NarratorKind.Unlike, NarratorVoice.Of(settings, Mira).Kind);

        settings = settings with { Narrator = NarratorVoice.Choose(Voices[2]) };
        Assert.Equal("tom", NarratorVoice.Of(settings, Mira).VoiceId);
        Assert.Equal(NarratorKind.Same, NarratorVoice.Of(settings, Mira with { Narrator = NarratorVoice.Same }).Kind);
        Assert.Equal(NarratorKind.Nobody, NarratorVoice.Of(settings, Mira with { Narrator = NarratorVoice.Nobody }).Kind);

        // Only written for everyone, but not for her.
        Assert.Equal(NarratorKind.Same, NarratorVoice.Of(settings with { ReadsNarration = false }, Mira with { Narrator = NarratorVoice.Same }).Kind);
    }

    [Fact]
    public void Narrator_IsFoundAmongTheVoicesOfTheModel()
    {
        Assert.Null(NarratorVoice.Nobody.FindId("anna", Voices));
        Assert.Equal("anna", NarratorVoice.Same.FindId("anna", Voices));
        Assert.Equal("tom", NarratorVoice.Unlike.FindId("anna", Voices, "en"));
        Assert.Equal("bea", NarratorVoice.Choose(Voices[3]).FindId("anna", Voices, "en"));

        // The user may want the character's voice by its name, too.
        Assert.Equal("anna", NarratorVoice.Choose(Voices[0]).FindId("anna", Voices, "en"));
    }

    /// <summary>Somebody else may show it, for example the face of a character in a game.</summary>
    [Fact]
    public async Task Mood_IsKnown_AlsoWhenTheVoiceCannotFollowIt()
    {
        var lines = await ReadAloud.LinesAsync(new[] { "Hello. [cross] *Tom frowns.* Go away." }.ToAsyncEnumerable(), "v", "n", manner: null, ct: Ct).ToListAsync(Ct);
        Assert.Equal([("Hello.", null), ("Tom frowns.", null), ("Go away.", "cross")], lines.Select(l => (l.Text, l.Mood)));
        Assert.All(lines, l => Assert.Null(l.Manner));
    }

    /// <summary>Everybody can have another voice model, and only the character's is loaded.</summary>
    [Fact]
    public void AVoiceOfAnotherModel_GetsAStandInOfTheSameGender()
    {
        var woman = NarratorVoice.Choose(new VoiceInfo("emma", "Emma", "en-GB", VoiceGender.Female));
        Assert.Equal("bea", woman.FindId("anna", Voices, "en"));
        Assert.Equal("anna", woman.FindId("tom", Voices, "en"));
        Assert.Equal("li", NarratorVoice.Choose(new VoiceInfo("x", "X", "", VoiceGender.Male)).FindId("tom", Voices, "en"));

        // Nothing is known about it, or there is none: one unlike the character.
        Assert.Equal("tom", NarratorVoice.Choose(new VoiceInfo("x", "X", "")).FindId("anna", Voices, "en"));
        Assert.Equal("li", woman.FindId("anna", [Voices[0], Voices[1]], "en"));

        // An engine with a voice made for narrating is asked for it first, but not against the wish.
        VoiceInfo[] made = [new("woman", "Woman", "", VoiceGender.Female), new("narrator", "Narrator", "", VoiceGender.Male), new("man", "Man", "", VoiceGender.Male)];
        Assert.Equal("woman", woman.FindId("man", made, "en"));
        Assert.Equal("narrator", NarratorVoice.Choose(Voices[2]).FindId("woman", made, "en"));
    }

    [Fact]
    public async Task InAScene_EachCanHaveTheirOwn_AndOthersVoicesAreLeftAlone()
    {
        using var files = new TestModelFiles();
        var library = await ModelLibrary.LoadAsync(files.PathOf("data"), BackendRegistry.Discover(AppContext.BaseDirectory), Ct);
        var model = await library.AddAsync(files.WriteOnnx("voice.onnx", "tokens", "style", "speed"), ct: Ct);
        Character With(string id, string voice, NarratorVoice? narrator = null) => new() { Id = id, Name = id, Narrator = narrator, Voice = new CharacterVoice { ModelId = model.Id, VoiceId = voice } };
        Character[] members = [With("a", "anna"), With("b", "tom", NarratorVoice.Same), With("c", "li", NarratorVoice.Nobody)];
        var cast = Cast.Of(new Scene { Id = "scene:test", CharacterIds = [.. members.Select(m => m.Id)], Setting = "A tavern." }, members);
        var settings = new AppSettings { ReadsNarration = true };
        var voices = CastVoices.Prepare(cast, model, new Engine(), id => files.PathOf(id), "en", member => NarratorVoice.Of(settings, member));

        // Unlike the first would be Tom, but he is in the scene.
        Assert.Equal(["bea", "tom", null], cast.Members.Select(m => voices.ByMember[m.Id].NarratorId));
        Assert.All(CastVoices.Prepare(cast, model, new Engine(), id => files.PathOf(id), "en").ByMember.Values, v => Assert.Null(v.NarratorId));
    }

    [Fact]
    public async Task Moods_ReachTheNarration_OnlyWhenWanted()
    {
        const string Reply = "*It is late.* Hello. [tense] *The door creaks.* Wait. *[sad] The candle goes out.* Oh no.";
        async Task<List<(string Voice, string? Manner)>> ReadAsync(string? manner, bool follows) =>
            await ReadAloud.LinesAsync(new[] { Reply }.ToAsyncEnumerable(), "v", "n", manner, follows, ct: Ct).Select(l => (l.VoiceId, l.Manner)).ToListAsync(Ct);
        const string Calm = ReadAloud.NarratorManner;
        Assert.Equal([("n", Calm), ("v", null), ("n", Calm), ("v", "Tense."), ("n", Calm), ("v", "Sad.")], await ReadAsync("", false));
        Assert.Equal([("n", Calm), ("v", null), ("n", Calm + " Tense."), ("v", "Tense."), ("n", Calm + " Sad."), ("v", "Sad.")], await ReadAsync("", true));
        Assert.All(await ReadAsync(null, true), l => Assert.Null(l.Manner));

        var sample = await ReadAloud.Narrate("[tense] *The lights go out.*", "n", followsManner: true, followsMood: true).ToListAsync(Ct);
        Assert.Equal([("n", "The lights go out.", Calm + " Tense.")], sample.Select(l => (l.VoiceId, l.Text, l.Manner!)));
    }

    [Fact]
    public async Task Voices_AreListed_WithoutLoadingAModel()
    {
        using var files = new TestModelFiles();
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(files.PathOf("data"), backends, Ct);
        await library.AddAsync(files.WriteOnnx("voice1.onnx", "tokens", "style", "speed"), ct: Ct);
        await library.AddAsync(files.WriteOnnx("voice2.onnx", "tokens", "style", "speed"), ct: Ct);
        var voices = VoiceSelection.ListAll(library.Entries, backends, "fr");

        // Both models have the same voices, so each is there once.
        Assert.All(voices, v => Assert.Equal("voice1", v.Model.Id));
        Assert.Equal(voices.Count, voices.DistinctBy(v => v.Voice.Id).Count());
        Assert.Contains(voices, v => v.Voice is { Id: "bm_george", Gender: VoiceGender.Male });
        Assert.StartsWith("fr", voices[0].Voice.Language);
    }

    [Fact]
    public async Task Choice_SurvivesTheDisk_AndACardForOthers()
    {
        using var files = new TestModelFiles();
        var tom = NarratorVoice.Choose(Voices[2]);
        await AppSettings.UpdateAsync(files.PathOf("data"), s => s with { ReadsNarration = true, Narrator = tom, NarratorFollowsMood = true }, Ct);
        var settings = await AppSettings.LoadAsync(files.PathOf("data"), Ct);
        Assert.Equal((tom, true), (settings.Narrator, settings.NarratorFollowsMood));
        Assert.Equal(NarratorVoice.Same, TavernCard.Read(TavernCard.Write(Mira with { Narrator = NarratorVoice.Same }, null)).Character.Narrator);
        Assert.Null(TavernCard.Read(TavernCard.Write(Mira, null)).Character.Narrator);
    }

    private sealed class Engine : ITextToSpeech
    {
        public IReadOnlyList<VoiceInfo> Voices => NarratorTests.Voices;

        public int SampleRate => 1000;

        public Task LoadAsync(string modelPath, CancellationToken ct) => Task.CompletedTask;

        public Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
