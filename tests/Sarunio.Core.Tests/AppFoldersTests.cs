using Sarunio.Backends.LlamaServer;
using Sarunio.Backends.Piper;
using Sarunio.Backends.AudioCpp;
using Sarunio.Backends.SileroVad;
using Sarunio.Backends.SmartTurn;
using Sarunio.Backends.StableDiffusion;
using Sarunio.Core.Images;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;

namespace Sarunio.Core.Tests;

/// <summary>
/// The app in one folder, as from the zip, and installed, with a program folder that is only read. The folders are the
/// same for the whole process, so these tests run when all the others are done.
/// </summary>
[CollectionDefinition(nameof(AppFoldersTests), DisableParallelization = true)]
[Collection(nameof(AppFoldersTests))]
public sealed class AppFoldersTests : IDisposable
{
    private readonly TestModelFiles _files = new();
    private readonly (string Program, string Root) _before = (AppFolders.Program, AppFolders.Root);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Program => _files.PathOf("program");

    private string Own => _files.PathOf(@"ķēde\Sarunio");

    public void Dispose()
    {
        AppFolders.UseRoot(_before.Root, _before.Program);
        _files.Dispose();
    }

    private string Make(string folder, string file)
    {
        var path = Path.GetFullPath(Path.Combine(folder, file));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, []);
        return path;
    }

    [Fact]
    public void OnlyTheMark_SeparatesWhatIsSavedFromTheProgram()
    {
        var exe = Directory.CreateDirectory(Program).FullName;
        var user = _files.PathOf("ķēde");
        Assert.Equal((Program, Program), AppFolders.Find(exe + @"\", user));

        // One in another place says nothing about this program.
        Make(_files.Folder, AppFolders.InstalledMark);
        Assert.Equal((Program, Program), AppFolders.Find(exe, user));

        Make(exe, AppFolders.InstalledMark);
        Assert.Equal((Program, Path.Combine(user, "Sarunio")), AppFolders.Find(exe + @"\", user));
        Assert.False(Directory.Exists(user));

        // A path without a beginning would be somewhere else at every start.
        Assert.Equal((Program, Program), AppFolders.Find(exe, ""));
    }

    [Fact]
    public void ABuildOutput_UsesTheRepository_AndTheMarkBesideItsOwnProgram()
    {
        Make(_files.Folder, "Sarunio.sln");
        var exe = Directory.CreateDirectory(_files.PathOf("src/App/bin")).FullName;
        Assert.Equal((_files.Folder, _files.Folder), AppFolders.Find(exe, @"C:\Users\Anna"));

        Make(exe, AppFolders.InstalledMark);
        Assert.Equal((_files.Folder, @"C:\Users\Anna\Sarunio"), AppFolders.Find(exe, @"C:\Users\Anna"));
    }

    [Fact]
    public void InOneFolder_NothingIsLookedForElsewhere()
    {
        AppFolders.UseRoot(Program);

        Assert.False(AppFolders.IsInstalled);
        Assert.Equal((Program, Path.Combine(Program, "data"), Path.Combine(Program, "models"), Path.Combine(Program, "downloads"), Path.Combine(Program, "starter")),
            (AppFolders.Root, AppFolders.Data, AppFolders.Models, AppFolders.Downloads, AppFolders.Starter));
        Assert.Equal(Path.Combine(Program, "tools", "thing"), Assert.Single(AppFolders.ListTools("thing")));
        Assert.Equal(AppFolders.Tools, AppFolders.ShippedTools);
    }

    [Fact]
    public void Installed_OnlyTheStarterAndShippedToolsAreWithTheProgram()
    {
        AppFolders.UseRoot(Own, Program);

        Assert.True(AppFolders.IsInstalled);
        Assert.All([AppFolders.Data, AppFolders.Models, AppFolders.Downloads, AppFolders.Tools, new PartInstaller(AppFolders.Root).Root], f => Assert.StartsWith(Own, f));
        Assert.All([AppFolders.Starter, AppFolders.ShippedTools, new SileroVadBackend().BuiltInModelPath, new SmartTurnBackend().BuiltInModelPath], f => Assert.StartsWith(Program, f));
        Assert.Equal([Path.Combine(Own, "tools", "thing"), Path.Combine(Program, "tools", "thing")], AppFolders.ListTools("thing"));
    }

    [Fact]
    public void Installed_EnginesFindAddedParts_AndShippedOnes()
    {
        AppFolders.UseRoot(Own, Program);
        Assert.False(new PiperBackend().IsInstalled);

        // As in a folder in which everything ships with the program.
        string[] shipped = [Make(Program, "tools/espeak-ng/espeak-ng.exe"), Make(Program, "tools/audio.cpp/audiocpp.dll"), Make(Program, "tools/stable-diffusion/stable-diffusion.dll")];
        Assert.True(new PiperBackend().IsInstalled);
        Assert.Equal([shipped[1], Path.GetDirectoryName(shipped[2])], Find());

        // What the user has added is newer.
        string[] added = [Make(Own, "tools/espeak-ng/espeak-ng.exe"), Make(Own, "tools/audio.cpp/audiocpp.dll"), Make(Own, "tools/stable-diffusion/stable-diffusion.dll")];
        Assert.Equal([added[1], Path.GetDirectoryName(added[2])], Find());
        File.Delete(shipped[0]);
        Assert.True(new PiperBackend().IsInstalled);

        static string?[] Find() => [Full(AudioLibrary.FindLibrary()), Full(StableDiffusionEngine.FindLibrary())];
        static string? Full(string? path) => path is null ? null : Path.GetFullPath(path);
    }

    [Fact]
    public void Installed_TheAddedServerIsPreferred_WhenItSuitsTheCard()
    {
        AppFolders.UseRoot(Own, Program);
        var folders = AppFolders.ListTools("llama-server");
        var nvidia = new GpuInfo("GeForce", 1, new Version(1, 3), new Version(13, 0), 12UL << 30, null);
        Assert.Empty(ServerCommand.FindServers(folders, nvidia));

        var vulkan = Make(Program, "tools/llama-server/vulkan/llama-server.exe");
        Assert.Equal((vulkan, vulkan), Find());
        var cuda = Make(Own, "tools/llama-server/cuda/llama-server.exe");
        Assert.Equal((cuda, vulkan), Find());

        // The kind of build counts more than where it is.
        File.Delete(cuda);
        cuda = Make(Program, "tools/llama-server/cuda/llama-server.exe");
        Make(Own, "tools/llama-server/vulkan/llama-server.exe");
        Assert.Equal(cuda, Find().Nvidia);

        (string? Nvidia, string? Amd) Find() => (Full(nvidia), Full(nvidia with { Name = "Radeon", CudaVersion = null }));
        string? Full(GpuInfo gpu) => ServerCommand.FindServers(folders, gpu).FirstOrDefault() is { } path ? Path.GetFullPath(path) : null;
    }

    /// <summary>The engine for AMD's toolkit is an extra: the usual one has to be there, and takes over.</summary>
    [Fact]
    public void Drawing_TriesTheEngineForAmdsToolkitFirst_WhereItHelps()
    {
        AppFolders.UseRoot(Own, Program);
        var card = new RocmCard("Radeon", "sdk");
        var failed = new HashSet<string>();
        var quicker = Path.GetDirectoryName(Make(Own, "tools/stable-diffusion-rocm/stable-diffusion.dll"))!;
        Assert.True(Assert.Throws<EngineException>(() => StableDiffusionEngine.ListLibraries(card, failed)).IsMissingPart);

        var usual = Path.GetDirectoryName(Make(Own, "tools/stable-diffusion/stable-diffusion.dll"))!;
        Assert.Equal([(quicker, card), (usual, null)], List(card));
        Assert.Equal([(usual, null)], List(null));

        failed.UnionWith(StableDiffusionEngine.ListLibraries(card, failed).Take(1).Select(l => l.Folder));
        Assert.Equal([(usual, null)], List(card));

        (string, RocmCard?)[] List(RocmCard? rocm) => [.. StableDiffusionEngine.ListLibraries(rocm, failed).Select(l => (Path.GetFullPath(l.Folder), l.Rocm))];
    }

    /// <summary>Both are damaged here, so the last word is that of the usual one, and the other is not blamed.</summary>
    [Fact]
    public async Task Drawing_GoesOnToTheUsualEngine_WhenTheOneForAmdsToolkitDoesNotStart()
    {
        AppFolders.UseRoot(Own, Program);
        Make(Own, "tools/stable-diffusion-rocm/stable-diffusion.dll");
        Make(Own, "tools/stable-diffusion/stable-diffusion.dll");
        Make(Own, "sdk/bin/hipblaslt.dll");
        var failed = new HashSet<string>();
        await using var engine = new StableDiffusionEngine(failed);
        var options = new ImageModelOptions(Make(Own, "model.safetensors"), new ImageModelShape(ImageModelFamily.StableDiffusionXl, true, true), new ModelSettings(), true)
        {
            Rocm = new RocmCard("Radeon", Path.Combine(Own, @"sdk\bin")),
        };

        var error = await Assert.ThrowsAsync<EngineException>(() => engine.LoadAsync(options, Ct));

        Assert.True(File.Exists(Path.Combine(Own, "tools/stable-diffusion-rocm/libhipblaslt.dll")));
        Assert.Contains(RunNotes.Read().Problems, p => p.What.Contains("(rocm) did not start"));
        Assert.DoesNotContain("AMD", error.Message);
        Assert.Empty(failed);
    }

    [Fact]
    public async Task ModelsCannotGoIntoTheFolderOfAnInstalledProgram()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Program, "my models")).FullName;
        AppFolders.UseRoot(Own, Program);

        var error = await Assert.ThrowsAsync<IOException>(() => ModelsFolder.ChooseAsync(AppFolders.Data, folder, Ct));
        Assert.Contains(Program, error.Message);
        Assert.False(Directory.Exists(AppFolders.Data));

        // From the zip it is one folder, and moves as a whole.
        AppFolders.UseRoot(Program);
        Assert.True((await ModelsFolder.ChooseAsync(AppFolders.Data, folder, Ct)).IsChosen);
    }

    /// <summary>Someone removed the engine but kept the model.</summary>
    [Fact]
    public async Task AudioEngine_IsMissing_SaysSo()
    {
        AppFolders.UseRoot(Own, Program);
        var description = new Dictionary<string, object> { ["general.architecture"] = "audiocpp", ["audiocpp.model_spec.json"] = """{"family":"some","tasks":["tts","asr"]}""" };
        var file = _files.WriteGguf("some.gguf", description, ("some.weight", [4, 4], 16));
        await using var voice = new VoiceBackend().CreateEngine();
        await using var hearing = new HearingBackend().CreateEngine();

        foreach (var load in new Func<Task>[] { () => voice.LoadAsync(file, Ct), () => hearing.LoadAsync(file, true, Ct), () => voice.LoadAsync(file, Ct) })
        {
            Assert.Contains(AudioLibrary.PartName, (await Assert.ThrowsAsync<EngineException>(load)).Message);
        }
    }

    [Fact]
    public void FirstStart_MakesTheFolder_AndSaysWhereItIs()
    {
        AppFolders.UseRoot(Own, Program);
        var models = ModelsFolder.DefaultFor(AppFolders.Data);

        var facts = PcCheck.Look(new HardwareInfo("CPU", 8, 1, 1, []), Own, models);

        Assert.True(facts.CanWrite && facts.IsInstalled && Directory.Exists(Own));
        Assert.Empty(Directory.GetFileSystemEntries(Own));
        var good = PcCheck.Run(facts).Single(c => c.Title == "Folder of the app");
        Assert.Equal((CheckLevel.Good, $"{Own}. Everything is kept here, apart from the program itself."), (good.Level, good.Detail));

        // It has its fixed place, so moving the program would not help.
        var problem = PcCheck.Run(facts with { CanWrite = false }).Single(c => c.Title == "Folder of the app");
        Assert.Equal((CheckLevel.Problem, false), (problem.Level, problem.Detail.Contains("Documents")));
        Assert.Contains("write-protected", problem.Detail);
    }
}
