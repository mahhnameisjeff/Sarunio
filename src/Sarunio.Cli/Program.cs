using System.CommandLine;
using Sarunio.Cli;
using Sarunio.Core.Models;
using static Sarunio.Cli.Output;

var hw = new Command("hw", "List the GPUs, their compute APIs and free VRAM.");
hw.SetAction((_, ct) => ShowHardwareAsync(ct));

var report = new Command("report", "Write the report about this PC that the app shows under Settings > About.");
report.SetAction((_, ct) => WriteReportAsync(ct));

var backends = new Command("backends", "List the registered backends.");
backends.SetAction(_ => ShowBackends());

var root = new RootCommand("Sarunio console harness: tries any part of the engine without the app.")
{
    hw,
    report,
    backends,
    FoldersCommand.Create(),
    ModelsCommand.Create(),
    CharactersCommand.Create(),
    FilesCommand.Create(),
    ConversationsCommand.Create(),
    MemoryCommand.Create(),
    ChatCommand.Create(),
    ConnectCommand.Create(),
    SoakCommand.Create(),
    PortraitCommand.Create(),
    SpeakCommand.CreateSpeak(),
    SpeakCommand.CreateVoices(),
    SpeakCommand.CreatePronounce(),
    ListenCommand.CreateListen(),
    ListenCommand.CreateMics(),
    VerifyCommand.Create(),
    PlanCommand.Create(),
};
return await root.Parse(args).InvokeAsync();

static async Task<int> ShowHardwareAsync(CancellationToken ct)
{
    var hardware = await HardwareInfo.DetectAsync(ct);
    Console.WriteLine($"CPU    {hardware.CpuName} ({hardware.LogicalProcessors} threads)");
    Console.WriteLine($"RAM    {Gb(hardware.FreeRamBytes)} free of {Gb(hardware.TotalRamBytes)}");

    if (hardware.Gpus.Count == 0)
    {
        Console.WriteLine("GPU    none found; models will run on the CPU");
    }

    for (var i = 0; i < hardware.Gpus.Count; i++)
    {
        var gpu = hardware.Gpus[i];
        var free = gpu.FreeVramBytes is { } bytes ? Gb(bytes) : "unknown";
        Console.WriteLine();
        Console.WriteLine($"GPU {i}  {gpu.Name}");
        Console.WriteLine($"       API   {DescribeApis(gpu)}{(hardware.Rocm?.Name == gpu.Name ? ", ROCm for pictures" : "")}");
        if (gpu.IsIntegrated)
        {
            Console.WriteLine("       KIND  part of the processor");
        }

        Console.WriteLine($"       VRAM  {free} free of {Gb(gpu.TotalVramBytes)}");
    }

    if (MemoryBudget.ChooseGpu(GraphicsCard.Choose(hardware, null)) is { } best)
    {
        Console.WriteLine();
        Console.WriteLine($"Models run on {best.Name}{(MemoryBudget.HasUsefulGpu(hardware) ? "" : ", but it is too small to do most of the work")}");
    }

    return 0;
}

static async Task<int> WriteReportAsync(CancellationToken ct)
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var version = typeof(ModelManager).Assembly.GetName().Version?.ToString(3) ?? "";
    Console.Write(await Sarunio.Core.Setup.PcReport.CreateAsync(version, await Commands.DetectAsync(ct), BackendRegistry.Discover(AppContext.BaseDirectory), ct));
    return 0;
}

static int ShowBackends()
{
    var registered = BackendRegistry.Discover(AppContext.BaseDirectory).All;
    const string row = "{0,-9} {1,-17} {2,-21} {3}";
    Console.WriteLine(row, "ROLE", "ID", "NAME", "MODEL SOURCE");
    foreach (var backend in registered)
    {
        Console.WriteLine(row, backend.Role.ToString().ToLowerInvariant(), backend.Id, backend.DisplayName,
            string.Join(", ", backend.SourceKinds.Select(k => k.ToString().ToLowerInvariant())));
    }

    return registered.Count > 0 ? 0 : 1;
}

static string DescribeApis(GpuInfo gpu)
{
    var apis = new List<string>();
    if (gpu.SupportsVulkan)
    {
        apis.Add($"Vulkan {gpu.VulkanVersion}");
    }

    if (gpu.SupportsCuda)
    {
        apis.Add($"CUDA {gpu.CudaVersion}");
    }

    return apis.Count > 0 ? string.Join(", ", apis) : "none";
}
