using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Core.Characters;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

public class ReplyMoodTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <returns>Each sentence as it is spoken, with the tone of voice the speaker gets for it.</returns>
    private static async Task<List<string>> FollowAsync(params string[] sentences)
    {
        var mood = new ReplyMood();
        var heard = new List<string>();
        await foreach (var sentence in mood.FollowAsync(sentences.ToAsyncEnumerable(), Ct))
        {
            heard.Add($"{mood.Mood}: {sentence}");
        }

        return heard;
    }

    [Fact]
    public async Task Moods_AreTakenOffSentences_AndCountFromWhereTheyStand() => Assert.Equal(
        [": Well.", "warm, teasing: Oh, it's you.", "warm, teasing: Sit.", "tense: Quiet.", "tense: Listen.", "scared: Run!"],
        await FollowAsync("Well.", "[warm, teasing] Oh, it's you.", "Sit.", " [tense]  Quiet.", "Listen. [scared]", "Run!"));

    [Fact]
    public async Task OnlyMoods_AreTakenOff() =>
        Assert.Equal([": See [1] and [2024].", ": [a very long bracket that goes on and on and on and on and on and on and on and on and on and on] Yes."],
            await FollowAsync("See [1] and [2024].", "[a very long bracket that goes on and on and on and on and on and on and on and on and on and on] Yes."));

    [Theory]
    [InlineData("[warm, teasing] Oh, it's you. [tense] Wait.", false, "Oh, it's you. Wait.")]
    [InlineData("  [bored]  Fine.", false, "Fine.")]
    [InlineData("Fine. [sca", true, "Fine.")]
    [InlineData("Fine. [sca", false, "Fine. [sca")]
    [InlineData("[bored]", false, "")]
    public void Remove_ShowsTheReplyAsTheUserSeesIt(string text, bool isWriting, string expected) => Assert.Equal(expected, ReplyMood.Remove(text, isWriting));

    [Fact]
    public void Combine_JoinsMannerAndMood()
    {
        Assert.Equal("Slow and gravelly. Happy.", ReplyMood.Combine(" slow and gravelly. ", "happy"));
        Assert.Equal("Happy.", ReplyMood.Combine(null, "happy"));
        Assert.Null(ReplyMood.Combine(" ", null));
    }

    [Fact]
    public void Prompt_AsksForAMood_OnlyWhenTheVoiceFollowsOne()
    {
        var mira = new Character { Id = "mira", Name = "Mira" };
        Assert.Contains("square brackets", PromptBuilder.BuildInstructions(mira, "Peter", [], "", givesMoods: true));
        Assert.DoesNotContain("square brackets", PromptBuilder.BuildInstructions(mira, "Peter", [], "", makesSounds: true));
        Assert.DoesNotContain("[laughs]", PromptBuilder.BuildInstructions(mira, "Peter", [], "", givesMoods: true));
        Assert.Contains("Where Mira really laughs or sighs out loud, write [laughs]", PromptBuilder.BuildInstructions(mira, "Peter", [], "", givesMoods: true, makesSounds: true));

        var cast = Cast.Of(new Scene { Id = "scene:test", CharacterIds = ["mira", "tom"], Setting = "" }, [mira, mira with { Id = "tom", Name = "Tom" }]);
        Assert.DoesNotContain("[laughs]", PromptBuilder.BuildSceneInstructions(cast, "Peter", [], "", givesMoods: true));
        Assert.Contains("Where somebody really laughs", PromptBuilder.BuildSceneInstructions(cast, "Peter", [], "", givesMoods: true, makesSounds: true));
    }

    /// <summary>Written as a 9B wrote them, for a voice that only laughs and sighs.</summary>
    [Theory]
    [InlineData("[amused] Oh no. [laughs] You did what?", "amused: Oh no.|amused: [laugh] You did what?")]
    [InlineData("[laughs softly] Well, at least you tried.", ": [laugh] Well, at least you tried.")]
    [InlineData("[laughs, surprised] Oh my goodness!", "surprised: [laugh] Oh my goodness!")]
    [InlineData("[sighs] [quiet, gentle] Come here.", "quiet, gentle: [sigh] Come here.")]
    [InlineData("[dry] Fine, [sighs heavily] you can stay.", "dry: Fine, [sigh] you can stay.")]
    [InlineData("[calm] He likes the travel books. [laughs]", "calm: He likes the travel books.|calm: [laugh]")]
    [InlineData("[coughs] Excuse me.", "coughs: Excuse me.")]
    [InlineData("[not laughing] Stop it.", "not laughing: Stop it.")]
    [InlineData("See [1], [warm] friend.", ": See [1], friend.")]
    public async Task Sounds_StayInTheSentence_WhenTheVoiceMakesThem(string reply, string expected)
    {
        var lines = await ReadAloud.LinesAsync(new[] { reply }.ToAsyncEnumerable(), "v", null, "", sounds: [VoiceSound.Laugh, VoiceSound.Sigh], ct: Ct).ToListAsync(Ct);
        Assert.Equal(expected, string.Join('|', lines.Select(l => $"{l.Mood}: {l.Text}")));
        Assert.All(lines, l => Assert.DoesNotContain("laugh]", ReplyMood.Remove(l.Text)));

        // Any other voice would read the mark out.
        lines = await ReadAloud.LinesAsync(new[] { reply }.ToAsyncEnumerable(), "v", null, "", ct: Ct).ToListAsync(Ct);
        Assert.All(lines, l => Assert.Equal(ReplyMood.Remove(l.Text), l.Text));
    }

    [Theory]
    [InlineData("chuckles", VoiceSound.Laugh)]
    [InlineData("a nervous laugh", VoiceSound.Laugh)]
    [InlineData("tired sigh", VoiceSound.Sigh)]
    [InlineData("clears her throat", VoiceSound.ClearThroat)]
    [InlineData("coughs", VoiceSound.Cough)]
    [InlineData("sobs quietly", null)]
    [InlineData("almost laughing", null)]
    [InlineData("she laughs at his hat", null)]
    [InlineData("warm", null)]
    public void Sounds_AreKnownByManyNames(string words, VoiceSound? expected) => Assert.Equal(expected, VoiceSounds.Find(words));

    [Fact]
    public void Sounds_AreWrittenTheWayAVoiceWantsThem()
    {
        Assert.All(Enum.GetValues<VoiceSound>(), sound => Assert.Equal($"Oh, <{sound}> no.", VoiceSounds.Replace($"Oh, {VoiceSounds.MarkOf(sound)} no.", (s, goesOn) => goesOn ? $"<{s}> " : "")));
        Assert.Equal("Oh. Laugh!", VoiceSounds.Replace("Oh. [laugh]", (s, goesOn) => goesOn ? "" : $"{s}!"));
        Assert.Equal("See [1] and [warm].", VoiceSounds.Replace("See [1] and [warm].", (_, _) => "?"));
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(0.7)]
    [InlineData(1.0)]
    public void Speed_StretchesTheSound_AndKeepsItsPitch(double speed)
    {
        const int Rate = 16_000;
        float[] tone = [.. Enumerable.Range(0, Rate * 2).Select(i => MathF.Sin(2 * MathF.PI * 200 * i / Rate) * 0.5f)];
        var stretched = Voice.TimeStretch.Apply(new Voice.SpeechAudio(tone, Rate), speed).Samples;

        Assert.Equal(tone.Length / speed, stretched.Length, tone.Length * 0.01);
        var crossings = Enumerable.Range(1, stretched.Length - 2 * (Rate / 25)).Count(i => stretched[i - 1] < 0 && stretched[i] >= 0);
        Assert.Equal(200.0 * (stretched.Length - (2 * (Rate / 25))) / Rate, crossings, 200 * 0.05 * stretched.Length / Rate);
        Assert.InRange(stretched.Skip(Rate / 10).Take(Rate).Max(), 0.45f, 0.55f);
    }

    [Fact]
    public void Advice_ExplainsWhatDoesNotFitTogether()
    {
        var qwen = new LoadedVoiceModel(new ModelEntry { Id = "qwen", Role = ModelRole.Tts, Backend = "audio.cpp", Source = new ModelSource { Kind = ModelSourceKind.File } }, new FakeVoice(["en-US", "zh-CN"])) { UsesGpu = true };
        var kokoro = new LoadedVoiceModel(new ModelEntry { Id = "kokoro", Role = ModelRole.Tts, Backend = "kokoro", Source = new ModelSource { Kind = ModelSourceKind.File } }, new FakeVoice(["en-US"]));
        // The real numbers of a model with 2 and one with 4 billion parameters. One that does not tell gets the benefit of the doubt.
        static ChatModelShape Shape(long parameters) => new([new ChatModelLayer(1, 1)], 1, 1, 2048, 8192, 8, 8192) { ParameterCount = parameters };
        var chat = new LoadedChatModel(new ModelEntry { Id = "satyr", Role = ModelRole.Chat, Backend = "llama-server", Source = new ModelSource { Kind = ModelSourceKind.File } }, null!, new FitEstimate(FitLevel.Green, 1, 1));
        Assert.True(ModelAdvice.KnowsWhenToSendPictures(chat));
        Assert.False(ModelAdvice.KnowsWhenToSendPictures(chat with { Shape = Shape(1_881_825_088) }));
        Assert.True(ModelAdvice.KnowsWhenToSendPictures(chat with { Shape = Shape(4_205_751_296) }));
        Assert.True(ModelAdvice.KnowsWhenToSendPictures(chat with { Shape = Shape(0) }));

        var full = new LoadedChatModel(new ModelEntry { Id = "satyr", Role = ModelRole.Chat, Backend = "llama-server", Source = new ModelSource { Kind = ModelSourceKind.File } }, null!, new FitEstimate(FitLevel.Green, 1, 1) { ContextSize = 8192 });
        var reduced = full with { Fit = full.Fit with { ContextSize = 4096 }, ReducedFrom = 8192 };

        Assert.Empty(ModelAdvice.Check("Mira", "en", qwen, full, true));
        Assert.Empty(ModelAdvice.Check("Mira", "auto", kokoro, reduced, true));
        foreach (var choosesModels in new[] { true, false })
        {
            var (language, memory) = (Assert.Single(ModelAdvice.Check("Mira", "lv", qwen, full, choosesModels)), Assert.Single(ModelAdvice.Check("Mira", "en", qwen, reduced, choosesModels)));
            Assert.Contains("cannot speak Latvian", language);
            Assert.Contains("about 50% as much", memory);
            Assert.Equal(choosesModels, language.Contains(qwen.Entry.Id));
            Assert.Equal(choosesModels, memory.Contains(full.Entry.Id));
        }

        var ears = new LoadedSpeechModel(new ModelEntry { Id = "quick-ears", Role = ModelRole.Stt, Backend = "audio.cpp", Source = new ModelSource { Kind = ModelSourceKind.File } }, new EnglishEars(), true);
        Assert.Empty(ModelAdvice.Check("Mira", "en", qwen, full, true, ears));
        Assert.Contains("quick-ears does not know Chinese", Assert.Single(ModelAdvice.Check("Mira", "zh", qwen, full, true, ears)));
        Assert.DoesNotContain("quick-ears", Assert.Single(ModelAdvice.Check("Mira", "zh", qwen, full, false, ears)));

        Assert.Contains("chat model big", ModelAdvice.DescribeForgottenMoods("Mira", "big"));
        Assert.DoesNotContain("model", ModelAdvice.DescribeForgottenMoods("Mira", null));

        Assert.False(ModelAdvice.ForgetsMoods([false, false, true]));
        Assert.False(ModelAdvice.ForgetsMoods([true, true, false, true, false]));
        Assert.True(ModelAdvice.ForgetsMoods([true, false, true, false, false]));
    }

    private sealed class EnglishEars : Speech.ISpeechToText
    {
        public bool Understands(string language) => language == "en";

        public Task LoadAsync(string modelPath, bool useGpu, CancellationToken ct) => Task.CompletedTask;

        public Task<Speech.Transcript> TranscribeAsync(ReadOnlyMemory<float> pcm16kMono, string language, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeVoice(string[] languages) : Voice.ITextToSpeech
    {
        public IReadOnlyList<Voice.VoiceInfo> Voices { get; } = [.. languages.Select(l => new Voice.VoiceInfo(l, l, l))];

        public int SampleRate => 1000;

        public Task LoadAsync(string modelPath, CancellationToken ct) => Task.CompletedTask;

        public Task<Voice.SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void NarrationReader_SeparatesWhatHappensFromWhatIsSaid_InAnyPieces()
    {
        const string Reply = "*Mira looks up.* You are late. I *never* wait, 5 * 3 is **fifteen**. *The fire crackles.*";
        foreach (var size in new[] { 1, 2, 3, 7, Reply.Length })
        {
            var reader = new NarrationReader();
            var parts = Reply.Chunk(size).Select(c => new string(c)).SelectMany(reader.Add).Concat(reader.Finish()).ToList();

            // Speech may come in several pieces; joined, it is the same.
            var joined = new List<ReplyPart>();
            foreach (var part in parts)
            {
                if (joined.Count > 0 && !part.IsNarration && !joined[^1].IsNarration)
                {
                    joined[^1] = joined[^1] with { Text = joined[^1].Text + part.Text };
                }
                else
                {
                    joined.Add(part);
                }
            }

            Assert.Equal(
                [new("Mira looks up.", true), new(" You are late. I *never* wait, 5 * 3 is **fifteen**. ", false), new("The fire crackles.", true)],
                joined);
        }

        // Without spaces, a sentence or a longer phrase is narration and a short word is stressed.
        var japanese = new NarrationReader();
        Assert.Equal([new ReplyPart("彼女は優しく微笑む。", true), new ReplyPart("それは*絶対*だめ。", false)], japanese.Add("*彼女は優しく微笑む。*それは*絶対*だめ。").Concat(japanese.Finish()));

        var open = new NarrationReader();
        Assert.Equal([new ReplyPart("Hi. ", false)], open.Add("Hi. *She turns"));
        Assert.Empty(open.Add(" away"));
        Assert.Equal([new ReplyPart("She turns away", true)], open.Finish());
    }

    [Fact]
    public void Narrator_SoundsUnlikeTheCharacter()
    {
        Voice.VoiceInfo V(string id, string language, Voice.VoiceGender? gender) => new(id, id, language, gender);
        var voices = new[] { V("anna", "en-US", Voice.VoiceGender.Female), V("bea", "en-GB", Voice.VoiceGender.Female), V("li", "zh-CN", Voice.VoiceGender.Male), V("tom", "en-US", Voice.VoiceGender.Male) };
        Assert.Equal("tom", Voice.VoiceSelection.FindNarratorId("anna", voices));
        Assert.Equal("anna", Voice.VoiceSelection.FindNarratorId("tom", voices));
        Assert.Equal("bea", Voice.VoiceSelection.FindNarratorId("anna", voices[..3]));
        Assert.Equal("anna", Voice.VoiceSelection.FindNarratorId("li", voices));
        Assert.Equal("anna", Voice.VoiceSelection.FindNarratorId(null, voices[..1]));

        // A Chinese voice speaking English gets a narrator who speaks English natively.
        Assert.Equal("anna", Voice.VoiceSelection.FindNarratorId("li", voices, "en"));
        Assert.Equal("tom", Voice.VoiceSelection.FindNarratorId("bea", voices, "en"));
        Assert.Equal("anna", Voice.VoiceSelection.FindNarratorId("li", voices, "auto"));
    }
}
