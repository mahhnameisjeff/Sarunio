using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

public class BackendRegistryTests
{
    [Fact]
    public void TryGet_FindsBackendByRoleAndId_IgnoringCase()
    {
        var registry = new BackendRegistry();
        var backend = new FakeBackend(ModelRole.Tts, "kokoro");
        registry.Register(backend);

        Assert.True(registry.TryGet(ModelRole.Tts, "Kokoro", out var found));
        Assert.Same(backend, found);
        Assert.False(registry.TryGet(ModelRole.Chat, "kokoro", out _));
        Assert.False(registry.TryGet(ModelRole.Tts, "piper", out _));
    }

    [Fact]
    public void Register_RejectsSameIdTwiceForOneRole()
    {
        var registry = new BackendRegistry();
        registry.Register(new FakeBackend(ModelRole.Tts, "onnx"));
        registry.Register(new FakeBackend(ModelRole.Vad, "onnx"));

        var error = Assert.Throws<InvalidOperationException>(() => registry.Register(new FakeBackend(ModelRole.Tts, "ONNX")));

        Assert.Contains("ONNX", error.Message);
        Assert.Equal(2, registry.All.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Register_RejectsBlankId(string id) =>
        Assert.Throws<ArgumentException>(() => new BackendRegistry().Register(new FakeBackend(ModelRole.Chat, id)));

    [Fact]
    public void All_IsOrderedByRoleThenId()
    {
        var registry = new BackendRegistry();
        registry.Register(new FakeBackend(ModelRole.Tts, "piper"));
        registry.Register(new FakeBackend(ModelRole.Tts, "kokoro"));
        registry.Register(new FakeBackend(ModelRole.Chat, "llama-server"));

        Assert.Equal(["llama-server", "kokoro", "piper"], registry.All.Select(b => b.Id));
        Assert.Equal(["kokoro", "piper"], registry.ForRole(ModelRole.Tts).Select(b => b.Id));
        Assert.Empty(registry.ForRole(ModelRole.Image));
    }

    [Fact]
    public void RegisterAssembly_FindsPublicFactoriesOnly()
    {
        var registry = new BackendRegistry();
        registry.RegisterAssembly(typeof(DiscoverableBackend).Assembly);

        Assert.IsType<DiscoverableBackend>(Assert.Single(registry.All));
    }

    [Fact]
    public void Discover_RegistersEveryShippedBackend()
    {
        var registry = BackendRegistry.Discover(AppContext.BaseDirectory);

        // An engine that someone adds for themselves is welcome too.
        Assert.Superset(
            new HashSet<(ModelRole, string)>
            {
                (ModelRole.Chat, "llama-server"),
                (ModelRole.Stt, "whisper"),
                (ModelRole.Vad, "silero-vad"),
                (ModelRole.Vad, "smart-turn"),
                (ModelRole.Tts, "kokoro"),
                (ModelRole.Tts, "piper"),
                (ModelRole.Tts, "audio.cpp"),
                (ModelRole.Stt, "audio.cpp"),
                (ModelRole.Image, "stable-diffusion"),
                (ModelRole.Embedding, "llama-server"),
            },
            registry.All.Select(b => (b.Role, b.Id)).ToHashSet());
        Assert.All(registry.All, b => Assert.NotEmpty(b.SourceKinds));
    }

    private sealed class FakeBackend(ModelRole role, string id) : IBackendFactory
    {
        public ModelRole Role => role;

        public string Id => id;

        public string DisplayName => id;

        public IReadOnlyList<ModelSourceKind> SourceKinds => [ModelSourceKind.File];

        public string FileTypes => "any file";

        public bool UsesGpu => false;

        public bool CanLoad(ModelFileInfo file) => true;
    }
}

/// <summary>The only public factory in this assembly, for the assembly scan test.</summary>
public sealed class DiscoverableBackend : IBackendFactory
{
    public ModelRole Role => ModelRole.Chat;

    public string Id => "discoverable";

    public string DisplayName => "Discoverable";

    public IReadOnlyList<ModelSourceKind> SourceKinds => [ModelSourceKind.File];

    public string FileTypes => "any file";

    public bool UsesGpu => false;

    public bool CanLoad(ModelFileInfo file) => true;
}
