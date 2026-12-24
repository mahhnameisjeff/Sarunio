using System.Globalization;
using System.Runtime.InteropServices;

namespace Sarunio.Core.Models;

/// <summary>
/// The one graphics card all engines use on a PC with several: the user's choice, or the best one. Left alone, each engine
/// takes the first one of its driver, which on many laptops is the slow one, and nothing would count its memory.
/// </summary>
public static partial class GraphicsCard
{
    /// <summary>
    /// All engines that use Vulkan are built on ggml, which only sees the cards named here, by their place in the list of the
    /// driver. Read once, when an engine first looks for cards, and handed on to programs the app starts.
    /// </summary>
    private const string VisibleCards = "GGML_VK_VISIBLE_DEVICES";

    /// <summary>What to call each card in a list and in the settings. Cards of the same name get a number.</summary>
    public static IReadOnlyList<(string Name, GpuInfo Card)> List(HardwareInfo hardware) =>
        [.. hardware.Gpus.Where(g => g.VulkanIndex is not null).OrderBy(g => g.VulkanIndex).GroupBy(g => g.Name)
            .SelectMany(same => same.Select((g, i) => (same.Count() == 1 ? g.Name : $"{g.Name} ({i + 1})", g)))];

    /// <summary>
    /// Finds the user's card again. Without one, or when it is no longer there, the best is chosen by its whole memory, so
    /// that a game which is open at the start does not decide. A PC with only one needs no choice.
    /// </summary>
    /// <param name="name">From <see cref="List"/>; null leaves it to the app.</param>
    public static HardwareInfo Choose(HardwareInfo hardware, string? name)
    {
        var cards = List(hardware);
        var card = cards.FirstOrDefault(c => c.Name == name).Card ?? (cards.Count > 1 ? MemoryBudget.ChooseGpuForSetup(hardware) : null);
        return hardware with { ChosenGpu = card?.Luid };
    }

    /// <summary>Tells every engine to use the card from <see cref="Choose"/>. Only works before the first of them is loaded.</summary>
    public static HardwareInfo Use(HardwareInfo hardware, string? name)
    {
        hardware = Choose(hardware, name);
        if (hardware.Gpus.FirstOrDefault(g => g.Luid == hardware.ChosenGpu)?.VulkanIndex is { } index)
        {
            var value = index.ToString(CultureInfo.InvariantCulture);
            Environment.SetEnvironmentVariable(VisibleCards, value);

            // .NET tells Windows, and so programs that are started. Libraries in this process ask the C runtime, which has a copy of its own.
            _ = PutVariable(VisibleCards, value);
        }

        return hardware;
    }

    [LibraryImport("ucrtbase.dll", EntryPoint = "_wputenv_s", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int PutVariable(string name, string value);
}
