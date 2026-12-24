using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core.Characters;
using Sarunio.Core.Voice;

namespace Sarunio.App.ViewModels;

/// <summary>One of the character's pictures in the editor.</summary>
public sealed partial class PictureItemViewModel(string path) : ObservableObject
{
    public string Path => path;

    [ObservableProperty]
    public partial ImageSource? Thumbnail { get; set; }

    [ObservableProperty]
    public partial bool IsPortrait { get; set; }
}

/// <summary>One thing the character remembers about the user, or noted in the conversation.</summary>
/// <param name="stored">As it is stored; null for a new one.</param>
/// <param name="isPinned">The user wants the character never to forget it.</param>
/// <param name="toStored">Turns names into placeholders.</param>
/// <param name="change">Stores a change: the old fact or null, and the new one or null.</param>
/// <param name="pin">Stores whether the character may forget it; null for notes, which cannot be pinned.</param>
public sealed partial class MemoryItemViewModel(
    string text, string? stored, bool isPinned, Func<string, string> toStored, Func<string?, string?, Task> change, Func<string, bool, Task>? pin,
    Action<MemoryItemViewModel> remove) : ObservableObject
{
    private string? _stored = stored;

    [ObservableProperty]
    public partial string Text { get; set; } = text;

    [ObservableProperty]
    public partial bool IsPinned { get; set; } = isPinned;

    async partial void OnIsPinnedChanged(bool value)
    {
        if (_stored is { } fact && pin is not null)
        {
            await pin(fact, value);
        }
    }

    async partial void OnTextChanged(string value)
    {
        // An empty box is the user in the middle of something. Removing has its own button.
        if (toStored(value) is { Length: > 0 } updated && updated != _stored)
        {
            (var old, _stored) = (_stored, updated);
            if (old is null && IsPinned && pin is not null)
            {
                await pin(updated, true);
            }
            else
            {
                await change(old, updated);
            }
        }
    }

    [RelayCommand]
    private async Task RemoveAsync()
    {
        remove(this);
        if (_stored is { } old)
        {
            _stored = null;
            await change(old, null);
        }
    }
}

/// <summary>A rule the user added while talking.</summary>
public sealed partial class ChangeItemViewModel(string rule, string text, Action<ChangeItemViewModel> remove) : ObservableObject
{
    /// <summary>As it is stored.</summary>
    public string Rule => rule;

    public string Text => text;

    [RelayCommand]
    private void Remove() => remove(this);
}

/// <summary>One character in the editor. Every change is stored right away.</summary>
public sealed partial class CharacterItemViewModel : ObservableObject
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;

    /// <summary>What the voice that was made last says; null when none was made here.</summary>
    private string? _sampleText;

    private readonly CharactersViewModel _owner;
    private readonly bool _isReady;

    public CharacterItemViewModel(CharactersViewModel owner, Character character, ImageSource? portrait)
    {
        (_owner, Character, Portrait) = (owner, character, portrait);
        (Name, Persona, Scenario, Style) = (character.Name, character.Persona, character.Scenario, character.Style);
        PortraitPrompt = character.PortraitPrompt;
        (VoiceModel, VoiceId, Speed) = (owner.FindVoiceModelId(character.Voice), character.Voice?.VoiceId ?? "", character.Voice?.Speed ?? 1);
        (Manner, VoiceDescription) = (character.Voice?.Manner ?? "", character.Voice?.Description ?? "");
        ChatModel = character.ModelOverrides.Chat ?? "";
        (RemembersUser, KnowsAboutUser, Narration) = (character.RemembersUser, character.KnowsAboutUser, character.NarrationAmount);
        Narrator = NarratorChoice.KeyOf(character.Narrator);
        PronunciationText = Pronunciation.Show(character.Pronunciations);
        Changes = [.. character.Changes.Select(c => new ChangeItemViewModel(c, LastingMemory.Show(c, character.Name, "you"), RemoveChange))];
        Facts = LoreLines.Show(character.Lore);
        _isReady = true;
    }

    public Character Character { get; private set; }

    /// <summary>It is in the recycle bin, so nothing about it is stored any more.</summary>
    internal bool IsDeleted { get; set; }

    /// <summary>What the character knows, one fact per line; see <see cref="LoreLines"/>.</summary>
    [ObservableProperty]
    public partial string Facts { get; set; }

    /// <summary>What the user changed while talking, oldest first.</summary>
    public ObservableCollection<ChangeItemViewModel> Changes { get; }

    private async void RemoveChange(ChangeItemViewModel item)
    {
        Changes.Remove(item);
        await StoreAsync();
    }

    /// <summary>What the character remembers about the user: first what it never forgets, then what it learned, each oldest first.</summary>
    public ObservableCollection<MemoryItemViewModel> Memory { get; } = [];

    /// <summary>What the character noted in the conversation it is in, once that got long: first what happened, then where they are, then facts.</summary>
    public ObservableCollection<MemoryItemViewModel> Notes { get; } = [];

    [ObservableProperty]
    public partial bool HasNotes { get; private set; }

    /// <param name="conversationId">The conversation the notes belong to.</param>
    internal void ShowNotes(long conversationId, ConversationNotes notes)
    {
        Notes.Clear();
        foreach (var note in notes.Events.Append(notes.FindPlace(Scenario)).Concat(notes.Facts).Where(n => n.Length > 0))
        {
            Notes.Add(new MemoryItemViewModel(note, note, isPinned: false, shown => shown.ReplaceLineEndings(" ").Trim(),
                (old, updated) => _owner.ChangeNoteAsync(conversationId, old!, updated), pin: null,
                item =>
                {
                    Notes.Remove(item);
                    HasNotes = Notes.Count > 0;
                }));
        }

        HasNotes = Notes.Count > 0;
    }

    [ObservableProperty]
    public partial bool RemembersUser { get; set; }

    /// <summary>Knows what the user wrote about themselves in Settings.</summary>
    [ObservableProperty]
    public partial bool KnowsAboutUser { get; set; }

    public static IReadOnlyList<NarrationOption> Narrations => NarrationOption.All;

    /// <summary>How much it also writes what it does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Narrates))]
    public partial NarrationAmount Narration { get; set; }

    public bool Narrates => Narration != NarrationAmount.None;

    /// <summary>Who reads that aloud, as one of <see cref="CharactersViewModel.Narrators"/>; null only while the list changes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNarrationRead))]
    public partial string? Narrator { get; set; }

    public bool IsNarrationRead => _owner.IsNarrationRead(Narrator ?? NarratorChoice.KeyOf(Character.Narrator));

    /// <summary>Chooses the narrator in a list that was just filled again; see <see cref="ShowVoice"/>.</summary>
    public void ShowNarrator()
    {
        var key = NarratorChoice.KeyOf(Character.Narrator);
        if (Narrator == key)
        {
            OnPropertyChanged(nameof(Narrator));
        }
        else
        {
            Narrator = key;
        }

        OnPropertyChanged(nameof(IsNarrationRead));
    }

    [ObservableProperty]
    public partial bool HasMemory { get; private set; }

    /// <summary>Levels of <see cref="Relationship"/>, coldest first.</summary>
    public static IReadOnlyList<string> RelationshipLevels => Relationship.LevelNames;

    /// <summary>Index in <see cref="RelationshipLevels"/>.</summary>
    [ObservableProperty]
    public partial int RelationshipLevel { get; set; } = -Relationship.Lowest;

    /// <summary>How they feel about the user, with names.</summary>
    [ObservableProperty]
    public partial string Feeling { get; set; } = "";

    /// <summary>Set while the stored relationship is shown, so showing it does not store it again.</summary>
    private bool _isShowingRelationship;

    private Relationship _relationship = Relationship.None;

    async partial void OnRelationshipLevelChanged(int value) => await StoreRelationshipAsync();

    async partial void OnFeelingChanged(string value) => await StoreRelationshipAsync();

    private async Task StoreRelationshipAsync()
    {
        var updated = Relationship.Of(RelationshipLevel + Relationship.Lowest, LastingMemory.ToStored(Feeling, Character.Name, _userName));
        if (_isShowingRelationship || updated == _relationship)
        {
            return;
        }

        _relationship = updated;
        await _owner.ChangeRelationshipAsync(this, updated);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Initial))]
    public partial ImageSource? Portrait { get; set; }

    public string Initial => Portrait is null && Name.Length > 0 ? Name[..1] : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Initial))]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial string Persona { get; set; }

    [ObservableProperty]
    public partial string Scenario { get; set; }

    [ObservableProperty]
    public partial string Style { get; set; }

    /// <summary>Characters of text that leave little room for the conversation with the usual context of 8,192 tokens.</summary>
    private const int LongDescription = 8000;

    private int DescriptionLength => Character.Persona.Length + Character.Scenario.Length + Character.Style.Length;

    public bool IsLong => DescriptionLength > LongDescription;

    public string LengthHint => $"This description is very long, about {DescriptionLength / 6:N0} words. The character then remembers less of the conversation, "
        + (Mode.Current.ChoosesModels ? "and a chat model with a small context cannot use it at all." : "and on a PC with little graphics memory it may be too long.");

    /// <summary>What the character looks like, in words for the image model.</summary>
    [ObservableProperty]
    public partial string PortraitPrompt { get; set; }

    /// <summary>All of the character's pictures, newest first; one of them is the portrait.</summary>
    public ObservableCollection<PictureItemViewModel> Gallery { get; } = [];

    /// <summary>The character has at least one picture.</summary>
    [ObservableProperty]
    public partial bool HasGallery { get; set; }

    /// <summary>A new picture the user has not decided about yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Drawing), nameof(HasDrawing))]
    public partial byte[]? DrawingPng { get; set; }

    public ImageSource? Drawing => DrawingPng is null ? null : Pictures.Load(DrawingPng);

    public bool HasDrawing => DrawingPng is not null;

    /// <summary>Id of the voice model in the library.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OtherVoice), nameof(HasOtherVoice))]
    public partial string? VoiceModel { get; set; }

    /// <summary>Why the chat uses another voice; empty when it does not.</summary>
    public string OtherVoice => _owner.ExplainOtherVoice(this);

    public bool HasOtherVoice => OtherVoice.Length > 0;

    [ObservableProperty]
    public partial string? VoiceId { get; set; }

    [ObservableProperty]
    public partial double Speed { get; set; }

    /// <summary>A lasting way of speaking, for voices that can be told one.</summary>
    [ObservableProperty]
    public partial string Manner { get; set; } = "";

    /// <summary>What the character's own voice is made from, for voice models that make voices.</summary>
    [ObservableProperty]
    public partial string VoiceDescription { get; set; } = "";

    /// <summary>
    /// The user has chosen a voice or its model here. Until then nothing about them is stored, because what is shown may
    /// only stand in for a voice that is away, or for a choice nobody has made.
    /// </summary>
    private bool _hasChosenVoice;
    private bool _isShowingVoice;

    partial void OnVoiceModelChanged(string? value) => _hasChosenVoice |= _isReady && !string.IsNullOrEmpty(value);

    partial void OnVoiceIdChanged(string? value) => _hasChosenVoice |= _isReady && !_isShowingVoice && !string.IsNullOrEmpty(value);

    /// <summary>Chooses the voice in a list that was just filled again. Said even when it is the same, because the list forgot it.</summary>
    public void ShowVoice(string? id)
    {
        _isShowingVoice = true;
        if (VoiceId == id)
        {
            OnPropertyChanged(nameof(VoiceId));
        }
        else
        {
            VoiceId = id;
        }

        _isShowingVoice = false;
    }

    /// <summary>The character now speaks with the voice that was just made.</summary>
    public void UseOwnVoice(string description, string sampleText)
    {
        (_sampleText, _hasChosenVoice) = (sampleText, true);
        (VoiceDescription, VoiceId) = (description, OwnVoice.Id);
        _ = StoreAsync();
    }

    /// <summary>How the voice says names and made-up words, one per line: "Saoirse = Seer-sha".</summary>
    [ObservableProperty]
    public partial string PronunciationText { get; set; } = "";

    /// <summary>Id of a chat model, or empty for the one of the profile in use.</summary>
    [ObservableProperty]
    public partial string? ChatModel { get; set; }

    protected override async void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_isReady && e.PropertyName is nameof(Name) or nameof(Persona) or nameof(Scenario) or nameof(Facts) or nameof(Style)
            or nameof(VoiceModel) or nameof(VoiceId) or nameof(Speed) or nameof(Manner) or nameof(VoiceDescription) or nameof(ChatModel) or nameof(PortraitPrompt) or nameof(RemembersUser) or nameof(KnowsAboutUser) or nameof(Narration) or nameof(Narrator) or nameof(PronunciationText))
        {
            await StoreAsync();
        }
    }

    private async Task StoreAsync()
    {
        if (!_isReady)
        {
            return;
        }

        // Lists briefly have no selection while their contents change. That is not a choice by the user.
        var nothing = new CharacterVoice();
        var before = Character.Voice ?? nothing;
        var (model, voiceId) = _hasChosenVoice ? (VoiceModel, VoiceId) : (before.ModelId, before.VoiceId);
        var voice = before with
        {
            ModelId = string.IsNullOrEmpty(model) ? before.ModelId : model,
            Engine = _owner.FindVoiceEngine(model) ?? before.Engine,
            VoiceId = string.IsNullOrEmpty(voiceId) ? before.VoiceId : voiceId,
            Gender = _owner.FindGender(model, voiceId) ?? before.Gender,
            Speed = Math.Round(Speed, 2),
            Manner = string.IsNullOrWhiteSpace(Manner) ? null : Manner.Trim(),
            Description = string.IsNullOrWhiteSpace(VoiceDescription) ? null : VoiceDescription.Trim(),
            SampleText = _sampleText ?? before.SampleText,
        };
        var updated = Character with
        {
            Name = string.IsNullOrWhiteSpace(Name) ? Character.Name : Name.Trim(),
            Persona = Persona.Trim(),
            Scenario = Scenario.Trim(),
            Style = Style.Trim(),
            PortraitPrompt = PortraitPrompt.Trim(),
            RemembersUser = RemembersUser,
            KnowsAboutUser = KnowsAboutUser,
            Pronunciations = ReadPronunciations(),
            Narrator = Narrator is null ? Character.Narrator : _owner.ReadNarrator(this, Narrator),
            Changes = [.. Changes.Select(c => c.Rule)],
            Lore = LoreLines.Parse(Facts, Character.Lore),
            Voice = Character.Voice is null && voice == nothing ? null : voice,
            ModelOverrides = Character.ModelOverrides with { Chat = ChatModel is null ? Character.ModelOverrides.Chat : ChatModel.Length == 0 ? null : ChatModel },
        };
        if (Narration != Character.NarrationAmount)
        {
            updated = updated.With(Narration);
        }

        if (updated.IsSameAs(Character))
        {
            return;
        }

        var hasOtherModel = updated.ModelOverrides.Chat != Character.ModelOverrides.Chat || _owner.FindVoiceModelId(updated.Voice) != _owner.FindVoiceModelId(Character.Voice);
        Character = updated;
        OnPropertyChanged(nameof(LengthHint));
        OnPropertyChanged(nameof(IsLong));
        await _owner.StoreAsync(this, hasOtherModel);
    }

    /// <param name="pinned">What the character never forgets, as it is stored.</param>
    /// <param name="facts">What it learned, as it is stored.</param>
    internal void ShowMemory(IReadOnlyList<string> pinned, IReadOnlyList<string> facts, Relationship relationship, string userName)
    {
        _userName = userName;
        _isShowingRelationship = true;
        (_relationship, RelationshipLevel, Feeling) = (relationship, relationship.Level - Relationship.Lowest, LastingMemory.Show(relationship.Feeling, Character.Name, userName));
        _isShowingRelationship = false;
        Memory.Clear();
        foreach (var fact in pinned.Concat(facts))
        {
            Memory.Add(CreateMemory(LastingMemory.Show(fact, Character.Name, userName), fact, isPinned: Memory.Count < pinned.Count));
        }

        HasMemory = Memory.Count > 0 || !relationship.IsNone;
    }

    private string _userName = "";

    private MemoryItemViewModel CreateMemory(string text, string? stored, bool isPinned) => new(text, stored, isPinned,
        shown => LastingMemory.ToStored(shown, Character.Name, _userName),
        (old, updated) => _owner.ChangeMemoryAsync(this, old, updated),
        (fact, pinned) => _owner.PinMemoryAsync(this, fact, pinned),
        item =>
        {
            Memory.Remove(item);
            HasMemory = Memory.Count > 0;
        });

    /// <summary>Whoever writes something down by hand does not want it to be merged or dropped.</summary>
    [RelayCommand]
    private void AddMemory()
    {
        Memory.Add(CreateMemory("", null, isPinned: true));
        HasMemory = true;
    }

    /// <summary>An entry that was not changed stays as it was stored, so typing in the box does not reorder anything.</summary>
    private IReadOnlyList<Pronunciation> ReadPronunciations() => Pronunciation.Parse(PronunciationText) is var read
        && read.SequenceEqual(Character.Pronunciations) ? Character.Pronunciations : read;

}
