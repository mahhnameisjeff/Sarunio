using Sarunio.Backends.Kokoro;
using Sarunio.Backends.Piper;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

[Collection(RealModels.Name)]
public sealed class VoiceEngineTests : IDisposable
{
    private const string PiperJson = """
        {
          "audio": { "sample_rate": 22050 }, "espeak": { "voice": "lv" }, "language": { "code": "lv_LV" }, "dataset": "aivars",
          "inference": { "noise_scale": 0.5, "length_scale": 1.2, "noise_w": 0.7 }, "num_speakers": 1, "speaker_id_map": {},
          "phoneme_id_map": { "_": [0], "^": [1], "$": [2], "a": [5], "\u0304": [6], "x": [7], "X": [8] }
        }
        """;

    private readonly TestModelFiles _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private static ModelEntry Entry(string id, string backend, ModelRole role = ModelRole.Tts) =>
        new() { Id = id, Role = role, Backend = backend, Source = new() { Kind = ModelSourceKind.File } };

    [Theory]
    [InlineData("af_heart", "Heart", "en-US", VoiceGender.Female)]
    [InlineData("bm_george", "George", "en-GB", VoiceGender.Male)]
    [InlineData("x", "X", "en-US", null)]
    public void Kokoro_DescribesVoicesFromTheirIds(string id, string name, string language, VoiceGender? gender) =>
        Assert.Equal(new VoiceInfo(id, name, language, gender), KokoroEngine.Describe(id));

    /// <summary>The voices are in the folder of the program, where an installed app may only read.</summary>
    [Fact]
    public void Kokoro_OnlyReadsItsVoices()
    {
        var file = _files.PathOf("bf_emma.npy");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "kokoro-voices", "bf_emma.npy"), file);
        var bytes = File.ReadAllBytes(file);
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            var voice = VoiceFile.Read(file);

            Assert.Equal(KokoroSymbols.Most * VoiceFile.Width, voice.Length);
            Assert.Equal((BitConverter.ToSingle(bytes, 128), BitConverter.ToSingle(bytes, bytes.Length - 4)), (voice[0], voice[^1]));
            Assert.All(voice, number => Assert.InRange(number, -5, 5));
        }
        finally
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        File.WriteAllBytes(file, bytes[..^1]);
        Assert.Throws<InvalidDataException>(() => VoiceFile.Read(file));
    }

    [Fact]
    public void Kokoro_CutsLongTexts_WhereAVoiceWouldPause()
    {
        var words = string.Concat(Enumerable.Repeat("abcd ", 100));

        Assert.Equal(["həlˈO, ju."], KokoroSymbols.Split("həlˈO,❓ ju. "));
        Assert.Equal(["ab.", "cd"], KokoroSymbols.Split("ab\ncd\n"));
        Assert.Equal(["ab, cd?!", words + "abcd"], KokoroSymbols.Split($"ab, cd?! {words}abcd"));
        Assert.Equal(["abcdefh,", words + "abcd"], KokoroSymbols.Split($"abcdefh, {words}abcd"));
        Assert.Equal([509, 139], KokoroSymbols.Split(words + words[..150]).Select(part => part.Length));
        Assert.Equal([510, 90], KokoroSymbols.Split(new string('a', 600)).Select(part => part.Length));
        Assert.Empty(KokoroSymbols.Split(" \n❓"));
        Assert.Equal([0, 43, 3, 16, 156, 24, 0], KokoroSymbols.Encode("a, ˈA"));
    }

    /// <summary>The program that comes with the app: a dictionary, numbers, names no dictionary has, and other languages.</summary>
    [Fact]
    public async Task Kokoro_KnowsHowTextSounds()
    {
        using var program = new PronunciationProgram(Path.Combine(AppContext.BaseDirectory, "kokoro-pronunciation"));

        Assert.Equal("həlˈO ðˈɛɹ, nˈIs tə sˈi ju.", await program.SoundOutAsync("en-US", "Hello there, nice to see you."));
        Assert.Equal("həlˈQ ðˈɛː, nˈIs tə sˈiː juː.", await program.SoundOutAsync("en-GB", "Hello there, nice to see you."));
        Assert.Equal("ˌɪts twˈɛnti fˈIv dˈɑləɹ, dˈɑktəɹ zˈɛltkælnz.", await program.SoundOutAsync("en-US", "It’s $25, Dr. Zeltkalns."));
        Assert.Equal("wˌi jˈuz wˌɛlnˈOn tˈu pˈYnt fˈIv.", await program.SoundOutAsync("en-US", "We use 😀 well-known 2.5."));
        Assert.Equal("ʒə mapˈɛl zefiʁˈin.", await program.SoundOutAsync("fr-FR", "Je m'appelle Zéphyrine."));

        // A word that lost its vowel is one word, whether a dictionary knows it or not.
        Assert.Equal("ʒə natɑ̃dʁˈe pɛʁsˈɔn.", await program.SoundOutAsync("fr-FR", "Je n’attendrai personne."));
        Assert.Equal("asjˈe twˈa. i atil kɛlkˈœ̃? vazˈi!", await program.SoundOutAsync("fr-FR", "Assieds-toi. Y a-t-il quelqu'un ? Vas-y !"));
        Assert.Equal("ʒɑ̃n ˈe vɛ̃teˈœ̃, natˈɑ̃ pˈa!", await program.SoundOutAsync("fr-FR", "J'en ai 21, n'attends pas !"));
        Assert.Equal("ʊn pˈo dˈɔlio, taspˈɛtːo.", await program.SoundOutAsync("it-IT", "Un po' d'olio, t'aspetto."));

        // Chinese in the alphabet these voices know, with English words in between.
        Assert.Equal("wo↓ ʂwo→ ˌOkˈA, ni↓xau↓.", await program.SoundOutAsync("zh-CN", "我说OK，你好。"));
        Assert.Equal("ɲiʔpoŋɡo βa omoɕiɾoi!", await program.SoundOutAsync("ja-JP", "日本語は面白い！"));
        Assert.Equal("", await program.SoundOutAsync("en-US", ""));

        // It stops at what it cannot do, and starts again for the next line.
        var error = await Assert.ThrowsAsync<EngineException>(() => program.SoundOutAsync("xx-XX", "Hello."));
        Assert.Contains("xx-XX", error.InnerException!.Message);
        Assert.Equal("həlˈO.", await program.SoundOutAsync("en-US", "Hello."));
    }

    [Fact]
    public async Task Kokoro_ExplainsMissingPronunciation()
    {
        using var program = new PronunciationProgram(_files.Folder);

        Assert.Contains(PronunciationProgram.FileName, (await Assert.ThrowsAsync<EngineException>(() => program.SoundOutAsync("en-US", "Hello."))).Message);
    }

    [Fact]
    public void Piper_ReadsItsConfiguration()
    {
        var config = PiperVoiceConfig.Parse(PiperJson);

        Assert.Equal((22050, "lv", "lv_LV"), (config.Audio.SampleRate, config.Espeak!.Voice, config.Language!.Code));
        Assert.Equal((0.5f, 1.2f, 0.7f), (config.Inference.NoiseScale, config.Inference.LengthScale, config.Inference.NoiseWidth));
    }

    [Fact]
    public void Piper_EncodesWithPadding_SplitsAccents_AndSkipsUnknownSounds() =>
        Assert.Equal([1, 0, 5, 0, 6, 0, 7, 0, 8, 0, 2], PiperVoiceConfig.Parse(PiperJson).Encode("ā?xX"));

    [Theory]
    [InlineData("Labrīt, Jāni! Kā iet?", "Labrīt,|Jāni!|Kā iet?")]
    [InlineData("It is 10:30, pay 3.50 now", "It is 10:30,|pay 3.50 now.")]
    [InlineData("Wait… no — yes", "Wait.|no,|yes.")]
    [InlineData("...", "")]
    public void Piper_KeepsThePunctuationEspeakDrops(string text, string expected) =>
        Assert.Equal(expected, string.Join('|', PiperEngine.SplitClauses(text).Select(c => c.Text + c.Mark)));

    [Theory]
    [InlineData("--path=x")]
    [InlineData("")]
    public async Task Piper_RefusesLanguageNamesThatCouldBeOptions(string voice) =>
        await Assert.ThrowsAsync<EngineException>(() => new EspeakPhonemizer(_files.Folder).CheckAsync(voice, Ct));

    [Fact]
    public async Task Piper_ExplainsMissingEspeak() =>
        Assert.Contains("espeak-ng", (await Assert.ThrowsAsync<EngineException>(() => new EspeakPhonemizer(_files.Folder).CheckAsync("lv", Ct))).Message);

    [Fact]
    public void Selection_PrefersTheCharactersEngineAndVoice_ButAlwaysFindsOne()
    {
        ModelEntry[] library = [Entry("chat", "llama-server", ModelRole.Chat), Entry("a", "piper"), Entry("b", "kokoro")];
        VoiceInfo[] voices = [new("one", "One", "en-US"), new("two", "Two", "en-US")];

        Assert.Equal("b", VoiceSelection.FindModel(new CharacterVoice { Engine = "Kokoro" }, library)!.Id);
        Assert.Equal("a", VoiceSelection.FindModel(new CharacterVoice { Engine = "gone" }, library)!.Id);
        Assert.Null(VoiceSelection.FindModel(null, library[..1]));
        Assert.Equal(("two", "one"), (VoiceSelection.FindVoice("TWO", voices).Id, VoiceSelection.FindVoice(null, voices).Id));

        Assert.Equal("two", VoiceSelection.FindVoiceId(new CharacterVoice { VoiceId = "two" }, voices, "en"));
        Assert.Equal("one", VoiceSelection.FindVoiceId(null, voices, null));
    }

    /// <summary>Uses every voice model in the real library.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealVoices_SpeakFasterThanTheyTalk()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var entries = (await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct)).Entries.Where(e => e.Role == ModelRole.Tts && File.Exists(e.Source.Path)).ToList();
        Assert.SkipWhen(entries.Count == 0, "The library has no voice model.");
        await using var models = new ModelManager(backends);
        foreach (var entry in entries)
        {
            var engine = (await models.LoadVoiceAsync(entry, Ct)).Engine;
            var started = TimeProvider.System.GetTimestamp();

            var audio = await engine.SynthesizeAsync("Good evening, my friend. Sit down.", engine.Voices[0].Id, 1, Ct);

            Assert.InRange(audio.Duration.TotalSeconds, 1, 6);
            Assert.True(TimeProvider.System.GetElapsedTime(started) < audio.Duration, entry.Id);
            Assert.InRange(audio.Samples.Max(Math.Abs), 0.05f, 1.5f);

            // Piper varies its timing on purpose, so only averages can be compared.
            Assert.InRange(await AverageSecondsAsync(engine, speed: 1.5) / await AverageSecondsAsync(engine, speed: 1), 0.5, 0.85);
            await Assert.ThrowsAsync<EngineException>(() => engine.SynthesizeAsync("Hi.", "../nobody", 1, Ct));
        }
    }

    /// <summary>
    /// Every voice model for audio.cpp in the models folder is understood by the speech recognition, faster than real time,
    /// in a mood where it has moods and with a voice made from a description where it makes voices.
    /// </summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealAudioVoices_AreUnderstood_InMoods_AndWithAVoiceOfTheirOwn()
    {
        var (backends, voices, ears) = await FindRealModelsAsync(ModelRole.Tts, "audio.cpp", ModelRole.Stt, "whisper");
        await using var models = new ModelManager(backends);
        var hearing = (await models.LoadSpeechToTextAsync(ears[0], Ct)).Engine;
        var catalog = await Setup.StarterCatalog.LoadAsync(AppFolders.Starter, Ct);
        var output = TestContext.Current.TestOutputHelper!;
        foreach (var entry in voices)
        {
            var engine = (await models.LoadVoiceAsync(entry, Ct)).Engine;
            Assert.All(catalog.Find(entry)?.Languages ?? ["en"], language => Assert.True(engine.Speaks(language), $"{entry.Id} does not speak {language}, but the list of models says so."));
            engine.UseLanguage("en");
            var voice = engine.Voices[0].Id;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (engine.DesignsVoices)
            {
                var sample = await engine.DesignVoiceAsync("An old man in his seventies, deep gravelly voice, slow and weary", OwnVoice.SampleSentence, Ct);
                output.WriteLine($"{entry.Id} made a voice: {sample.Duration.TotalSeconds:F1} s of speech in {clock.Elapsed.TotalSeconds:F1} s");
                Assert.InRange(sample.Duration.TotalSeconds, 3, 15);
                engine.AddVoice(new VoiceInfo(voice = "own:test", "Test", ""), sample, OwnVoice.SampleSentence);
            }

            foreach (var manner in engine.FollowsManner ? new[] { "Angry, sharp and cold.", "Delighted, laughing warmly.", null } : [null])
            {
                clock.Restart();
                var audio = await engine.SynthesizeAsync("Listen carefully. The guards change at midnight.", voice, 1, manner, Ct);
                var made = clock.Elapsed;
                var text = (await hearing.TranscribeAsync(ToHearing(audio), "en", Ct)).Text;
                output.WriteLine($"{entry.Id}, {voice}, {manner ?? "no mood"}: {audio.Duration.TotalSeconds:F1} s in {made.TotalSeconds:F2} s: {text}");
                Assert.InRange(audio.Duration.TotalSeconds, 1.5, 9);
                Assert.True(made < audio.Duration, "Slower than real time.");
                Assert.Matches("(?i)guards.*midnight", text);
            }

            // A laugh between the words leaves them as they are, and nobody reads its mark out. At the end of a reply it may stand alone.
            foreach (var sound in engine.Sounds)
            {
                var mark = VoiceSounds.MarkOf(sound);
                var text = (await hearing.TranscribeAsync(ToHearing(await engine.SynthesizeAsync($"{mark} The guards change at midnight.", voice, 1, "Warm, amused.", Ct)), "en", Ct)).Text;
                var alone = await engine.SynthesizeAsync(mark, voice, 1, "Warm, amused.", Ct);
                output.WriteLine($"{entry.Id}, {mark}: {text} Alone {alone.Duration.TotalSeconds:F1} s: {(await hearing.TranscribeAsync(ToHearing(alone), "en", Ct)).Text}");
                Assert.Matches("(?i)guards.*midnight", text);
                Assert.DoesNotMatch("(?i)emotion|sfx|prosody|throat", text);
                Assert.InRange(alone.Duration.TotalSeconds, 0.2, 5);
            }
        }
    }

    /// <summary>The same the other way round: every speech recognition model for audio.cpp in the models folder understands a voice.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealAudioHearing_UnderstandsAVoice()
    {
        var (backends, hearing, voices) = await FindRealModelsAsync(ModelRole.Stt, "audio.cpp", ModelRole.Tts, "kokoro");
        await using var models = new ModelManager(backends);
        var speaking = (await models.LoadVoiceAsync(voices[0], Ct)).Engine;
        var speech = ToHearing(await speaking.SynthesizeAsync("Listen carefully. The guards change at midnight.", speaking.Voices[0].Id, 1, Ct));
        var catalog = await Setup.StarterCatalog.LoadAsync(AppFolders.Starter, Ct);
        foreach (var entry in hearing)
        {
            var engine = (await models.LoadSpeechToTextAsync(entry, Ct)).Engine;
            Assert.All(catalog.Find(entry)?.Languages ?? ["en"], language => Assert.True(engine.Understands(language), $"{entry.Id} does not know {language}, but the list of models says so."));
            Assert.Empty((await engine.TranscribeAsync(new float[2 * Speech.SpeechFormat.SampleRate], "en", Ct)).Text);
            foreach (var language in new[] { "en", Speech.Languages.Automatic })
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var text = (await engine.TranscribeAsync(speech, language, Ct)).Text;
                TestContext.Current.TestOutputHelper!.WriteLine($"{entry.Id}, {language}: {clock.Elapsed.TotalSeconds:F2} s: {text}");
                Assert.Matches("(?i)guards.*midnight", text);
            }
        }
    }

    /// <summary>Goes by the files, so a model need not be in anybody's library.</summary>
    private async Task<(BackendRegistry Backends, IReadOnlyList<ModelEntry> Tested, IReadOnlyList<ModelEntry> Helpers)> FindRealModelsAsync(ModelRole role, string backend, ModelRole helperRole, string helper)
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(_files.PathOf("data"), backends, Ct);
        foreach (var file in Directory.Exists(AppFolders.Models) ? new DirectoryInfo(AppFolders.Models).GetFiles().OrderBy(f => f.Length).ToArray() : [])
        {
            if (file.Extension is not (".gguf" or ".onnx" or ".bin") || await ModelFileInspector.InspectAsync(file.FullName, Ct) is not { Problem: null } info)
            {
                continue;
            }

            foreach (var (needed, id) in new[] { (role, backend), (helperRole, helper) })
            {
                if (backends.ForRole(needed).Single(b => b.Id == id).CanLoad(info))
                {
                    await library.AddAsync(file.FullName, needed, id, Ct);
                }
            }
        }

        var (wanted, helpers) = (library.Entries.Where(e => e.Role == role && e.Backend == backend).ToList(), library.Entries.Where(e => e.Role == helperRole && e.Backend == helper).ToList());
        Assert.SkipWhen(wanted.Count == 0 || helpers.Count == 0, $"The models folder needs a model for {backend} and one for {helper}.");
        Assert.SkipWhen(!backends.ForRole(role).Single(b => b.Id == backend).IsInstalled, $"The engine {backend} is not installed.");
        return (backends, wanted, helpers);
    }

    /// <summary>As the microphone would deliver it.</summary>
    private static float[] ToHearing(SpeechAudio audio)
    {
        var step = (double)audio.SampleRate / Speech.SpeechFormat.SampleRate;
        return [.. Enumerable.Range(0, (int)(audio.Samples.Length / step)).Select(i => audio.Samples[(int)(i * step)])];
    }

    private static async Task<double> AverageSecondsAsync(ITextToSpeech engine, double speed)
    {
        var seconds = new List<double>();
        for (var i = 0; i < 10; i++)
        {
            seconds.Add((await engine.SynthesizeAsync("Good evening, my friend. Sit down.", engine.Voices[0].Id, speed, Ct)).Duration.TotalSeconds);
        }

        return seconds.Average();
    }
}
