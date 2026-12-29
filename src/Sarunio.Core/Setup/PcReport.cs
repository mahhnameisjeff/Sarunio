using System.Globalization;
using System.Text;
using Sarunio.Core.Models;

namespace Sarunio.Core.Setup;

/// <summary>What the report is made of.</summary>
/// <param name="Version">Of the app.</param>
/// <param name="Build">Build number of Windows.</param>
/// <param name="Engines">What each engine says about the graphics cards; see <see cref="IBackendFactory.ListCardsAsync"/>.</param>
public sealed record ReportFacts(string Version, DateOnly Day, int Build, bool IsInstalled, HardwareInfo Hardware, IReadOnlyList<string> Engines,
    IReadOnlyList<ModelRun> Runs, IReadOnlyList<EngineProblem> Problems, IReadOnlyList<LongWait> Waits);

/// <summary>
/// A text about this PC and how the models run on it, which the user can give to someone who helps, or to those who make the app
/// and do not have such a graphics card. The app sends it nowhere. It holds no conversations, no names and no folders.
/// </summary>
public static class PcReport
{
    /// <summary>Asks the engines what they see, which takes a moment, so not for the UI thread.</summary>
    /// <param name="version">Of the app.</param>
    public static async Task<string> CreateAsync(string version, HardwareInfo hardware, BackendRegistry backends, CancellationToken ct)
    {
        var engines = new List<string>();
        foreach (var backend in backends.All.Where(b => b.IsInstalled))
        {
            engines.AddRange(await backend.ListCardsAsync(ct).ConfigureAwait(false));
        }

        var (runs, problems, waits) = RunNotes.Read();
        return Write(new ReportFacts(version, DateOnly.FromDateTime(DateTime.Now), Environment.OSVersion.Version.Build, AppFolders.IsInstalled, hardware, engines, runs, problems, waits));
    }

    internal static string Write(ReportFacts facts)
    {
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');
        void Title(string title) => text.Append('\n').Append(title).Append('\n');

        Line($"Sarunio {facts.Version}, report about a PC, {facts.Day:yyyy-MM-dd}");

        var hardware = facts.Hardware;
        Title("PC");
        Line($"  Windows build {facts.Build}, the app {(facts.IsInstalled ? "is installed" : "runs from its own folder")}");
        Line($"  {hardware.CpuName}, {hardware.LogicalProcessors} threads");
        Line($"  RAM {RunNotes.Size((long)hardware.TotalRamBytes)}, {RunNotes.Size((long)hardware.FreeRamBytes)} free");

        Title("Graphics cards");
        var used = MemoryBudget.ChooseGpu(hardware);
        foreach (var gpu in hardware.Gpus)
        {
            Line($"  {gpu.Name}{(gpu.Luid == used?.Luid ? ", used for models" : "")}");
            Line($"    {RunNotes.Size((long)gpu.TotalVramBytes)}, {(gpu.FreeVramBytes is { } free ? $"{RunNotes.Size((long)free)} free" : "free memory unknown")}, {(gpu.IsIntegrated ? "part of the processor" : "separate card")}");
            Line($"    {(gpu.SupportsVulkan ? $"Vulkan {gpu.VulkanVersion}" : "no Vulkan")}, {(gpu.SupportsCuda ? $"CUDA {gpu.CudaVersion}" : "no CUDA")}, driver {gpu.DriverVersion?.ToString() ?? "unknown"}{(hardware.Rocm?.Name == gpu.Name ? ", AMD's toolkit is installed" : "")}");
        }

        if (used is null)
        {
            Line($"  {(hardware.Gpus.Count == 0 ? "None" : "None that can be used")}, so the processor does the work");
        }

        Title("What the chat engine sees");
        foreach (var line in facts.Engines.DefaultIfEmpty("It is not installed"))
        {
            Line($"  {PrivateWords.Remove(line)}");
        }

        Title("Models since the app was started");
        foreach (var run in facts.Runs)
        {
            Line($"  {NameOf(run.Role)}: {run.Model}, {run.Place}");
            Line($"    {run.Describe()}");
        }

        if (facts.Runs.Count == 0)
        {
            Line($"  None yet");
        }

        Title("Problems since the app was started");
        foreach (var problem in facts.Problems)
        {
            Line($"  {problem.Time:HH:mm} {problem.What}");
            foreach (var line in problem.Log)
            {
                Line($"    {line}");
            }
        }

        if (facts.Problems.Count == 0)
        {
            Line($"  None");
        }

        Title("Long waits since the app was started");
        foreach (var wait in facts.Waits)
        {
            Line($"  {wait.Time:HH:mm:ss} {wait.What}");
        }

        if (facts.Waits.Count == 0)
        {
            Line($"  None");
        }

        return text.ToString();
    }

    private static string NameOf(ModelRole role) => role switch
    {
        ModelRole.Chat => "Chat",
        ModelRole.Stt => "Speech recognition",
        ModelRole.Tts => "Voice",
        ModelRole.Image => "Pictures",
        ModelRole.Embedding => "Remembering",
        _ => role.ToString(),
    };
}
