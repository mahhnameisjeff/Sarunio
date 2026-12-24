using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.Core.Models;

namespace Sarunio.App.ViewModels;

/// <param name="Id">Empty for "none".</param>
public sealed record ModelOption(string Id, string Name)
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;
}

/// <summary>One profile: which model does which job. Every change is stored right away.</summary>
public sealed partial class ProfileItemViewModel : ObservableObject
{
    private readonly ModelsViewModel _owner;
    private readonly bool _isReady;

    public ProfileItemViewModel(ModelsViewModel owner, ModelProfile profile, bool isActive)
    {
        (_owner, Profile, Name, IsActive) = (owner, profile, profile.Name, isActive);
        string Find(ModelRole role) => profile.Models.FirstOrDefault(m => owner.RoleOf(m.Id) == role)?.Id ?? "";
        (Chat, SpeechToText, Voice, Image) = (Find(ModelRole.Chat), Find(ModelRole.Stt), Find(ModelRole.Tts), Find(ModelRole.Image));
        ContextSize = profile.Models.FirstOrDefault(m => m.Id == Chat)?.ContextSize;
        _isReady = true;
    }

    public ModelProfile Profile { get; private set; }

    public IReadOnlyList<ModelOption> ChatOptions => _owner.OptionsFor(ModelRole.Chat);

    public IReadOnlyList<ModelOption> SpeechOptions => _owner.OptionsFor(ModelRole.Stt);

    public IReadOnlyList<ModelOption> VoiceOptions => _owner.OptionsFor(ModelRole.Tts);

    public IReadOnlyList<ModelOption> ImageOptions => _owner.OptionsFor(ModelRole.Image);

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial string Chat { get; set; }

    [ObservableProperty]
    public partial string SpeechToText { get; set; }

    [ObservableProperty]
    public partial string Voice { get; set; }

    [ObservableProperty]
    public partial string Image { get; set; }

    /// <summary>Null uses the chat model's own setting.</summary>
    [ObservableProperty]
    public partial double? ContextSize { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUse))]
    public partial bool IsActive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUse))]
    public partial bool IsSwitching { get; set; }

    public bool CanUse => !IsActive && !IsSwitching;

    [ObservableProperty]
    public partial FitLevel? Level { get; set; }

    [ObservableProperty]
    public partial double FitShare { get; set; }

    [ObservableProperty]
    public partial string FitText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsVerified { get; set; }

    /// <summary>Whether the models were checked together; empty while a model is missing.</summary>
    [ObservableProperty]
    public partial string Verification { get; set; } = "";

    /// <summary>What the check measured.</summary>
    [ObservableProperty]
    public partial string VerificationDetails { get; set; } = "";

    protected override async void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_isReady || e.PropertyName is not (nameof(Name) or nameof(Chat) or nameof(SpeechToText) or nameof(Voice) or nameof(Image) or nameof(ContextSize)))
        {
            return;
        }

        var before = Profile.Models.Select(m => m.Id).ToList();
        Profile = Profile with
        {
            Name = string.IsNullOrWhiteSpace(Name) ? Profile.Name : Name.Trim(),
            Models =
            [
                .. new[] { Chat, SpeechToText, Voice, Image }.Where(id => !string.IsNullOrEmpty(id))
                    .Select(id => new ProfileModel(id, id == Chat ? (int?)ContextSize : null)),

                // What has no box here, such as the model for remembering by meaning, stays as it is.
                .. Profile.Models.Where(m => _owner.RoleOf(m.Id) is { } role and not (ModelRole.Chat or ModelRole.Stt or ModelRole.Tts or ModelRole.Image)),
            ],
        };
        await _owner.StoreAsync(this, hasOtherModels: !before.SequenceEqual(Profile.Models.Select(m => m.Id)));
    }

    [RelayCommand]
    private Task UseAsync() => _owner.UseAsync(this);

    [RelayCommand]
    private Task DeleteAsync() => _owner.DeleteAsync(this);
}
