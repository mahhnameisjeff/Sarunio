using System.Text;
using Sarunio.Backends.AudioCpp;
using Sarunio.Backends.Kokoro;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

/// <summary>Models for audio.cpp: what their files say, and what the app makes of it.</summary>
public sealed class AudioModelTests : IDisposable
{
    private readonly TestModelFiles _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private static AudioModelShape Shape(string family, string rest = "", string kind = "") => AudioModelShape.Parse($$"""{"family":"{{family}}"{{(rest.Length > 0 ? "," : "")}}{{rest}}}""", kind)!;

    private Task<ModelFileInfo> InspectAsync(string? description, string? config = null)
    {
        var values = new Dictionary<string, object> { ["general.architecture"] = "audiocpp", ["audiocpp.model_spec.family"] = "some_family" };
        if (description is not null)
        {
            values["audiocpp.model_spec.json"] = description;
        }

        if (config is not null)
        {
            // As in the real files: all of them in one piece, and where each begins.
            var (first, second) = ("""{"x":1}"""u8.ToArray(), Encoding.UTF8.GetBytes(config));
            values["audiocpp.embedded_files.names"] = new[] { "vocab.json", "config.json" };
            values["audiocpp.embedded_files.offsets"] = new long[] { 0, first.Length, first.Length + second.Length };
            values["audiocpp.embedded_files.data"] = first.Concat(second).ToArray();
        }

        return ModelFileInspector.InspectAsync(_files.WriteGguf("audio.gguf", values, ("some.weight", [4, 4], 16)), Ct);
    }

    [Fact]
    public async Task Files_SayThemselvesWhatTheyAreFor()
    {
        var voice = await InspectAsync("""{"family":"new_tts","display_name":"New TTS","tasks":["tts","clone"]}""");
        Assert.Equal((ModelRole.Tts, "New TTS", null), (voice.Role, voice.Family, voice.Problem));
        Assert.Equal((true, false), (new VoiceBackend().CanLoad(voice), new HearingBackend().CanLoad(voice)));

        var ears = await InspectAsync("""{"family":"new_asr","tasks":["asr","align"]}""");
        Assert.Equal((ModelRole.Stt, "new_asr"), (ears.Role, ears.Family));
        Assert.Equal((false, true), (new VoiceBackend().CanLoad(ears), new HearingBackend().CanLoad(ears)));

        var music = await InspectAsync("""{"family":"music","tasks":["gen"]}""");
        Assert.Null(music.Role);
        Assert.Contains("neither speaks nor writes down speech", music.Problem);
        Assert.Contains("does not say", (await InspectAsync(null)).Problem);
        Assert.Contains("does not say", (await InspectAsync("[1")).Problem);
    }

    [Theory]
    [InlineData("""{"tts_model_type":"custom_voice"}""", "custom_voice")]
    [InlineData("""{"tts_model_type":5}""", "")]
    [InlineData("""{"other":""", "")]
    [InlineData(null, "")]
    public async Task ModelsOfOneFamily_AreToldApartByTheirOwnConfig(string? config, string kind) =>
        Assert.Equal(kind, (await InspectAsync("""{"family":"qwen3_tts","tasks":["tts"]}""", config)).Audio!.Kind);

    [Fact]
    public void Languages_AreFoundInEverySpelling()
    {
        var shape = Shape("a", """
            "languages":["en-us","German","lav","nb","auto"],"options":{"request":[{"name":"language","type":"enum","values":["Chinese"]},{"name":"voice_id","values":["a","b"],"default":"a"},{"type":"int"}]}
            """);
        Assert.Equal(["en-us", "German", "lav", "nb", "Chinese", null], new[] { "en", "de", "lv", "no", "zh", "fr" }.Select(shape.FindLanguage));
        Assert.True(shape.Knows("lv"));
        Assert.False(shape.Knows("fr"));
        Assert.Equal(["a", "b"], shape.Voices);
        Assert.Equal(("a", 2), (shape.Request["voice_id"].Default, shape.Request.Count));

        // Whoever knows very many does not list them.
        Assert.True(Shape("b", "\"languages\":[\"auto\",\"50+ languages\"]").Knows("fr"));
        Assert.Null(AudioModelShape.Parse("{}"));
        Assert.Null(AudioModelShape.Parse(null));
    }

    [Theory]
    [InlineData("new_tts", "", "None", "Setting", true)]
    [InlineData("new_tts", "style", "Setting", "Setting", true)]
    [InlineData("omnivoice", "style", "None", "None", true)]
    [InlineData("voxcpm2", "", "Brackets", "Brackets", true)]
    [InlineData("qwen3_tts:base", "style", "None", "None", true)]
    [InlineData("qwen3_tts:custom_voice", "style", "Setting", "None", false)]
    [InlineData("qwen3_tts:voice_design", "style", "Setting", "None", false)]
    public void Habits_ComeFromTheFile_AndFromTheTable(string model, string abilities, string mood, string design, bool copies)
    {
        var habits = VoiceHabits.Of(Shape(model.Split(':')[0], $$"""
            "tasks":["tts","clone","design"],"capabilities":{"tts":["{{abilities}}_control"],"clone":["speaker_reference"]},"options":{"request":[{"name":"instruct"},{"name":"voice_id","values":["ryan"]}]}
            """, model.Contains(':') ? model.Split(':')[1] : ""));
        Assert.Equal((mood, design, copies), (habits.Mood.ToString(), habits.Design.ToString(), habits.Copies));
        Assert.Equal(model is "qwen3_tts:base" or "qwen3_tts:voice_design" ? [] : ["ryan"], habits.Voices);
    }

    [Fact]
    public void AVoiceSample_GoesWhereTheModelTakesIt()
    {
        Assert.True(Shape("a", "\"capabilities\":{\"tts\":[\"speaker_reference\"]}").SpeaksLikeSample);
        Assert.False(Shape("a", "\"capabilities\":{\"clone\":[\"speaker_reference\"]}").SpeaksLikeSample);
        Assert.Equal((true, "reference_text"), VoiceHabits.Of(Shape("a", "\"capabilities\":{\"tts\":[\"speaker_reference\"]},\"options\":{\"request\":[{\"name\":\"reference_text\"}]}")) is var habits ? (habits.Copies, habits.SampleText) : default);
    }

    [Theory]
    [InlineData("a warm, teasing tone", "warm")]
    [InlineData("Whispers, tense", "whispering")]
    [InlineData("furious", null)]
    [InlineData("scared", "frightened")]
    [InlineData("delighted", "cheerful")]
    [InlineData("", null)]
    public void MoodWords_AreTheClosestTheModelKnows(string mood, string? expected) =>
        Assert.Equal(expected, VoiceHabits.Of(Shape("libra_tts", "\"tasks\":[\"tts\"]")).FindMoodWord(mood));

    [Theory]
    [InlineData("Warm, teasing.", "<|emotion:affection|>")]
    [InlineData("Teasing, warm.", "<|emotion:amusement|>")]
    [InlineData("Tense, whispering.", "<|emotion:fear|><|style:whispering|>")]
    [InlineData("Deadpan, amused.", "<|emotion:amusement|><|prosody:expressive_low|>")]
    [InlineData("Warm and slow. Sharp, urgent.", "<|emotion:anger|><|prosody:speed_fast|>")]
    [InlineData("Slow and gravelly.", "<|prosody:speed_slow|>")]
    [InlineData("Sobs quietly.", "<|emotion:sadness|><|prosody:expressive_low|>")]
    [InlineData("Unreadable.", "")]
    [InlineData("", "")]
    public void Marks_AreTheClosestToTheMood_AndTheMomentCountsMore(string mood, string expected) => Assert.Equal(expected, VoiceMarks.WriteMood(mood));

    [Fact]
    public void Sounds_AreWrittenForEachFamily()
    {
        const string Text = "[laugh] You did what? [sigh]";
        Assert.Equal("<|sfx:laughter|>Haha, You did what? <|sfx:sigh|>Haah.", VoiceMarks.WriteSounds("higgs_audio_tts", Text));
        Assert.Equal("(laugh) You did what? (sigh)", VoiceMarks.WriteSounds("breeze_tts", Text));
        Assert.Equal((Text, 0), (VoiceMarks.WriteSounds("chatterbox", Text), VoiceMarks.SoundsOf("chatterbox").Count));

        // As their files describe them.
        var shipped = SampleVoices.Load(SampleVoices.DefaultFolder);
        var higgs = shipped.Describe(Shape("higgs_audio_tts", "\"tasks\":[\"tts\",\"clone\"],\"capabilities\":{\"clone\":[\"speaker_reference\"]},\"options\":{\"request\":[{\"name\":\"reference_text\"}]}"));
        var breeze = shipped.Describe(Shape("breeze_tts", "\"tasks\":[\"tts\",\"clone\",\"design\"],\"capabilities\":{\"design\":[\"voice_design\"],\"tts\":[\"style_control\"],\"clone\":[\"speaker_reference\"]},\"options\":{\"request\":[{\"name\":\"instruct\"},{\"name\":\"reference_text\"}]}"));
        Assert.Equal((true, true, false), (higgs.FollowsManner, higgs.CopiesVoices, higgs.DesignsVoices));
        Assert.Equal((true, true, true), (breeze.FollowsManner, breeze.CopiesVoices, breeze.DesignsVoices));
        Assert.All(new[] { higgs, breeze }, v => Assert.True(v.Sounds.Contains(VoiceSound.Laugh) && v.Sounds.Contains(VoiceSound.Sigh)));
        Assert.Empty(shipped.Describe(Shape("voxcpm2", "\"tasks\":[\"tts\"]")).Sounds);
    }

    [Fact]
    public void ShippedVoices_AreAllThere_AndGoodToCopy()
    {
        var shipped = SampleVoices.Load(SampleVoices.DefaultFolder);
        Assert.Contains(shipped.Samples, s => s.Id == VoiceSelection.NarratorId);
        Assert.True(shipped.Samples.Count(s => s.Gender == VoiceGender.Female) >= 3 && shipped.Samples.Count(s => s.Gender == VoiceGender.Male) >= 3);
        Assert.Equal(shipped.Samples.Count, shipped.Samples.Select(s => s.Id).Distinct().Count());
        Assert.All(shipped.Samples, s =>
        {
            var audio = WavFile.Read(Path.Combine(SampleVoices.DefaultFolder, $"{s.Id}.wav"));
            Assert.Equal(24_000, audio.SampleRate);
            Assert.InRange(audio.Duration.TotalSeconds, 3, 10);
            Assert.InRange(audio.Samples.Max(Math.Abs), 0.3f, 0.95f);
            Assert.True(s.Text.Length > 20 && s.Description.Length > 10);
        });
        Assert.Throws<EngineException>(() => SampleVoices.Load(_files.Folder));
    }

    [Fact]
    public void Voices_AreItsOwn_OrThoseThatShip()
    {
        var shipped = SampleVoices.Load(SampleVoices.DefaultFolder);
        IReadOnlyList<VoiceInfo> List(AudioModelShape shape) => shipped.Describe(shape).Voices;
        const string Options = "\"tasks\":[\"tts\"],\"languages\":[\"en\",\"pt\",\"zh\"],\"options\":{\"request\":[{\"name\":\"voice_id\",\"values\":[";

        var qwen = List(Shape("qwen3_tts", Options + "\"serena\",\"ryan\"]}]}", "custom_voice"));
        Assert.Equal([("ryan", "Ryan", "en-US"), ("serena", "Serena", "zh-CN")], qwen.Select(v => (v.Id, v.Name, v.Language)));

        // Of a model nobody has heard of, the ids tell what they can.
        var others = List(Shape("new_tts", Options + "\"pt_female\",\"M1\",\"casual_man\",\"river\"]}]}"));
        Assert.Equal([("M1", "", VoiceGender.Male), ("casual_man", "", VoiceGender.Male), ("river", "", null), ("pt_female", "pt", VoiceGender.Female)], others.Select(v => (v.Id, v.Language, v.Gender)));

        Assert.Equal(shipped.Samples.Select(s => s.Id), List(Shape("new_tts", "\"tasks\":[\"tts\",\"clone\"]")).Select(v => v.Id));
        Assert.Equal("default", Assert.Single(List(Shape("new_tts", "\"tasks\":[\"tts\"]"))).Id);

        // Only a model that speaks with a sample can keep the voice it made.
        (bool, bool, bool) Abilities(string family) => shipped.Describe(Shape(family, "\"tasks\":[\"tts\",\"clone\"]")) is var i ? (i.FollowsManner, i.CopiesVoices, i.DesignsVoices) : default;
        Assert.Equal(((true, true, true), (true, true, false), (false, true, false)), (Abilities("voxcpm2"), Abilities("cosyvoice3"), Abilities("new_tts")));
        var described = shipped.Describe(Shape("qwen3_tts", "\"tasks\":[\"tts\",\"clone\"]", "voice_design"));
        Assert.Equal((true, false, false), (described.FollowsManner, described.CopiesVoices, described.DesignsVoices));
    }

    [Fact]
    public void Hearing_SendsOnlyWhatTheModelTakes()
    {
        var shape = Shape("new_asr", """
            "tasks":["asr"],"languages":["English","Latvian"],"options":{"request":[{"name":"language"},{"name":"audio_chunk_mode","values":["none","fixed","vad"]}]}
            """);
        const int Second = SpeechFormat.SampleRate;
        Assert.Equal([("audio_chunk_mode", "none"), ("language", "Latvian")], HearingEngine.ListSettings(shape, "lv", 5 * Second));
        Assert.Equal([("audio_chunk_mode", "fixed")], HearingEngine.ListSettings(shape, Languages.Automatic, 40 * Second));
        Assert.Equal([("audio_chunk_mode", "none")], HearingEngine.ListSettings(shape, "fr", Second));
        Assert.Empty(HearingEngine.ListSettings(Shape("new_asr", "\"languages\":[\"en\"]"), "en", Second));
    }

    [Fact]
    public async Task Kokoro_IsKnownInEveryBuild_ButNotItsSmallRelatives()
    {
        foreach (var (text, isKokoro) in new[] { ("tokens", true), ("input_ids", true), ("phonemes", false) })
        {
            Assert.Equal(isKokoro, new KokoroBackend().CanLoad(await ModelFileInspector.InspectAsync(_files.WriteOnnx("voice.onnx", text, "style", "speed"), Ct)));
        }

        await using var engine = new KokoroBackend().CreateEngine();
        Assert.Contains("too small", (await Assert.ThrowsAsync<EngineException>(() => engine.LoadAsync(_files.PathOf("voice.onnx"), Ct))).Message);
    }
}
