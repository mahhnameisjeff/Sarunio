using CommunityToolkit.Mvvm.ComponentModel;
using Sarunio.Core;

namespace Sarunio.App.Services;

/// <summary>
/// Whether the user chooses the models; see <see cref="AppSettings.ChoosesModels"/>. Screens leave out what is of no use to
/// all others, and speak of what a model does and not of its name. Changed on the UI thread only.
/// </summary>
public sealed partial class Mode : ObservableObject
{
    public static Mode Current { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSimple))]
    public partial bool ChoosesModels { get; set; } = true;

    public bool IsSimple => !ChoosesModels;
}
