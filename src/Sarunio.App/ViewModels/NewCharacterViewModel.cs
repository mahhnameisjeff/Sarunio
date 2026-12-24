using CommunityToolkit.Mvvm.ComponentModel;
using Sarunio.Core.Characters;
using Sarunio.Core.Voice;

namespace Sarunio.App.ViewModels;

/// <summary>A choice for the voice of a character that is still to be written.</summary>
public sealed record NewVoiceOption(VoiceGender? Gender, string Name)
{
    public static IReadOnlyList<NewVoiceOption> All { get; } = [new(null, "Let Sarunio choose"), new(VoiceGender.Female, "Female"), new(VoiceGender.Male, "Male")];

    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;
}

/// <summary>
/// What the user says about a character that the chat model is to write; see <see cref="CharacterNotes"/>. It stays after the
/// character is written, so the user can change a word and try again.
/// </summary>
public sealed partial class NewCharacterViewModel : ObservableObject
{
    private const int Neutral = -Relationship.Lowest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWrite), nameof(IsFilled))]
    public partial string Description { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilled))]
    public partial string World { get; set; } = "";

    /// <summary>The optional fields are shown.</summary>
    [ObservableProperty]
    public partial bool ShowsDetails { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilled))]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilled))]
    public partial NewVoiceOption Voice { get; set; } = NewVoiceOption.All[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilled))]
    public partial string UserRole { get; set; } = "";

    /// <summary>Index in <see cref="CharacterItemViewModel.RelationshipLevels"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilled))]
    public partial int RelationshipLevel { get; set; } = Neutral;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilled))]
    public partial string Looks { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilled))]
    public partial string Speech { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilled))]
    public partial string Facts { get; set; } = "";

    /// <summary>It starts as in Settings.</summary>
    [ObservableProperty]
    public partial NarrationAmount Narration { get; set; }

    public bool CanWrite => !string.IsNullOrWhiteSpace(Description);

    /// <summary>There is something to clear. Narration does not count, because it is never empty.</summary>
    public bool IsFilled => ToNotes() != new CharacterNotes("");

    public CharacterNotes ToNotes() => new(Description)
    {
        World = World,
        Name = Name,
        Gender = Voice.Gender,
        UserRole = UserRole,
        Closeness = RelationshipLevel - Neutral,
        Looks = Looks,
        Speech = Speech,
        Facts = Facts,
    };

    /// <param name="narration">As in Settings.</param>
    public void Clear(NarrationAmount narration)
    {
        (Description, World, Name, Voice, UserRole) = ("", "", "", NewVoiceOption.All[0], "");
        (RelationshipLevel, Looks, Speech, Facts, Narration) = (Neutral, "", "", "", narration);
    }
}
