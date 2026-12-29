using System.Globalization;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

/// <summary>Uses the catalog that comes with the app, because what it says is half of the planner.</summary>
public class SetupPlannerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HardwareInfo Pc(double gpuGb, bool hasVulkan = true, ulong? freeVram = null) => new("CPU", 16, 32UL << 30, 24UL << 30,
        gpuGb == 0 ? [] : [new GpuInfo("Card", 1, hasVulkan ? new Version(1, 3) : null, null, (ulong)(gpuGb * (1L << 30)), freeVram)]);

    private static async Task<SetupPlanner> PlannerAsync(double gpuGb, SetupState? state = null) =>
        new(await StarterCatalog.LoadAsync(AppFolders.Starter, Ct), Pc(gpuGb), state ?? SetupState.Fresh);

    private static SetupState Has(string[] models, params string[] parts) => new([], models.ToHashSet(), parts.ToHashSet(), false);

    private static string IdOf(SetupPlan plan, ModelRole role) => plan.Models.First(m => m.Role == role).Id;

    [Theory]
    [InlineData(0, "chat-2b-q4", "whisper-small")]
    [InlineData(4, "chat-2b-q4", "whisper-small")]
    [InlineData(6, "chat-4b-q4", "whisper-small")]
    [InlineData(8, "chat-4b-q8", "whisper-turbo")]
    [InlineData(12, "chat-9b-q5", "whisper-turbo")]
    [InlineData(16, "chat-9b-q8", "whisper-turbo")]
    public async Task EnglishSpeaker_GetsTheBestThatFits(double gpuGb, string chat, string hearing)
    {
        var plan = (await PlannerAsync(gpuGb)).Plan(new SetupAnswers("en"));

        Assert.Equal((chat, hearing, "kokoro"), (IdOf(plan, ModelRole.Chat), IdOf(plan, ModelRole.Stt), IdOf(plan, ModelRole.Tts)));
        Assert.Null(plan.VoiceProblem);
        Assert.Equal(["remembering"], plan.Parts.Select(p => p.Id));
    }

    /// <summary>For every language, card and wish: nothing twice, nothing missing, and what runs together fits.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(16)]
    [InlineData(24)]
    public async Task EveryPlan_IsCompleteAndFits(double gpuGb)
    {
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, Ct);
        var planner = new SetupPlanner(catalog, Pc(gpuGb), SetupState.Fresh);
        var budget = MemoryBudget.ForSetup(Pc(gpuGb)).GpuBytes;
        foreach (var language in Speech.Languages.All.Select(l => l.Code).Where(c => c != Speech.Languages.Automatic))
        {
            foreach (var (pictures, moods) in new[] { (false, false), (true, false), (false, true), (true, true) })
            {
                var plan = planner.Plan(new SetupAnswers(language, pictures, moods));
                var about = $"{language}, pictures {pictures}, moods {moods}";

                Assert.True(StarterSetup.NeededRoles.All(r => plan.Models.Any(m => m.Role == r)), about);
                Assert.True(plan.Models.Distinct().Count() == plan.Models.Count && plan.Parts.Distinct().Count() == plan.Parts.Count, about);
                Assert.Equal(StarterSetup.SizeOf(plan.Models, plan.Parts), plan.Items.Sum(i => i.SizeBytes));
                Assert.True(catalog.EnginesOf(plan.Models).All(plan.Parts.Contains), about);
                Assert.All(plan.Models, m => Assert.True(catalog.IsSuggested(m), m.Id));
                Assert.Equal(plan.VoiceProblem is null, plan.Models.First(m => m.Role == ModelRole.Tts).Speaks(language));

                // Without a strong card the processor takes over. Everything that was chosen for a card has to fit on it.
                var chat = plan.Models.First(m => m.Role == ModelRole.Chat);
                var together = chat.SizeBytes + plan.Models.First(m => m.Role == ModelRole.Stt).GpuBytes + plan.Models.First(m => m.Role == ModelRole.Tts).GpuBytes;
                Assert.True(together <= budget || chat.Id == "chat-2b-q4", $"{about}: {together} of {budget}");
            }
        }
    }

    [Theory]
    [InlineData(0, "whisper-small")]
    [InlineData(6, "whisper-turbo")]
    [InlineData(12, "whisper-turbo")]
    public async Task LatvianSpeaker_AlwaysGetsALatvianVoice_AndBetterHearingWhereItFits(double gpuGb, string hearing)
    {
        var plan = (await PlannerAsync(gpuGb)).Plan(new SetupAnswers("lv", WantsMoods: true));

        Assert.Equal((hearing, "aivars"), (IdOf(plan, ModelRole.Stt), Assert.Single(plan.Models, m => m.Role == ModelRole.Tts).Id));
        Assert.Contains(plan.Parts, p => p.Id == "piper");
        Assert.Contains(plan.Items, i => i.Text == "Speaks Latvian.");
        Assert.Equal(hearing == "whisper-small", plan.Items.Any(i => i.Text.Contains("mishear")));
        Assert.Equal(gpuGb == 0, plan.Items[0].Text.Contains("mistakes in Latvian"));
    }

    [Fact]
    public async Task VoicesWithMoods_TakeMemoryFromTheChatModel()
    {
        var planner = await PlannerAsync(12);
        var plan = planner.Plan(new SetupAnswers("en", WantsMoods: true));

        Assert.Equal(("chat-4b-q8", "qwen-voices"), (IdOf(plan, ModelRole.Chat), IdOf(plan, ModelRole.Tts)));
        Assert.DoesNotContain(plan.Models, m => m.Id == "kokoro");
        Assert.Contains("the voice needs", plan.Items[0].Text);
        Assert.Contains("do not speak Latvian", planner.ExplainNoMoods("lv"));
        Assert.Contains("stronger", (await PlannerAsync(8)).ExplainNoMoods("en"));

        // Danish is spoken only by the second model, which then has to come first.
        Assert.Equal("voxcpm-voices", IdOf(planner.Plan(new SetupAnswers("da", WantsMoods: true)), ModelRole.Tts));
    }

    [Fact]
    public async Task LanguageWithoutAPlainVoice_UsesTheOthersWhenTheyFit_ElseSaysSo()
    {
        var german = new SetupAnswers("de");

        Assert.Equal("qwen-voices", IdOf((await PlannerAsync(12)).Plan(german), ModelRole.Tts));
        var weak = (await PlannerAsync(4)).Plan(german);
        Assert.Equal(("piper-de", null), (IdOf(weak, ModelRole.Tts), weak.VoiceProblem));
        Assert.Contains(weak.Parts, p => p.Id == "piper");
        Assert.Contains(weak.Items, i => i.Text == "Speaks German. Nobody has tried this voice with Sarunio yet.");

        // Only the voice models for graphics cards speak Danish.
        var danish = (await PlannerAsync(4)).Plan(new SetupAnswers("da"));
        Assert.Equal("kokoro", IdOf(danish, ModelRole.Tts));
        Assert.Contains("stronger graphics card", danish.VoiceProblem);
        Assert.Equal("kokoro", IdOf((await PlannerAsync(12)).Plan(new SetupAnswers("fr")), ModelRole.Tts));
        Assert.Contains("no voice for Icelandic yet", (await PlannerAsync(24)).Plan(new SetupAnswers("is")).VoiceProblem);
    }

    [Fact]
    public async Task Pictures_ComeOnlyWhereTheyRun()
    {
        var strong = await PlannerAsync(12);
        Assert.Null(strong.ExplainNoPictures());
        Assert.Contains(strong.Plan(new SetupAnswers("en", WantsPictures: true)).Models, m => m.Role == ModelRole.Image);
        Assert.Contains("stronger", (await PlannerAsync(6)).ExplainNoPictures());
        Assert.Contains("Vulkan", (await PlannerAsync(0)).ExplainNoPictures());
        Assert.DoesNotContain((await PlannerAsync(6)).Plan(new SetupAnswers("en", WantsPictures: true)).Models, m => m.Role == ModelRole.Image);
    }

    /// <summary>
    /// FLUX.3 draws what was asked for more often than FLUX.2 klein 4B, but takes twice as long, and longer still on cards with
    /// less than 12 GB. The 9B model stays with 16 GB and more until both have been compared on such a card.
    /// </summary>
    [Theory]
    [InlineData(8, "flux2-klein")]
    [InlineData(10, "flux2-klein")]
    [InlineData(11.9, "flux3-klein")]
    [InlineData(12, "flux3-klein")]
    [InlineData(15.9, "flux2-klein-9b")]
    [InlineData(24, "flux2-klein-9b")]
    public async Task Pictures_ComeWithOneModel_ThatSuitsTheCard(double gpuGb, string expected)
    {
        var plan = (await PlannerAsync(gpuGb)).Plan(new SetupAnswers("en", WantsPictures: true));

        Assert.Equal(expected, Assert.Single(plan.Models, m => m.Role == ModelRole.Image).Id);
        var text = plan.Items.Single(i => i.Role == ModelRole.Image).Text;
        Assert.Equal(expected == "flux2-klein-9b", text.Contains("only non-commercial use"));
        Assert.Equal(expected == "flux3-klein", text.Contains("a licence of its own"));
    }

    [Fact]
    public async Task LittleDiskSpace_GetsTheSimplerImageModel_BeforeASimplerConversation()
    {
        var answers = new SetupAnswers("en", WantsPictures: true);
        var planner = await PlannerAsync(16);
        var plan = planner.Plan(answers, FreeSpace.OnOneDrive(20L << 30));
        Assert.Equal(("chat-9b-q8", "flux2-klein"), (IdOf(plan, ModelRole.Chat), IdOf(plan, ModelRole.Image)));
        Assert.Equal("flux2-klein-9b", IdOf(planner.Plan(answers, FreeSpace.OnOneDrive(30L << 30)), ModelRole.Image));
    }

    [Theory]
    [InlineData(16, "flux2-klein", "flux2-klein")]
    [InlineData(12, "flux2-klein-9b", "flux2-klein-9b")]
    [InlineData(12, "flux2-klein", "flux2-klein")]
    [InlineData(8, "flux2-klein-9b", "flux2-klein")]
    public async Task ImageModelInTheFolder_IsUsedWhereItRuns(double gpuGb, string there, string expected)
    {
        var files = (await StarterCatalog.LoadAsync(AppFolders.Starter, Ct)).Models.Single(m => m.Id == there).ListFiles().Select(f => f.FileName).ToHashSet();
        var plan = (await PlannerAsync(gpuGb, SetupState.Fresh with { Files = files })).Plan(new SetupAnswers("en", WantsPictures: true), FreeSpace.OnOneDrive(0));

        Assert.Equal(expected, IdOf(plan, ModelRole.Image));
    }

    [Fact]
    public async Task LittleDiskSpace_GetsASmallerModel()
    {
        var planner = await PlannerAsync(12);
        var plan = planner.Plan(new SetupAnswers("en"), FreeSpace.OnOneDrive(6L << 30));

        Assert.Equal("chat-4b-q8", IdOf(plan, ModelRole.Chat));
        Assert.Contains("room on the disk", plan.Items[0].Text);
        Assert.Equal("chat-2b-q4", IdOf(planner.Plan(new SetupAnswers("en"), FreeSpace.OnOneDrive(0)), ModelRole.Chat));

        // Only the drive for models counts: a smaller one there makes no room for parts on the other.
        var (large, full) = (new DriveSpace(@"E:\", 100L << 30), new DriveSpace(@"C:\", 0));
        var best = IdOf(planner.Plan(new SetupAnswers("en")), ModelRole.Chat);
        Assert.Equal(best, IdOf(planner.Plan(new SetupAnswers("en", WantsPictures: true), new FreeSpace(large, full)), ModelRole.Chat));
        Assert.Equal("chat-2b-q4", IdOf(planner.Plan(new SetupAnswers("en"), new FreeSpace(full, large)), ModelRole.Chat));
    }

    /// <summary>One from the list of chat models is the user's own decision, like one from elsewhere.</summary>
    [Fact]
    public async Task ChatModelThatIsInNoSet_StaysWhenTheUserPickedIt_AndIsNeverChosenOtherwise()
    {
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, Ct);
        ModelEntry Entry(string id) => catalog.Models.Single(m => m.Id == id) is var model
            ? new() { Id = id, Role = model.Role, Backend = "b", Source = new ModelSource { Kind = ModelSourceKind.File, Path = $@"C:\models\{model.FileName}" } } : null!;
        ModelEntry[] usable = [Entry("chat-gemma-12b"), Entry("chat-9b-q5"), Entry("whisper-turbo"), Entry("kokoro")];
        var planner = await PlannerAsync(12);

        Assert.Equal("chat-gemma-12b", planner.Choose(new SetupAnswers("en"), usable, [usable[0]])[0].Id);
        Assert.Equal("chat-9b-q5", planner.Choose(new SetupAnswers("en"), usable, [usable[1]])[0].Id);
        Assert.Equal("chat-gemma-12b", planner.Choose(new SetupAnswers("en"), [.. usable.Where(e => e.Id != "chat-9b-q5")], [])[0].Id);
    }

    [Fact]
    public async Task WhatIsThere_IsNotDownloadedAgain()
    {
        var english = Has(["kokoro", "embedding-qwen3"], "remembering");
        Assert.Empty((await PlannerAsync(12, english)).Plan(new SetupAnswers("en")).Items);
        Assert.Equal(["aivars"], (await PlannerAsync(12, english)).Plan(new SetupAnswers("lv")).Models.Select(m => m.Id));
        Assert.Empty((await PlannerAsync(12, english with { HasOwnVoice = true })).Plan(new SetupAnswers("lv")).Items);

        // Copied into the models folder by hand: added, but not downloaded, so little disk space is enough.
        var chat = (await StarterCatalog.LoadAsync(AppFolders.Starter, Ct)).Models.Single(m => m.Id == "chat-9b-q5");
        var copied = (await PlannerAsync(12, SetupState.Fresh with { Files = new HashSet<string> { chat.FileName } })).Plan(new SetupAnswers("en"), FreeSpace.OnOneDrive(2L << 30));
        Assert.Equal((chat.Id, 0), (copied.Items[0].Ids[0], copied.Items[0].SizeBytes));

        // The engine is there, its models are not.
        var engineOnly = (await PlannerAsync(12, Has(["kokoro", "embedding-qwen3"], "remembering", "audio-engine"))).Plan(new SetupAnswers("en", WantsMoods: true));
        Assert.Equal(2, engineOnly.Models.Count);
        Assert.Equal(["moods"], engineOnly.Parts.Select(p => p.Id));
        Assert.Equal(StarterSetup.SizeOf(engineOnly.Models, []), engineOnly.Items.Sum(i => i.SizeBytes));
    }

    [Fact]
    public async Task ProgramWithoutItsModels_IsAskedAboutAgain()
    {
        var there = Has(["kokoro"], "portraits", "audio-engine");
        var deleted = await PlannerAsync(12, there);
        Assert.Equal((false, false), (deleted.HasPictures, deleted.HasMoods));

        var copied = await PlannerAsync(12, there with { Files = new HashSet<string>((await StarterCatalog.LoadAsync(AppFolders.Starter, Ct)).Models.SelectMany(m => m.Companions.Prepend<RemoteFile>(m)).Select(f => f.FileName)) });
        Assert.Equal((true, true), (copied.HasPictures, copied.HasMoods));
        var complete = await PlannerAsync(12, Has(["kokoro", "flux2-klein", "qwen-voices"], "portraits", "audio-engine"));
        Assert.Equal((true, true), (complete.HasPictures, complete.HasMoods));
        Assert.False((await PlannerAsync(12, Has(["flux2-klein"]))).HasPictures);
    }

    [Fact]
    public async Task State_KnowsTheUsersOwnFiles()
    {
        using var files = new TestModelFiles();
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, Ct);
        var library = await ModelLibrary.LoadAsync(files.PathOf("data"), BackendRegistry.Discover(AppContext.BaseDirectory), Ct);
        await library.AddAsync(files.WriteOnnx("kokoro-fp16.onnx", "tokens", "style", "speed"), ct: Ct);
        var state = SetupState.Look(catalog, library, new PartInstaller(files.Folder), files.Folder);
        Assert.Equal((false, "kokoro"), (state.HasOwnVoice, Assert.Single(state.Models)));
        Assert.Equal([ModelRole.Chat, ModelRole.Stt], state.MissingRoles);

        await library.AddAsync(files.WriteOnnx("my-voice.onnx", "tokens", "style", "speed"), ct: Ct);
        Assert.True(SetupState.Look(catalog, library, new PartInstaller(files.Folder), files.Folder).HasOwnVoice);
    }

    [Fact]
    public void SetupBudget_IgnoresWhatRunsAtTheMoment() =>
        Assert.Equal(MemoryBudget.ForSetup(Pc(12)), MemoryBudget.ForSetup(Pc(12, freeVram: 1UL << 30)));

    [Theory]
    [InlineData("lv-LV", null, "lv-LV", "lv")]
    [InlineData("en-US", "LV", "en-US", "lv")]
    [InlineData("en-US", "US", "lv-LV", "lv")]
    [InlineData("de-DE", "LV", "de-DE", "de")]
    [InlineData("en-GB", "GB", "en-GB", "en")]
    [InlineData("en-US", "NO", "en-US", "no")]
    [InlineData("en-US", "PH", "en-US", "tl")]
    [InlineData("zu-ZA", "ZA", "zu-ZA", "en")]
    [InlineData("en-US", "001", "en-US", "en")]
    [InlineData("", null, "", "en")]
    public void Language_IsGuessedFromWindows(string display, string? country, string format, string expected) =>
        Assert.Equal(expected, Speech.Languages.Guess(CultureInfo.GetCultureInfo(display), WindowsLanguage.LanguageOf(country), CultureInfo.GetCultureInfo(format)));

    [Fact]
    public void WindowsLanguage_IsAlwaysOneOfTheList() => Assert.Contains(Speech.Languages.All, l => l.Code == WindowsLanguage.Guess());

    /// <summary>Some models have voices that read every text as their own language, others have voices that speak all of them.</summary>
    [Theory]
    [InlineData("readers", VoiceGender.Female, "en", "af_a")]
    [InlineData("readers", VoiceGender.Male, "es", "em_d")]
    [InlineData("readers", VoiceGender.Male, "fr", "ff_e")]
    [InlineData("readers", null, "es", "ef_c,em_d")]
    [InlineData("readers", VoiceGender.Male, "auto", "am_b")]
    [InlineData("readers", VoiceGender.Male, "lv", "am_b")]
    [InlineData("speakers", VoiceGender.Female, "en", "vivian,anna")]
    [InlineData("speakers", VoiceGender.Male, "en", "ryan")]
    [InlineData("speakers", VoiceGender.Male, "ja", "ryan")]
    [InlineData("speakers", VoiceGender.Female, "ja", "anna")]
    [InlineData("described", VoiceGender.Female, "ar", "woman")]
    [InlineData("described", VoiceGender.Male, null, "man")]
    [InlineData("described", null, "en", "woman,man")]
    [InlineData("nobody", null, "en", "")]
    public void Voice_SpeaksTheLanguage_ThenHasTheRightGender_AndIsNotTheNarrator(string model, VoiceGender? gender, string? language, string expected)
    {
        VoiceInfo[] voices = model switch
        {
            "readers" =>
            [
                new("af_a", "A", "en-US", VoiceGender.Female), new("am_b", "B", "en-US", VoiceGender.Male), new("ef_c", "C", "es-ES", VoiceGender.Female),
                new("em_d", "D", "es-ES", VoiceGender.Male), new("ff_e", "E", "fr-FR", VoiceGender.Female),
            ],
            "speakers" =>
            [
                new("ryan", "Ryan", "en-US", VoiceGender.Male) { SpeaksOthers = true }, new("vivian", "Vivian", "zh-CN", VoiceGender.Female) { SpeaksOthers = true },
                new("anna", "Anna", "ja-JP", VoiceGender.Female) { SpeaksOthers = true },
            ],
            "described" => [new(VoiceSelection.NarratorId, "Narrator", "", VoiceGender.Male), new("woman", "Woman", "", VoiceGender.Female), new("man", "Man", "", VoiceGender.Male)],
            _ => [],
        };

        Assert.Equal(expected, string.Join(',', VoiceSelection.FindBest(voices, gender, language).Select(v => v.Id)));
    }

    [Fact]
    public void MissingVoice_IsReplacedByOneOfTheSameGender()
    {
        VoiceInfo[] voices = [new("tom", "Tom", "en-US", VoiceGender.Male), new("anna", "Anna", "en-US", VoiceGender.Female)];

        Assert.Equal("anna", VoiceSelection.FindVoiceId(new CharacterVoice { VoiceId = "gone", Gender = VoiceGender.Female }, voices, "en"));
        Assert.Equal("tom", VoiceSelection.FindVoiceId(new CharacterVoice { VoiceId = "TOM", Gender = VoiceGender.Female }, voices, "en"));
        Assert.Equal("tom", VoiceSelection.FindVoiceId(new CharacterVoice { VoiceId = "gone" }, voices, "en"));
        Assert.Equal("tom", VoiceSelection.FindVoiceId(new CharacterVoice { VoiceId = "gone", Gender = VoiceGender.Female }, voices[..1], "en"));
    }

    [Fact]
    public void OtherLanguages_AreSaidInThePrompt_AndEnglishStaysAsItWas()
    {
        var mira = new Character { Id = "mira", Name = "Mira", Style = "Dry humour." };
        var plain = PromptBuilder.BuildInstructions(mira, "Peter", [], "");

        Assert.Equal(plain, PromptBuilder.BuildInstructions(mira, "Peter", [], "", language: "en"));
        Assert.Equal(plain, PromptBuilder.BuildInstructions(mira, "Peter", [], "", language: "auto"));
        var latvian = PromptBuilder.BuildInstructions(mira, "Peter", [], "", language: "lv");
        Assert.Contains("Dry humour.\nAlways speak Latvian", latvian);

        // How people talk comes first, so the character's own way counts more. The English words are only for English.
        Assert.Contains("How you talk:\nTalk out loud, don't write: use \"don't\"", plain);
        Assert.Contains("React to what Peter just said, as Mira would.", plain);
        Assert.Contains("ends with a question.\nDry humour.", plain);
        Assert.DoesNotContain("\"don't\"", latvian);
    }
}
