using Sarunio.Core.Conversation;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;

namespace Sarunio.Core.Tests;

[Collection(RealModels.Name)]
public sealed class VerifiedSetsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sarunio-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public VerifiedSetsTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private ModelEntry Model(string name, int size, ModelRole role)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, new byte[size]);
        return new ModelEntry { Id = name, Role = role, Backend = "x", Source = new ModelSource { Kind = ModelSourceKind.File, Path = path } };
    }

    [Fact]
    public async Task OnlyTheSameFiles_AreVerified_AndANewResultReplacesTheOld()
    {
        var (chat, ears, voice) = (Model("chat.gguf", 30, ModelRole.Chat), Model("ears.bin", 20, ModelRole.Stt), Model("voice.onnx", 10, ModelRole.Tts));
        Assert.Empty((await VerifiedSets.LoadAsync(_folder, Ct)).All);

        VerifiedSet Set(string results) => new()
        {
            Name = "test", Chat = ModelFingerprint.Of(chat)!, SpeechToText = ModelFingerprint.Of(ears)!, Voice = ModelFingerprint.Of(voice)!,
            VerifiedOn = "2026-12-21", Gpu = "Radeon", Results = results,
        };
        await VerifiedSets.RecordAsync(_folder, Set("first"), Ct);
        var sets = await VerifiedSets.RecordAsync(_folder, Set("second"), Ct);
        Assert.Equal("second", Assert.Single(sets.All).Results);

        var loaded = await VerifiedSets.LoadAsync(_folder, Ct);
        Assert.Equal("Radeon", loaded.Find(chat, ears, voice)?.Gpu);
        Assert.Single(loaded.Verified);

        // A failed check is kept too, so the app can say why, but it is not verified.
        var failed = await VerifiedSets.RecordAsync(_folder, Set("third") with { Passed = false, Problems = "Voice speed: too slow" }, Ct);
        Assert.Equal((false, "Voice speed: too slow"), (failed.Find(chat, ears, voice)!.Passed, failed.Find(chat, ears, voice)!.Problems));
        Assert.Empty(failed.Verified);
        await VerifiedSets.RecordAsync(_folder, Set("second"), Ct);

        // A renamed file is still the same model; one of another size, or the models in other roles, are not what was checked.
        var renamed = Path.Combine(_folder, "renamed.gguf");
        File.Move(chat.Source.Path!, renamed);
        Assert.NotNull(loaded.Find(chat with { Source = chat.Source with { Path = renamed } }, ears, voice));
        File.WriteAllBytes(chat.Source.Path!, new byte[31]);
        Assert.Null(loaded.Find(chat, ears, voice));
        Assert.Null(loaded.Find(ears, chat, voice));
        Assert.Null(ModelFingerprint.Of(chat with { Source = chat.Source with { Path = Path.Combine(_folder, "gone") } }));
    }

    [Theory]
    [InlineData("AMD Radeon Graphics XT", "AMD Radeon")]
    [InlineData("Radeon Pro", "AMD Radeon")]
    [InlineData("NVIDIA GeForce RTX 9090", "NVIDIA GeForce")]
    [InlineData("Intel(R) Arc(TM) Graphics", "Intel")]
    [InlineData("Something Else", "another graphics card")]
    public void OnlyTheMakerOfTheCard_IsRecorded(string name, string maker) => Assert.Equal(maker, new GpuInfo(name, 1, null, null, 1, null).Maker);

    [Fact]
    public async Task ShippedList_IsReadable_AndEveryEntryComplete()
    {
        var shipped = await VerifiedSets.LoadAsync(AppFolders.Starter, Ct);
        Assert.All(shipped.All, s => Assert.DoesNotMatch(@"\d", s.Gpu));
        Assert.All(shipped.All, s => Assert.True(s.Chat.SizeBytes > 0 && s.SpeechToText.SizeBytes > 0 && s.Voice.SizeBytes > 0 && s.VerifiedOn.Length == 10 && s.Results.Length > 0, s.Name));
    }

    /// <summary>The same check as "verify" in the Cli, on the combination of the profile in use.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModels_TheProfilesCombination_PassesTheCheck()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(new[] { ModelRole.Chat, ModelRole.Stt, ModelRole.Tts }.Any(r => library.Entries.All(e => e.Role != r)), "The library needs a chat, a speech recognition and a voice model.");
        var set = TalkModels.Choose(new Characters.Character { Id = "check", Name = "Check" }, library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var steps = await CombinationCheck.RunAsync(models, set, null, Ct);
        TestContext.Current.TestOutputHelper!.WriteLine($"{set.Chat.Id} + {set.SpeechToText.Id} + {set.Voice.Id}\n" + string.Join('\n', steps.Select(s => $"{(s.Passed ? "passed" : "FAILED")} {s.Name}: {s.Detail}")));
        Assert.All(steps, s => Assert.True(s.Passed, $"{s.Name}: {s.Detail}"));
    }
}
