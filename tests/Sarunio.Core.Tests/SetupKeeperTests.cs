using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;

namespace Sarunio.Core.Tests;

/// <summary>Uses the catalog that comes with the app, and empty files that have the names of its models.</summary>
public sealed class SetupKeeperTests : IDisposable
{
    private const string Chat9 = "Qwen3.5-9B-Q5_K_M.gguf";
    private const string Chat4 = "Qwen3.5-4B-Q4_K_M.gguf";
    private const string Ears = "ggml-large-v3-turbo-q5_0.bin";
    private const string SmallEars = "ggml-small-q5_1.bin";
    private const string English = "kokoro-fp16.onnx";
    private const string Latvian = "lv_LV-aivars-medium.onnx";
    private const string Moody = "qwen3-tts-12hz-1.7b-customvoice-q8_0.gguf";

    private readonly TestModelFiles _files = new();
    private readonly List<string> _entries = [];
    private readonly BackendRegistry _backends = new();
    private readonly Engine _moodyEngine = new(ModelRole.Tts, "moody");
    private ModelsFolder _folder;

    public SetupKeeperTests()
    {
        _folder = ModelsFolder.DefaultFor(Data);
        foreach (var engine in new[] { new(ModelRole.Chat, "chat"), new(ModelRole.Stt, "stt"), new(ModelRole.Image, "image"), new(ModelRole.Tts, "english"), new(ModelRole.Tts, "latvian"), _moodyEngine })
        {
            _backends.Register(engine);
        }
    }

    public void Dispose() => _files.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Data => _files.PathOf("data");

    private static string IdOf(string file) => Path.GetFileNameWithoutExtension(file).ToLowerInvariant();

    /// <summary>Puts files into the models folder and the library.</summary>
    private void Add(params string[] files)
    {
        Directory.CreateDirectory(_files.PathOf("models"));
        Directory.CreateDirectory(Data);
        foreach (var file in files)
        {
            var (role, engine) = file switch
            {
                English => ("tts", "english"),
                Latvian => ("tts", "latvian"),
                Moody => ("tts", "moody"),
                _ when file.StartsWith("ggml", StringComparison.Ordinal) => ("stt", "stt"),
                _ when file.StartsWith("art", StringComparison.Ordinal) => ("image", "image"),
                _ => ("chat", "chat"),
            };
            _files.Write($"models/{file}", [1]);
            _entries.Add($$$"""{"id":"{{{IdOf(file)}}}","role":"{{{role}}}","backend":"{{{engine}}}","source":{"kind":"file","path":"../models/{{{file}}}"}}""");
        }

        File.WriteAllText(Path.Combine(Data, "models.json"), $$"""{"models":[{{string.Join(',', _entries)}}]}""");
        foreach (var part in new[] { "audio.cpp", "espeak-ng" })
        {
            Directory.CreateDirectory(_files.PathOf($"tools/{part}"));
        }
    }

    private void Lose(string file) => File.Delete(_files.PathOf($"models/{file}"));

    private Task<ModelLibrary> LoadLibraryAsync() => ModelLibrary.LoadAsync(Data, _backends, Ct);

    private async Task<SetupKeeper> KeeperAsync(double gpuGb)
    {
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, Ct);
        foreach (var part in catalog.Parts.Where(p => !p.IsOnlyModels && Directory.Exists(_files.PathOf(p.Folder))))
        {
            await File.WriteAllTextAsync(_files.PathOf($"{part.Folder}/{part.Proof}"), "", Ct);
        }

        var hardware = new HardwareInfo("CPU", 16, 32UL << 30, 24UL << 30, gpuGb == 0 ? [] : [new GpuInfo("Card", 1, new Version(1, 3), null, (ulong)(gpuGb * (1L << 30)), 1UL << 30)]);
        return new SetupKeeper(Data, _folder, catalog, new PartInstaller(_files.Folder), hardware, null);
    }

    /// <summary>What the first Setup leaves behind.</summary>
    private async Task SetUpAsync(double gpuGb, string language = "en", bool isAutomatic = true)
    {
        await AppSettings.UpdateAsync(Data, s => s with { Language = language }, Ct);
        await (await KeeperAsync(gpuGb)).RememberAsync(new SetupAnswers(language), isAutomatic, await LoadLibraryAsync(), Ct);
    }

    private async Task<SetupReview> ReviewAsync(double gpuGb) => await (await KeeperAsync(gpuGb)).ReviewAsync(await LoadLibraryAsync(), Ct);

    /// <summary>The files a character without wishes would talk with: chat, hearing and voice.</summary>
    private async Task<string[]> InUseAsync(SetupReview? review = null, CharacterVoice? voice = null)
    {
        var models = TalkModels.Choose(new Character { Id = "anna", Name = "Anna", Voice = voice }, await LoadLibraryAsync(), await Profiles.LoadAsync(Data, Ct), review?.Fits);
        return [.. new[] { models.Chat, models.SpeechToText, models.Voice }.Select(m => Path.GetFileName(m.Source.Path)!)];
    }

    private static void AssertOneSentence(SetupReview review, string part, NewsAction action)
    {
        Assert.Contains(part, review.News?.Text, StringComparison.Ordinal);
        Assert.Equal(action, review.News!.Action);
        Assert.DoesNotContain(". ", review.News.Text, StringComparison.Ordinal);
        Assert.EndsWith(".", review.News.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NothingChanged_SaysAndChangesNothing()
    {
        Add(Chat4, Chat9, Ears, SmallEars, English);
        await SetUpAsync(12);
        Assert.Equal([Chat9, Ears, English], await InUseAsync());
        var before = await File.ReadAllTextAsync(Path.Combine(Data, "settings.json"), Ct);

        var review = await ReviewAsync(12);

        Assert.Equal((true, null), (review.IsAutomatic, review.News));
        Assert.Equal(before, await File.ReadAllTextAsync(Path.Combine(Data, "settings.json"), Ct));
    }

    /// <summary>The models are on a drive that is not connected, and other ones are on this PC.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingModelsFolder_IsSaid_AndNothingIsChangedForGood(bool isAutomatic)
    {
        Add(Chat4, Chat9, Ears, SmallEars, English);
        await SetUpAsync(12, isAutomatic: isAutomatic);
        var drive = _files.PathOf("drive");
        Directory.CreateDirectory(drive);
        File.Move(_files.PathOf($"models/{Chat9}"), Path.Combine(drive, Chat9));
        var list = Path.Combine(Data, "models.json");
        await File.WriteAllTextAsync(list, (await File.ReadAllTextAsync(list, Ct)).Replace($"../models/{Chat9}", Path.Combine(drive, Chat9).Replace('\\', '/')), Ct);
        _folder = await ModelsFolder.ChooseAsync(Data, drive, Ct);
        Assert.Null((await ReviewAsync(12)).News);
        Dictionary<string, string> Read() => new[] { "settings.json", "profiles.json", "models.json" }.ToDictionary(f => f, f => File.ReadAllText(Path.Combine(Data, f)));
        var before = Read();

        Directory.Move(drive, drive + "-away");
        var review = await ReviewAsync(12);
        AssertOneSentence(review, drive, NewsAction.OpenSetup);
        Assert.True(review.News!.IsLasting);
        Assert.Equal(before, Read());
        Assert.False(Directory.Exists(drive));

        // Talking goes on with another one meanwhile, and with the right one as soon as it is back.
        Assert.Equal([Chat4, Ears, English], await InUseAsync(review));
        Directory.Move(drive + "-away", drive);
        Assert.Null((await ReviewAsync(12)).News);
        Assert.Equal([Chat9, Ears, English], await InUseAsync());
    }

    [Fact]
    public async Task OtherGraphicsCard_UsesWhatIsThere_AndSaysItOnce()
    {
        Add(Chat4, Chat9, Ears, SmallEars, English);
        await SetUpAsync(12);

        AssertOneSentence(await ReviewAsync(6), "now use what runs best", NewsAction.None);
        Assert.Equal([Chat4, SmallEars, English], await InUseAsync());
        Assert.Null((await ReviewAsync(6)).News);

        AssertOneSentence(await ReviewAsync(12), "now use what runs best", NewsAction.None);
        Assert.Equal([Chat9, Ears, English], await InUseAsync());
    }

    [Theory]
    [InlineData(12, 6, Chat9, "something quicker for it (a download of 2.7 GB)")]
    [InlineData(12, 0, Chat9, "something quicker for it (a download of")]
    [InlineData(6, 12, Chat4, "better conversations now (a download of 6.1 GB)")]
    [InlineData(6, 24, Chat4, "better conversations now (a download of 8.9 GB)")]
    public async Task OtherGraphicsCard_OffersADownload_AndKeepsWorking(double before, double after, string chat, string offer)
    {
        Add(chat, Ears, English);
        await SetUpAsync(before);

        AssertOneSentence(await ReviewAsync(after), offer, NewsAction.OpenSetup);
        Assert.Equal([chat, Ears, English], await InUseAsync());
        Assert.Null((await ReviewAsync(after)).News);
    }

    [Fact]
    public async Task LostFile_IsReplaced_AndTakenBackWhenItReturns()
    {
        Add(Chat4, Chat9, Ears, SmallEars, English);
        await SetUpAsync(12);
        Lose(Chat9);

        AssertOneSentence(await ReviewAsync(12), "conversation is gone", NewsAction.OpenSetup);
        Assert.Equal([Chat4, Ears, English], await InUseAsync());
        Assert.Null((await ReviewAsync(12)).News);

        _files.Write($"models/{Chat9}", [1]);
        Assert.Null((await ReviewAsync(12)).News);
        Assert.Equal([Chat9, Ears, English], await InUseAsync());
    }

    [Fact]
    public async Task WithoutAnythingToTalkWith_ItIsForSetupToSay()
    {
        Add(Chat9, Ears, English);
        await SetUpAsync(12);
        Lose(Chat9);

        Assert.Equal([ModelRole.Chat], StarterSetup.FindMissingRoles(await LoadLibraryAsync()));
        Assert.Null((await ReviewAsync(12)).News);
        Assert.Equal([IdOf(Chat9), IdOf(Ears), IdOf(English)], (await AppSettings.LoadAsync(Data, Ct)).Setup!.Models);
    }

    /// <summary>Voices with moods come later, go because the folder was deleted, and come back.</summary>
    [Fact]
    public async Task VoicesWithMoods_AreForEveryone_AsLongAsTheyAreThere()
    {
        Add(Chat9, Ears, English);
        var store = new CharacterStore(Data);
        await store.SaveAsync(new Character { Id = "anna", Name = "Anna", Voice = new() { ModelId = IdOf(English), Engine = "english", VoiceId = "heart" } }, Ct);
        await store.SaveAsync(new Character { Id = "bert", Name = "Bert", Voice = new() { Engine = "english" } }, Ct);
        await store.SaveAsync(new Character { Id = "cleo", Name = "Cleo", Voice = new() { ModelId = IdOf(Latvian), Engine = "latvian" } }, Ct);
        await store.SaveAsync(new Character { Id = "dora", Name = "Dora", Voice = new() { ModelId = IdOf(English), Engine = "english", VoiceId = OwnVoice.Id } }, Ct);
        await store.SaveAsync(new Character { Id = "emil", Name = "Emil" }, Ct);
        await SetUpAsync(16);

        Add(Moody, Latvian);
        Assert.Null((await ReviewAsync(16)).News);
        Assert.Equal(English, (await InUseAsync())[2]);
        await SetupKeeper.ChangeAnswerAsync(Data, SetupQuestion.Moods, true, Ct);

        var review = await ReviewAsync(16);

        Assert.Equal((null, true), (review.News, review.HasChangedCharacters));
        Assert.Equal(Moody, (await InUseAsync())[2]);
        async Task<string?> VoiceOf(string id) => (await store.LoadAsync(id, Ct))!.Voice?.ModelId;
        Assert.Equal([IdOf(Moody), IdOf(Moody), IdOf(Latvian), IdOf(English), null],
            [await VoiceOf("anna"), await VoiceOf("bert"), await VoiceOf("cleo"), await VoiceOf("dora"), await VoiceOf("emil")]);

        _moodyEngine.IsInstalled = false;
        AssertOneSentence(await ReviewAsync(16), "voice your characters had is gone", NewsAction.OpenSetup);
        var anna = (await store.LoadAsync("anna", Ct))!.Voice;
        Assert.Equal((English, "heart"), ((await InUseAsync(voice: anna))[2], anna!.VoiceId));

        _moodyEngine.IsInstalled = true;
        Assert.Null((await ReviewAsync(16)).News);
        Assert.Equal(Moody, (await InUseAsync(voice: anna))[2]);

        // Not with this card: everyone goes back to the voice that runs on it.
        AssertOneSentence(await ReviewAsync(4), "PC", NewsAction.OpenSetup);
        Assert.Equal([IdOf(English), IdOf(English)], [await VoiceOf("anna"), await VoiceOf("bert")]);
    }

    [Fact]
    public async Task OtherLanguage_BringsItsVoiceForEveryone_WithoutTouchingTheCharacters()
    {
        Add(Chat9, Ears, English, Latvian);
        await SetUpAsync(12);
        var store = new CharacterStore(Data);
        var voice = new CharacterVoice { ModelId = IdOf(English), Engine = "english", VoiceId = "heart" };
        await store.SaveAsync(new Character { Id = "anna", Name = "Anna", Voice = voice }, Ct);

        await AppSettings.UpdateAsync(Data, s => s with { Language = "lv" }, Ct);
        var review = await ReviewAsync(12);
        Assert.Equal((null, false), (review.News, review.HasChangedCharacters));
        Assert.Equal([Chat9, Ears, Latvian], await InUseAsync(review, voice));

        await AppSettings.UpdateAsync(Data, s => s with { Language = "en" }, Ct);
        Assert.Equal([Chat9, Ears, English], await InUseAsync(await ReviewAsync(12), voice));
        Assert.Equal(voice, (await store.LoadAsync("anna", Ct))!.Voice);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OtherLanguage_OffersAVoice_WhenThereIsNone(bool isAutomatic)
    {
        Add(Chat9, Ears, English);
        await SetUpAsync(12, isAutomatic: isAutomatic);
        await AppSettings.UpdateAsync(Data, s => s with { Language = "lv" }, Ct);

        var review = await ReviewAsync(12);
        Assert.Equal(isAutomatic, review.IsAutomatic);
        AssertOneSentence(review, "another voice to speak Latvian (a download of", NewsAction.OpenSetup);
        Assert.Equal(English, (await InUseAsync(review))[2]);

        await AppSettings.UpdateAsync(Data, s => s with { Language = "auto" }, Ct);
        Assert.Null((await ReviewAsync(12)).News);
    }

    /// <summary>Whoever chose the models gets a stand-in for a lost one, but the profile stays as it is.</summary>
    [Fact]
    public async Task ProfileOfTheUser_IsNeverTouched()
    {
        Add(Chat9, "my-own.gguf", Chat4, Ears, English, "art.gguf");
        await SetUpAsync(12);
        var profiles = await Profiles.LoadAsync(Data, Ct);
        await profiles.SaveAsync(profiles.All[0] with { Models = [new("my-own"), new(IdOf(Ears)), new(IdOf(English)), new("art")] }, Ct);
        await AppSettings.UpdateAsync(Data, s => s with { ChoosesModels = true }, Ct);
        var before = await File.ReadAllTextAsync(Path.Combine(Data, "profiles.json"), Ct);

        var review = await ReviewAsync(6);
        Assert.Equal((false, null), (review.IsAutomatic, review.News));
        Lose("my-own.gguf");
        Lose("art.gguf");
        AssertOneSentence(await ReviewAsync(6), "“my-own” cannot be used any more", NewsAction.OpenModels);
        Assert.Equal([Chat9, Ears, English], await InUseAsync());
        Assert.Null((await ReviewAsync(6)).News);

        Assert.Equal(before, await File.ReadAllTextAsync(Path.Combine(Data, "profiles.json"), Ct));
    }

    /// <summary>The same, for someone who has never heard the name of a model.</summary>
    [Fact]
    public async Task ProfileOfTheUser_IsSpokenOfPlainly_WhenTheUserDoesNotChooseModels()
    {
        Add(Chat9, Chat4, Ears, English, "art.gguf");
        await SetUpAsync(12);
        var profiles = await Profiles.LoadAsync(Data, Ct);
        await profiles.SaveAsync(profiles.All[0] with { Models = [new(IdOf(Chat9)), new(IdOf(Ears)), new(IdOf(English)), new("art")] }, Ct);
        await AppSettings.UpdateAsync(Data, s => s with { ChoosesModels = false }, Ct);
        Assert.Null((await ReviewAsync(12)).News);

        Lose(Chat9);
        AssertOneSentence(await ReviewAsync(12), "A file for the conversation is gone", NewsAction.None);
        Assert.Null((await ReviewAsync(12)).News);
    }

    [Fact]
    public async Task ChoosingInSetup_ShowsTheModelsLaterToo_AndAnsweringQuestionsChangesNothing()
    {
        Add(Chat4, Ears, English);
        await SetUpAsync(6);
        Assert.False((await AppSettings.LoadAsync(Data, Ct)).ChoosesModels);
        await SetUpAsync(6, isAutomatic: false);
        Assert.True((await AppSettings.LoadAsync(Data, Ct)).ChoosesModels);
        await SetUpAsync(6);
        Assert.True((await AppSettings.LoadAsync(Data, Ct)).ChoosesModels);
    }

    [Fact]
    public async Task ShortList_SaysWhatEachModelDoes_AndWhatIsMissing()
    {
        Add(Chat9, "My-Own.Writer-7B.i1-Q4_K_M.gguf", Ears, English, "art.gguf");
        await SetUpAsync(12);
        var profiles = await Profiles.LoadAsync(Data, Ct);
        await profiles.SaveAsync(profiles.All[0] with { Models = [new(IdOf(Chat9)), new(IdOf(Ears)), new(IdOf(English))] }, Ct);
        var all = await ListAsync();
        Assert.Equal(["Conversation", "Hearing", "Voice", "Pictures"], all.Select(m => m.Title));
        Assert.Equal(["Talks very naturally.", "Understands you well in most languages.", "Quick voices, most of them English.", "Added by you: art."], all.Select(m => m.Text));
        Assert.All(all, m => Assert.Equal((true, 1), (m.Works, m.SizeBytes)));

        // The other chat model on this PC stands in, as it does in the conversation; for the voice there is none.
        Lose(Chat9);
        Lose(English);
        var fewer = await ListAsync();
        Assert.Equal("Added by you: My-Own.Writer-7B.", fewer[0].Text);
        Assert.Equal((false, 0, "Something is missing for this."), (fewer[2].Works, fewer[2].SizeBytes, fewer[2].Text));

        File.Delete(Path.Combine(Data, "models.json"));
        var none = await ListAsync();
        Assert.Equal(["Conversation", "Hearing", "Voice"], none.Select(m => m.Title));
        Assert.All(none, m => Assert.Equal((false, "There is nothing for this yet."), (m.Works, m.Text)));

        async Task<IReadOnlyList<ModelInUse>> ListAsync() =>
            ModelsInUse.List(await LoadLibraryAsync(), await Profiles.LoadAsync(Data, Ct), await StarterCatalog.LoadAsync(AppFolders.Starter, Ct));
    }

    /// <summary>A data folder from before the answers were kept.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OlderDataFolder_OpensUnchanged(bool isSetupsOwn)
    {
        Add(Chat9, Ears, English, Moody, "art.gguf");
        ProfileModel[] models = [new(IdOf(Chat9)), new(IdOf(Ears)), new(IdOf(English)), .. isSetupsOwn ? Array.Empty<ProfileModel>() : [new("art")]];
        await (await Profiles.LoadAsync(Data, Ct)).SaveAsync(new ModelProfile { Id = TalkModels.ProfileId, Name = "Talk", Models = models }, Ct);
        var before = await File.ReadAllTextAsync(Path.Combine(Data, "profiles.json"), Ct);

        var review = await ReviewAsync(12);

        Assert.Equal((isSetupsOwn, null), (review.IsAutomatic, review.News));
        Assert.Equal(before, await File.ReadAllTextAsync(Path.Combine(Data, "profiles.json"), Ct));
        var memory = (await AppSettings.LoadAsync(Data, Ct)).Setup!;
        Assert.Equal((false, "Card", isSetupsOwn ? 3 : 0), (memory.WantsMoods, memory.Hardware!.Gpu, memory.Models.Count));
        Assert.Equal(isSetupsOwn, (await ReviewAsync(6)).News is not null);
    }

    [Fact]
    public async Task OwnModelAddedInSetup_Stays()
    {
        Add("my-own.gguf", Chat9, Ears, English);
        await SetUpAsync(12);
        Assert.Equal("my-own.gguf", (await InUseAsync())[0]);
        Assert.Null((await ReviewAsync(6)).News);
        Assert.Equal("my-own.gguf", (await InUseAsync())[0]);
        Assert.Equal([ModelRole.Stt, ModelRole.Tts], await (await KeeperAsync(6)).FindReplaceableAsync(await LoadLibraryAsync(), Ct));
    }

    [Fact]
    public async Task Memory_DoesNotRestartAConversation()
    {
        var settings = new AppSettings { Language = "en" };
        Assert.True(settings.IsSameForConversation(settings with { Setup = new SetupMemory { Models = ["a"] } }));

        var stored = new SetupMemory { Language = "lv", WantsMoods = true, Hardware = new("Card", 12, true, false), Models = ["a", "b"], Gone = ["c"] };
        await AppSettings.UpdateAsync(Data, s => s with { Setup = stored }, Ct);
        var loaded = (await AppSettings.LoadAsync(Data, Ct)).Setup;
        Assert.True(stored.IsSameAs(loaded));
        Assert.False(stored.IsSameAs(loaded! with { Models = ["a"] }));
        Assert.False(stored.IsSameAs(null));
    }

    private sealed class Engine(ModelRole role, string id) : IBackendFactory
    {
        public ModelRole Role => role;

        public string Id => id;

        public string DisplayName => id;

        public IReadOnlyList<ModelSourceKind> SourceKinds => [ModelSourceKind.File];

        public string FileTypes => "any file";

        public bool UsesGpu => false;

        public bool IsInstalled { get; set; } = true;

        public bool CanLoad(ModelFileInfo file) => true;
    }
}
