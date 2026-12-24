using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Sarunio.App.Services;
using Sarunio.Core;
using Sarunio.Core.Models;

namespace Sarunio.App.ViewModels;

/// <summary>The status bar: how full the GPU's memory is, measured every two seconds.</summary>
public sealed partial class StatusViewModel : ObservableObject
{
    /// <summary>The timer comes this much late at most while the window reacts.</summary>
    private static readonly TimeSpan LongestDelay = TimeSpan.FromSeconds(1.5);

    private readonly AppServices _services;
    private readonly DispatcherTimer _timer;
    private long _tickedAt;
    private bool _isMeasuring;

    public StatusViewModel(AppServices services, ChatViewModel chat, FirstRunViewModel setup)
    {
        (_services, Chat, Setup) = (services, chat, setup);
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) =>
        {
            NoteStuckWindow();
            await MeasureAsync();
        };
    }

    public ChatViewModel Chat { get; }

    /// <summary>A download goes on while another screen is open.</summary>
    public FirstRunViewModel Setup { get; }

    [ObservableProperty]
    public partial string GpuMemory { get; private set; } = "";

    [ObservableProperty]
    public partial double GpuShare { get; private set; }

    [ObservableProperty]
    public partial FitLevel GpuLevel { get; private set; }

    [ObservableProperty]
    public partial string GpuName { get; private set; } = "";

    public async Task StartAsync()
    {
        _tickedAt = Stopwatch.GetTimestamp();
        _timer.Start();
        await MeasureAsync();
    }

    public void Stop() => _timer.Stop();

    /// <summary>While the window is stuck it does not see a key being let go either, so this belongs to what makes an answer late.</summary>
    private void NoteStuckWindow()
    {
        var late = Stopwatch.GetElapsedTime(_tickedAt) - _timer.Interval;
        _tickedAt = Stopwatch.GetTimestamp();
        if (late > LongestDelay)
        {
            var text = string.Create(CultureInfo.InvariantCulture, $"The window did not react for {late.TotalSeconds:F1} s, or the PC slept");
            DebugLog.Write("Window", text);
            RunNotes.AddWait(text);
        }
    }

    private async Task MeasureAsync()
    {
        if (_isMeasuring)
        {
            return;
        }

        _isMeasuring = true;
        try
        {
            var hardware = await _services.MeasureAsync();
            if (MemoryBudget.ChooseGpu(hardware) is not { } gpu || MemoryBudget.ForSetup(hardware).GpuBytes == 0)
            {
                GpuMemory = "No GPU for models";
                return;
            }

            GpuName = gpu.Name;
            var total = gpu.TotalVramBytes / (double)(1UL << 30);
            if (gpu.FreeVramBytes is not { } free)
            {
                GpuMemory = $"{total:F1} GB GPU memory";
                return;
            }

            var used = total - (free / (double)(1UL << 30));
            GpuShare = used / total;
            GpuLevel = GpuShare switch { > 0.97 => FitLevel.Red, > 0.9 => FitLevel.Yellow, _ => FitLevel.Green };
            GpuMemory = $"GPU memory {used:F1} of {total:F1} GB";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            GpuMemory = "";
        }
        finally
        {
            _isMeasuring = false;
        }
    }
}
