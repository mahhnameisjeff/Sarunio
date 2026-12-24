using System.Text.Json.Nodes;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

public sealed class ModelLibraryTests : IDisposable
{
    private static readonly BackendRegistry Backends = BackendRegistry.Discover(AppContext.BaseDirectory);

    private readonly TestModelFiles _files = new();
    private readonly BackendRegistry _twoEngines = new();
    private readonly string _data;

    public ModelLibraryTests() => _data = _files.PathOf("data");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private Task<ModelLibrary> Load() => ModelLibrary.LoadAsync(_data, Backends, Ct);

    private async Task<string> WriteJson(string content)
    {
        Directory.CreateDirectory(_data);
        var path = Path.Combine(_data, "models.json");
        await File.WriteAllTextAsync(path, content, Ct);
        return path;
    }

    private async Task<JsonNode> ReadFirstModel() =>
        JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_data, "models.json"), Ct))!["models"]![0]!;

    [Fact]
    public async Task Add_DetectsRoleAndEngine_AndSurvivesReload()
    {
        var library = await Load();
        var chat = await library.AddAsync(_files.WriteChatModel("My Model-12B_Q4.gguf"), ct: Ct);
        var stt = await library.AddAsync(_files.WriteWhisper("ggml-small.bin"), ct: Ct);

        Assert.Equal(("my-model-12b-q4", ModelRole.Chat, "llama-server"), (chat.Id, chat.Role, chat.Backend));
        Assert.Equal((8192, new SamplerSettings()), (chat.Settings.ContextSize, chat.Sampler));
        Assert.Equal((ModelRole.Stt, "whisper", null), (stt.Role, stt.Backend, stt.Sampler));
        Assert.Equal(library.Entries, (await Load()).Entries);
    }

    [Fact]
    public async Task Json_HasTheDocumentedShape()
    {
        var path = _files.WriteChatModel("m.gguf");
        await (await Load()).AddAsync(path, ct: Ct);

        var model = await ReadFirstModel();

        Assert.Equal(("m", "chat", "llama-server"), ((string?)model["id"], (string?)model["role"], (string?)model["backend"]));
        Assert.Equal(("file", "../m.gguf"), ((string?)model["source"]!["kind"], (string?)model["source"]!["path"]));
        var settings = model["settings"]!;
        Assert.Equal((8192, "auto", true), ((int)settings["contextSize"]!, (string?)settings["gpuLayers"], (bool)settings["flashAttention"]!));
        var sampler = model["sampler"]!;
        Assert.Equal((0.8, 1.07, 0.8), ((double)sampler["temperature"]!, (double)sampler["repeatPenalty"]!, (double)sampler["dry"]!));
    }

    [Theory]
    [InlineData(0.6f, 1.1f, 0.6, 1.1)]
    [InlineData(0.15f, 1f, 0.8, 1.07)]
    [InlineData(9f, 5f, 0.8, 1.07)]
    public async Task Sampler_StartsAsTheMakerOfTheModelAdvises_WhenThatIsUsable(float temperature, float penalty, double expectedTemperature, double expectedPenalty)
    {
        var path = _files.WriteChatModel("m.gguf", extra: new() { ["general.sampling.temp"] = temperature, ["general.sampling.penalty_repeat"] = penalty });
        var sampler = (await (await Load()).AddAsync(path, ct: Ct)).Sampler!;
        Assert.Equal((expectedTemperature, expectedPenalty, 0.8), (sampler.Temperature, sampler.RepeatPenalty, sampler.Dry));
    }

    [Fact]
    public async Task HandWrittenJson_KeepsUnknownSettings()
    {
        await WriteJson("""
            { "models": [ // my model
              { "id": "a", "role": "chat", "backend": "llama-server", "source": { "kind": "file", "path": "D:/a.gguf" },
                "settings": { "gpuLayers": 20, "kvCacheType": "q8_0", "threads": 6 } },
            ] }
            """);
        var library = await Load();

        Assert.Equal((20, KvCacheType.Q8_0), (library.Entries[0].Settings.GpuLayers.Count, library.Entries[0].Settings.KvCacheType));
        await library.AddAsync(_files.WriteWhisper("w.bin"), ct: Ct);
        Assert.Equal(6, (int)(await ReadFirstModel())["settings"]!["threads"]!);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "models": [ { "id": "a" } ] }""")]
    [InlineData("""{ "models": [ { "id": "a", "role": "chat", "backend": "b", "source": { "kind": "file" }, "settings": { "gpuLayers": -1 } } ] }""")]
    public async Task DamagedJson_IsReported_AndLeftAlone(string content)
    {
        var path = await WriteJson(content);

        Assert.Contains("models.json", (await Assert.ThrowsAsync<InvalidDataException>(Load)).Message);
        Assert.Equal(content, await File.ReadAllTextAsync(path, Ct));
    }

    [Fact]
    public async Task Add_RefusesTheSameFileTwice_AndNumbersEqualNames()
    {
        var library = await Load();
        var path = _files.WriteChatModel("m.gguf");
        await library.AddAsync(path, ct: Ct);

        var error = await Assert.ThrowsAsync<ModelLibraryException>(() => library.AddAsync(path.ToUpperInvariant(), ct: Ct));
        Assert.Contains("'m'", error.Message);
        Assert.Equal("m-2", (await library.AddAsync(_files.WriteWhisper("m.bin"), ct: Ct)).Id);
        Assert.Equal("mazais-ģēnijs", (await library.AddAsync(_files.WriteWhisper("Mazais ģēnijs.bin"), ct: Ct)).Id);
    }

    [Fact]
    public async Task Add_AsksWhenSeveralEnginesMatch()
    {
        _twoEngines.Register(new AnyFileBackend("one"));
        _twoEngines.Register(new AnyFileBackend("two"));
        var library = await ModelLibrary.LoadAsync(_data, _twoEngines, Ct);
        var path = _files.Write("voice.onnx", new byte[100]);

        var needed = await Assert.ThrowsAsync<ModelChoiceNeededException>(() => library.AddAsync(path, ct: Ct));
        Assert.Equal(["one", "two"], needed.Choices.Select(c => c.Id));

        Assert.Equal("two", (await library.AddAsync(path, backendId: "two", ct: Ct)).Backend);
    }

    [Theory]
    [InlineData("kokoro", "tokens", "style", "speed")]
    [InlineData("silero-vad", "input", "state", "sr")]
    public async Task Add_RecognisesOnnxModelsByTheirInputs(string backend, params string[] inputs) =>
        Assert.Equal(backend, (await (await Load()).AddAsync(_files.WriteOnnx("any.onnx", inputs), ct: Ct)).Backend);

    [Fact]
    public async Task Add_RecognisesPiperVoiceByItsCompanionFile()
    {
        var path = _files.WriteOnnx("lv_LV-aivars-medium.onnx", "input", "input_lengths", "scales");
        Assert.Contains(".onnx.json", (await Assert.ThrowsAsync<ModelLibraryException>(async () => await (await Load()).AddAsync(path, ct: Ct))).Message);
        _files.Write("lv_LV-aivars-medium.onnx.json", "{}"u8.ToArray());

        var entry = await (await Load()).AddAsync(path, ct: Ct);

        Assert.Equal((ModelRole.Tts, "piper"), (entry.Role, entry.Backend));
    }

    [Fact]
    public async Task Add_ExplainsWhyAFileCannotBeUsed()
    {
        var library = await Load();
        async Task<string> Refusal(string path, ModelRole? role = null) =>
            (await Assert.ThrowsAsync<ModelLibraryException>(() => library.AddAsync(path, role, ct: Ct))).Message;
        var voice = _files.WriteGguf("voice.gguf", new Dictionary<string, object> { ["general.architecture"] = "kokoro" }, ("a", [4], 16));

        var message = await Refusal(voice);
        Assert.Contains("a voice model (kokoro, GGUF)", message);
        Assert.Contains("Kokoro needs", message);
        Assert.Contains("Piper needs", message);
        Assert.Contains("cannot be used for the role 'stt'", await Refusal(_files.WriteChatModel("chat.gguf"), ModelRole.Stt));
        Assert.Contains("not a kind of model file", await Refusal(_files.Write("notes.txt", new byte[100])));
        Assert.Contains("no file", await Refusal(_files.PathOf("missing.gguf")));
        Assert.Empty(library.Entries);
    }

    [Fact]
    public async Task Remove_ForgetsTheModelButKeepsTheFile()
    {
        var library = await Load();
        var path = _files.WriteChatModel("m.gguf");
        await library.AddAsync(path, ct: Ct);

        Assert.True(await library.RemoveAsync("M", Ct));
        Assert.False(await library.RemoveAsync("m", Ct));
        Assert.Empty((await Load()).Entries);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Update_StoresChangedSettings()
    {
        var library = await Load();
        var entry = await library.AddAsync(_files.WriteChatModel("m.gguf"), ct: Ct);

        await library.UpdateAsync(entry with { Settings = entry.Settings with { ContextSize = 2048 } }, Ct);

        Assert.Equal(2048, (await Load()).Find("m")!.Settings.ContextSize);
        Assert.False(entry.IsSameAs(library.Find("m")!));
        Assert.True((await Load()).Find("m")!.IsSameAs(library.Find("m")!));
        await Assert.ThrowsAsync<ModelLibraryException>(() => library.UpdateAsync(entry with { Id = "gone" }, Ct));
    }

    [Fact]
    public async Task Profiles_RememberTheActiveOne_UntilItIsRemoved()
    {
        var profiles = await Profiles.LoadAsync(_data, Ct);
        Assert.Null(profiles.Active);
        await profiles.SaveAsync(new ModelProfile { Id = "a", Name = "A" }, Ct);
        await profiles.SaveAsync(new ModelProfile { Id = "b", Name = "B" }, Ct);

        await profiles.SetActiveAsync("B", Ct);
        await profiles.SaveAsync(new ModelProfile { Id = "a", Name = "A2" }, Ct);

        Assert.Equal("b", (await Profiles.LoadAsync(_data, Ct)).Active!.Id);
        await Assert.ThrowsAsync<ArgumentException>(() => profiles.SetActiveAsync("c", Ct));
        await profiles.RemoveAsync("b", Ct);
        Assert.Null((await Profiles.LoadAsync(_data, Ct)).Active);
    }

    [Fact]
    public async Task Profiles_SaveReplaceRemove_AndResolveWithOverrides()
    {
        var library = await Load();
        await library.AddAsync(_files.WriteChatModel("chat.gguf"), ct: Ct);
        await library.AddAsync(_files.WriteWhisper("stt.bin"), ct: Ct);
        var profiles = await Profiles.LoadAsync(_data, Ct);
        await profiles.SaveAsync(new ModelProfile { Id = "talk", Name = "Old" }, Ct);
        await profiles.SaveAsync(new ModelProfile { Id = "talk", Name = "Talk", Models = [new("chat", ContextSize: 4096), new("stt")] }, Ct);

        var talk = Assert.Single((await Profiles.LoadAsync(_data, Ct)).All);
        Assert.Equal("Talk", talk.Name);
        Assert.Equal([4096, null], Profiles.Resolve(talk, library).Select(e => e.Settings.ContextSize));
        Assert.Equal(8192, library.Find("chat")!.Settings.ContextSize);
        Assert.Equal([talk.Id], profiles.Using("CHAT").Select(p => p.Id));

        await library.RemoveAsync("stt", Ct);
        Assert.Equal(["chat"], Profiles.Resolve(talk, library).Select(e => e.Id));
        Assert.True(await profiles.RemoveAsync("talk", Ct));
        Assert.Empty((await Profiles.LoadAsync(_data, Ct)).All);
    }

    private sealed class AnyFileBackend(string id) : IBackendFactory
    {
        public ModelRole Role => ModelRole.Tts;

        public string Id => id;

        public string DisplayName => id;

        public IReadOnlyList<ModelSourceKind> SourceKinds => [ModelSourceKind.File];

        public string FileTypes => "any file";

        public bool UsesGpu => false;

        public bool CanLoad(ModelFileInfo file) => true;
    }
}
