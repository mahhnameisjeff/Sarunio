using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core;
using Sarunio.Core.Audio;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Privacy;
using Sarunio.Core.Setup;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.App.ViewModels;

/// <summary>The Characters screen: a list, an editor, the generator and the import. Used from the UI thread only.</summary>
public sealed partial class CharactersViewModel(AppServices services, ChatViewModel chat) : ObservableObject
{
    private readonly CharacterStore _store = new(AppFolders.Data);
    private readonly SemaphoreSlim _storing = new(1, 1);

    /// <summary>The voice models that were looked at, by id, with their voices as a list to choose from.</summary>
    private readonly Dictionary<string, (VoiceModelInfo Info, IReadOnlyList<ModelOption> Options)> _voices = [];
    private ModelLibrary? _library;
    private IReadOnlyList<ModelEntry> _usableVoices = [];
    private string? _language;
    private Func<ModelEntry, bool>? _fits;
    private CancellationTokenSource? _cancel;

    public ObservableCollection<CharacterItemViewModel> Characters { get; } = [];

    /// <summary>Asks the user before something is removed: title and question in, answer out.</summary>
    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(true);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(CanExport))]
    public partial CharacterItemViewModel? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    public bool CanExport => HasSelection && IsIdle && !IsGenerating;

    /// <summary>Who to show when the screen opens next.</summary>
    public string? Wanted { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    /// <summary>What is going on, for example while a character is being written. Empty when nothing is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsIdle), nameof(CanListen), nameof(CanExport))]
    public partial string Busy { get; private set; } = "";

    public bool IsBusy => Busy.Length > 0;

    public bool IsIdle => !IsBusy;

    /// <summary>The voice preview plays.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanListen), nameof(ListenText))]
    public partial bool IsSpeaking { get; private set; }

    /// <summary>The button starts the preview, and stops it while it plays.</summary>
    public bool CanListen => IsIdle || IsSpeaking;

    public string ListenText => IsSpeaking ? "Stop" : "Listen";

    /// <summary>What is going on takes long and can be stopped.</summary>
    [ObservableProperty]
    public partial bool CanCancel { get; private set; }

    [ObservableProperty]
    public partial bool IsDrawing { get; private set; }

    /// <summary>How far the picture is, from 0 to 1.</summary>
    [ObservableProperty]
    public partial double DrawingProgress { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; set; } = "";

    public bool HasError
    {
        get => Error.Length > 0;
        set => Error = value ? Error : "";
    }

    /// <summary>What an imported card had that the character has not. Empty when nothing is missing, or the user has read it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImportNote))]
    public partial string ImportNote { get; private set; } = "";

    public bool HasImportNote => ImportNote.Length > 0;

    [RelayCommand]
    private void CloseImportNote() => ImportNote = "";

    [ObservableProperty]
    public partial IReadOnlyList<ModelOption> VoiceModels { get; private set; } = [];

    /// <summary>The voices of the selected character's voice model.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ModelOption> Voices { get; private set; } = [];

    /// <summary>Who can read the selected character's narration aloud: a rule, or a voice of the same voice model.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ModelOption> Narrators { get; private set; } = [];

    /// <summary>Who reads it for everyone, from the settings.</summary>
    private NarratorVoice _narrator = NarratorVoice.Nobody;

    internal bool IsNarrationRead(string key) => (NarratorChoice.Read(key, [], null) ?? (key == NarratorChoice.AsInSettings ? _narrator : NarratorVoice.Unlike)).Kind != NarratorKind.Nobody;

    internal NarratorVoice? ReadNarrator(CharacterItemViewModel item, string key) =>
        NarratorChoice.Read(key, item.VoiceModel is { } model && _voices.TryGetValue(model, out var known) ? known.Info.Voices : [], item.Character.Narrator);

    private void ShowNarrators(CharacterItemViewModel item, IReadOnlyList<VoiceInfo> voices)
    {
        var narrators = NarratorChoice.Complete(
            [new ModelOption(NarratorChoice.AsInSettings, $"As in Settings: {NarratorChoice.Describe(_narrator)}"), .. NarratorChoice.Rules, .. voices.Select(v => NarratorChoice.OptionOf(v))], item.Character.Narrator);
        if (!narrators.SequenceEqual(Narrators))
        {
            Narrators = narrators;
        }

        item.ShowNarrator();
    }

    /// <summary>The selected character's voice can be told a way of speaking.</summary>
    [ObservableProperty]
    public partial bool CanFollowManner { get; private set; }

    /// <summary>The selected character's voice model can make a voice from a description.</summary>
    [ObservableProperty]
    public partial bool CanDesignVoice { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<ModelOption> ChatModels { get; private set; } = [];

    /// <summary>The form for a character that is to be written is open, in place of the list and the editor.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(CanExport))]
    public partial bool IsGenerating { get; set; }

    public bool IsEditing => !IsGenerating;

    /// <summary>What the user says about the character that is written next.</summary>
    public NewCharacterViewModel Form => field ??= CreateForm();

    private NewCharacterViewModel CreateForm()
    {
        var form = new NewCharacterViewModel();
        form.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NewCharacterViewModel.CanWrite))
            {
                GenerateCommand.NotifyCanExecuteChanged();
            }
        };
        return form;
    }

    [RelayCommand]
    private async Task ClearFormAsync() => Form.Clear(await ReadNarrationAsync());

    private static async Task<NarrationAmount> ReadNarrationAsync() => (await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data))).Narration;

    /// <summary>Reads everything again, because files and models may have changed since the last visit.</summary>
    [RelayCommand]
    public Task LoadAsync() => RunAsync("Loading…", LoadNowAsync);

    private async Task LoadNowAsync()
    {
        var selected = Wanted ?? Selected?.Character.Id ?? (await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data))).Character;

        // Whoever comes from the chat to change a character wants to see that one.
        IsGenerating &= Wanted is null;
        Wanted = null;
        if (!IsGenerating && !Form.IsFilled)
        {
            Form.Narration = await ReadNarrationAsync();
        }

        // Nobody has decided about these pictures yet, and each took a while to draw.
        var drawings = Characters.Where(c => c.HasDrawing).ToDictionary(c => c.Character.Id, c => c.DrawingPng);
        Selected = null;
        Characters.Clear();
        _voices.Clear();

        // A change may still be on its way to the disk. Reading that file now would fail, or bring back the old text.
        // Nobody can change anything more until the characters are shown again.
        await WaitForStoringAsync();
        var backends = await services.GetBackendsAsync();
        var library = _library = await Task.Run(() => ModelLibrary.LoadAsync(AppFolders.Data, backends));
        _usableVoices = await Task.Run(async () => TalkModels.ListVoices(library, await Profiles.LoadAsync(AppFolders.Data)));
        (_language, _fits, _narrator) = await Task.Run(FindFittingVoicesAsync);
        VoiceModels = [.. _library.Entries.Where(e => e.Role == ModelRole.Tts).Select(e => new ModelOption(e.Id, NameOf(e)))];
        ChatModels = [new ModelOption("", "Same as everyone"), .. _library.Entries.Where(e => e.Role == ModelRole.Chat).Select(e => new ModelOption(e.Id, NameOf(e)))];

        var problems = new List<string>();
        foreach (var id in await Task.Run(_store.ListIds))
        {
            try
            {
                if (await Task.Run(() => _store.LoadAsync(id)) is { } character)
                {
                    var item = await CreateItemAsync(character);
                    item.DrawingPng = drawings.GetValueOrDefault(id);
                    Characters.Add(item);
                }
            }
            catch (InvalidDataException e)
            {
                problems.Add(AppServices.Describe(e));
            }
        }

        Error = string.Join(Environment.NewLine, problems);
        await SelectAsync(Characters.FirstOrDefault(c => c.Character.Id == selected) ?? Characters.FirstOrDefault());
    }

    private string NameOf(ModelEntry entry) => Mode.Current.IsSimple && _catalog is { } catalog ? ModelsInUse.NameOf(entry, catalog)
        : Path.GetFileNameWithoutExtension(entry.Source.Path) ?? entry.Id;

    /// <returns>What the user speaks, and which voices can speak it; null when that is not known. And who reads narration for everyone.</returns>
    private async Task<(string? Language, Func<ModelEntry, bool>? Fits, NarratorVoice Narrator)> FindFittingVoicesAsync()
    {
        var narrator = NarratorVoice.Nobody;
        try
        {
            var settings = await AppSettings.LoadAsync(AppFolders.Data);
            var language = settings.Language;
            narrator = NarratorVoice.Of(settings);
            var catalog = _catalog = await StarterCatalog.LoadAsync(AppFolders.Starter);
            return (language, e => catalog.MaySpeak(e, language), narrator);
        }
        catch (Exception e) when (AppServices.IsExpected(e))
        {
            // Then every voice counts as fitting.
            return (null, null, narrator);
        }
    }

    /// <summary>What is known about the models; null when it cannot be read.</summary>
    private StarterCatalog? _catalog;

    /// <summary>Why the character is heard with another voice in the chat than the one chosen here; empty when it is not.</summary>
    internal string ExplainOtherVoice(CharacterItemViewModel item) =>
        _fits is { } fits && _library?.Find(item.VoiceModel ?? "") is { } own && !fits(own)
            && VoiceSelection.FindModel(item.Character.Voice, _usableVoices, fits) is { } other && fits(other)
            ? $"This voice does not speak {Languages.NameOf(_language!)}. In the chat you hear {item.Name} with {(Mode.Current.IsSimple ? "one that does" : NameOf(other))} instead." : "";

    [RelayCommand]
    public Task NewAsync() => RunAsync("Creating…", async () =>
    {
        if (_library is null)
        {
            // Ctrl+N works before this screen was ever open.
            await LoadNowAsync();
        }

        await AddAsync(new Character { Id = "new", Name = "New character", Style = CharacterGenerator.DefaultStyle }.With(await ReadNarrationAsync()), null);
    });

    private bool CanGenerate => Form.CanWrite;

    /// <summary>Lets the chat model write a character from the form, which stays as it is for another try.</summary>
    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private Task GenerateAsync() => RunAsync("Writing the character…", async ct =>
    {
        var (notes, narration) = (Form.ToNotes(), Form.Narration);
        var voiceModel = VoiceSelection.FindModel(null, _usableVoices, _fits);
        var voices = voiceModel is null ? [] : (await GetVoicesAsync(voiceModel)).Info.Voices;
        var character = await AskChatModelAsync((engine, sampler) =>
            CharacterGenerator.GenerateAsync(engine, sampler, notes, voices, voiceModel?.Backend, _language, ct), ct);
        character = character with { Voice = character.Voice is { } voice ? voice with { ModelId = voiceModel?.Id } : null };
        await AddAsync(character.With(narration), null, Relationship.Of(notes.Closeness, ""));
    });

    /// <summary>Imports characters: Tavern cards, and whole ones as Sarunio exports them. One that cannot be read does not stop the others.</summary>
    [RelayCommand]
    public Task ImportAsync(IReadOnlyList<string> paths) => RunAsync("Importing…", async ct =>
    {
        var (problems, incomplete, notes) = (new List<string>(), new List<string>(), new List<string>());
        try
        {
            foreach (var path in paths)
            {
                try
                {
                    if (await Task.Run(() => CharacterPack.IsPack(path), ct))
                    {
                        await ImportWholeAsync(path, notes, ct);
                        continue;
                    }

                    var card = await Task.Run(() => TavernCard.ReadAsync(path, ct), ct);
                    await AddAsync(card.Character, card.Picture);
                    if (card.LeftOut is [.., var last] left)
                    {
                        incomplete.Add($"{card.Character.Name} was imported without {(left.Count == 1 ? last : $"{string.Join(", ", left.SkipLast(1))} and {last}")}.");
                    }
                }
                catch (Exception e) when (AppServices.CanShow(e))
                {
                    problems.Add($"{Path.GetFileName(path)}: {AppServices.Describe(e)}");
                }
            }
        }
        finally
        {
            Error = string.Join(Environment.NewLine, problems);
            if (incomplete.Count > 0)
            {
                notes.Insert(0, $"{string.Join(Environment.NewLine, incomplete)} Sarunio has no place for that. If something in it matters to you, write it into the character's own texts.");
            }

            ImportNote = string.Join(Environment.NewLine, notes);
        }
    });

    private async Task ImportWholeAsync(string path, List<string> notes, CancellationToken ct)
    {
        var library = _library;
        var character = await Task.Run(
            async () =>
            {
                var read = await CharacterPack.ReadAsync(path, _store, new ChatHistoryStore(AppFolders.Data), ct);
                if (read.ModelOverrides.Chat is not { } chat || library?.Find(chat) is not null)
                {
                    return read;
                }

                // It talked with a chat model that is not here, and talks with everyone's now.
                read = read with { ModelOverrides = new CharacterModels() };
                await _store.SaveAsync(read, ct);
                return read;
            },
            ct);
        await ShowNewAsync(character);
        if ((await new ChatHistoryStore(AppFolders.Data).ListAsync(character.Id, ct)).Count is > 0 and var count)
        {
            notes.Add($"{character.Name} came with {(count == 1 ? "a conversation" : $"{count} conversations")}. Press Talk to go on where you stopped.");
        }

        if (character.Voice?.VoiceId == OwnVoice.Id && Voices.All(v => v.Id != OwnVoice.Id))
        {
            notes.Add($"{character.Name}'s own voice came along, but the voice model here cannot speak with it. Until one is used that copies voices, {character.Name} sounds different.");
        }
    }

    /// <returns>A name for the file of the selected character. A card is a PNG when there is a picture, else JSON.</returns>
    public string? SuggestExport(CharacterFileKind kind)
    {
        if (Selected is not { } item)
        {
            return null;
        }

        return Pictures.ToFileName(item.Name) + kind switch
        {
            CharacterFileKind.Whole => CharacterPack.FileType,

            // Its name tells it from the one that others may have.
            CharacterFileKind.WithConversations => " with conversations" + CharacterPack.FileType,
            _ => _store.FindPortrait(item.Character.Id) is null ? ".json" : ".png",
        };
    }

    /// <summary>A file with conversations is private and lies there for everybody to read, so the user has to want that.</summary>
    /// <returns>False when the user would rather not.</returns>
    public async Task<bool> AllowsExportAsync(CharacterFileKind kind) => kind != CharacterFileKind.WithConversations
        || (Selected is { } item && await Confirm("Export with conversations", $"The file will hold everything you and {item.Name} said to each other, and what {item.Name} remembers about you. "
            + "It is not protected, so everyone who has it can read it. To give the character to somebody else, choose Whole character instead."));

    /// <summary>Writes the selected character to a file the user has chosen.</summary>
    public Task ExportAsync(string path, CharacterFileKind kind) => RunAsync("Exporting…", async ct =>
    {
        Edits.Commit();
        await WaitForStoringAsync();
        if (Selected is { } item)
        {
            var character = item.Character;
            await Task.Run(
                async () =>
                {
                    if (kind != CharacterFileKind.Card)
                    {
                        var past = kind == CharacterFileKind.WithConversations
                            ? await new ChatHistoryStore(AppFolders.Data).LoadPastAsync(character.Id, (await AppSettings.LoadAsync(AppFolders.Data, ct)).UserName, ct)
                            : null;
                        await CharacterPack.WriteAsync(_store, character, path, past, ct);
                        return;
                    }

                    var portrait = _store.FindPortrait(character.Id);
                    await File.WriteAllBytesAsync(path, TavernCard.Write(character, portrait is null ? null : await PrivateFiles.ReadAsync(portrait, ct)), ct);
                },
                ct);
        }
    });

    /// <summary>The selected character's pictures in full size, while the user looks at them.</summary>
    public PictureViewerViewModel Viewer => field ??= new PictureViewerViewModel
    {
        Confirm = (title, question) => Confirm(title, question),
        Changed = (id, _) => Characters.FirstOrDefault(c => c.Character.Id == id) is { } item ? ShowGalleryAsync(item) : Task.CompletedTask,
        Failed = problem => Error = problem,
    };

    /// <summary>Shows one of the selected character's pictures large, among the others; without one, the portrait.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task OpenPictureAsync(PictureItemViewModel? picture) =>
        Selected is { } item ? Viewer.OpenAsync(item.Character.Id, item.Name, picture?.Path) : Task.CompletedTask;

    /// <returns>A file name to save the picture under.</returns>
    public string SuggestPictureFile(PictureItemViewModel picture) => Pictures.SuggestFile(Selected?.Name ?? "", picture.Path);

    /// <summary>Copies a picture to where the user wants it, for any program to open.</summary>
    public Task SavePictureAsync(PictureItemViewModel picture, string target) => RunAsync("Saving…", () => Pictures.SaveAsync(picture.Path, target));

    /// <summary>Lets the selected character say its first words.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task PreviewAsync()
    {
        if (IsSpeaking)
        {
            StopPreview();
            return;
        }

        if (IsBusy)
        {
            return;
        }

        IsSpeaking = true;
        try
        {
            await SpeakAsync();
        }
        finally
        {
            IsSpeaking = false;
        }
    }

    /// <summary>Says the words of the selected character's pronunciation list, as the voice will say them.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ListenToWordsAsync()
    {
        if (IsSpeaking)
        {
            StopPreview();
            return;
        }

        if (IsBusy || Selected is not { } item)
        {
            return;
        }

        var words = Pronunciation.Parse(item.PronunciationText).Select(p => p.Word).ToList();
        if (words.Count == 0)
        {
            Error = "Write a word and how it sounds first, for example: Saoirse = Seer-sha";
            return;
        }

        IsSpeaking = true;
        try
        {
            await SpeakAsync(string.Join(". ", words) + ".");
        }
        finally
        {
            IsSpeaking = false;
        }
    }

    /// <summary>Lets the narrator describe the selected character, who then says a few words, to hear both together.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ListenToNarratorAsync()
    {
        if (IsSpeaking)
        {
            StopPreview();
            return;
        }

        if (IsBusy || Selected is not { } item)
        {
            return;
        }

        IsSpeaking = true;
        try
        {
            await SpeakAsync($"[curious] *{item.Name} looks up and puts the book away.* Oh, it is you. Come in.", isNarrated: true);
        }
        finally
        {
            IsSpeaking = false;
        }
    }

    public void StopPreview()
    {
        if (IsSpeaking)
        {
            Cancel();
        }
    }

    /// <param name="words">What to say; null for the character's first words.</param>
    /// <param name="isNarrated">The narrator reads what stands between asterisks. Otherwise it is left out.</param>
    private Task SpeakAsync(string? words = null, bool isNarrated = false) => RunAsync("Speaking…", async ct =>
    {
        if (Selected is not { } item || _library?.Find(item.VoiceModel ?? "") is not { } entry)
        {
            Error = "Choose a voice first. " + (Mode.Current.ChoosesModels
                ? "If the list is empty, add a voice model on the Models screen."
                : "If the list is empty, “Check this PC” in Settings brings voices.");
            return;
        }

        var settings = await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data), ct);
        var text = words ?? PromptBuilder.Greeting(item.Character, settings.UserName)?.Text ?? $"Hello, I am {item.Character.Name}.";
        chat.Interrupt();
        using var use = await services.UseModelsAsync("the voice has been heard", ct);
        var voice = await LoadVoiceAsync(entry);
        await Task.Run(async () =>
        {
            var id = OwnVoice.Prepare(item.Character, voice, new CharacterStore(AppFolders.Data).FolderOf(item.Character.Id), settings.Language);
            var speaker = new Speaker(services.OpenSpeakers(settings)) { Speakable = Speakable.For(item.Character.Pronunciations, settings.Pronunciations) };
            var speed = item.Character.Voice?.Speed ?? 1;
            await (isNarrated
                ? speaker.SpeakAsync(voice, ReadAloud.LinesAsync(Once(text), id, NarratorVoice.Of(settings, item.Character).FindId(id, voice.Voices, settings.Language),
                    voice.FollowsManner ? item.Character.Voice?.Manner ?? "" : null, settings.NarratorFollowsMood, voice.Sounds, ct), speed, null, ct)
                : speaker.SpeakAsync(voice, SentenceSplitter.SplitAsync(Once(text)), id, speed, null, ct));
        }, ct);
    });

    /// <summary>Lets the chat model put into words what the selected character looks like.</summary>
    [RelayCommand]
    private Task DescribeLooksAsync() => RunAsync("Describing the character…", async ct =>
    {
        if (Selected is { } item)
        {
            item.PortraitPrompt = await AskChatModelAsync((engine, sampler) => PortraitPrompter.WriteAsync(engine, sampler, item.Character, ct), ct);
        }
    });

    /// <summary>Draws the selected character. A first picture is the portrait at once; it replaces one only when the user wants it.</summary>
    [RelayCommand]
    private Task DrawAsync() => RunAsync("Drawing…", async ct =>
    {
        if (Selected is not { } item)
        {
            return;
        }

        // Asked for first, so a missing model is reported before anything is loaded.
        var library = Library;
        var entry = await Task.Run(async () => TalkModels.ChooseImage(library, await Profiles.LoadAsync(AppFolders.Data)), ct);
        if (string.IsNullOrWhiteSpace(item.PortraitPrompt))
        {
            Busy = "Describing the character…";
            item.PortraitPrompt = await AskChatModelAsync((engine, sampler) => PortraitPrompter.WriteAsync(engine, sampler, item.Character, ct), ct);
        }

        // Known before anything is loaded.
        var words = item.PortraitPrompt;
        await Task.Run(() => Core.Content.ContentRules.CheckPicture(words), ct);
        using var use = await services.UseModelsAsync("the portrait is drawn", ct);
        Busy = "Getting ready to draw…";
        (DrawingProgress, IsDrawing) = (0, true);
        var progress = new Progress<double>(value => DrawingProgress = value);
        try
        {
            // With enough GPU memory it draws next to the conversation. Otherwise the chat gives up its models, and
            // goes on at the next visit.
            var models = await services.GetModelsAsync();
            var settings = await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data), ct);
            if (await Task.Run(() => models.TryLoadImageBesideAsync(entry, settings.ImageQuality == ImageQuality.Best, ct), ct) is not { } image)
            {
                await chat.PauseAsync();
                image = await Task.Run(() => models.LoadImageAsync(entry, ct), ct);
            }

            Busy = image.UsesGpuMemory ? "Drawing…" : "Drawing slowly, because GPU memory is short…";
            var png = await Task.Run(() => image.Engine.GeneratePngAsync(
                settings.ToImageRequest(item.PortraitPrompt, PortraitPrompter.NegativePrompt, entry.Image, isScene: false), progress, ct), ct);
            if (await Task.Run(() => _store.FindPortrait(item.Character.Id), ct) is not null)
            {
                item.DrawingPng = png;
                return;
            }

            // A picture that is drawn is worth keeping, also when the user stops now.
            await Task.Run(() => _store.SavePortraitAsync(item.Character.Id, png, CancellationToken.None), CancellationToken.None);
            item.DrawingPng = null;
            await ShowGalleryAsync(item);
        }
        finally
        {
            IsDrawing = false;
        }
    });

    /// <summary>Makes the new picture the character's portrait.</summary>
    [RelayCommand]
    private Task KeepDrawingAsync() => RunAsync("Saving the picture…", async () =>
    {
        if (Selected is { DrawingPng: { } png } item)
        {
            await Task.Run(() => _store.SavePortraitAsync(item.Character.Id, png));
            item.DrawingPng = null;
            await ShowGalleryAsync(item);
        }
    });

    /// <summary>Keeps the new picture among the character's pictures, without making it the portrait.</summary>
    [RelayCommand]
    private Task KeepDrawingInGalleryAsync() => RunAsync("Saving the picture…", async () =>
    {
        if (Selected is { DrawingPng: { } png } item)
        {
            await Task.Run(() => _store.AddPictureAsync(item.Character.Id, png));
            item.DrawingPng = null;
            await ShowGalleryAsync(item);
        }
    });

    [RelayCommand]
    private void DiscardDrawing()
    {
        if (Selected is { } item)
        {
            item.DrawingPng = null;
        }
    }

    [RelayCommand]
    private void Cancel() => _cancel?.Cancel();

    [RelayCommand]
    private Task DeleteAsync() => RunAsync("Deleting…", async () =>
    {
        if (Selected is { } item && await Confirm("Delete character", await DescribeDeletingAsync(item.Character)))
        {
            await chat.LeaveAsync(item.Character.Id);

            // A change that is still on its way to the disk would bring the character back.
            await _storing.WaitAsync();
            try
            {
                await new ChatHistoryStore(AppFolders.Data).DeleteCharacterAsync(item.Character.Id, () => _store.Delete(item.Character.Id));
                item.IsDeleted = true;
            }
            finally
            {
                _storing.Release();
            }

            var index = Characters.IndexOf(item);
            Characters.Remove(item);
            await SelectAsync(Characters.ElementAtOrDefault(Math.Min(index, Characters.Count - 1)));
        }
    });

    /// <summary>Says what is gone for good. Most of it cannot be got back, so nobody may find that out afterwards.</summary>
    private static async Task<string> DescribeDeletingAsync(Character character)
    {
        var (name, history) = (character.Name, new ChatHistoryStore(AppFolders.Data));
        var count = (await history.ListAsync(character.Id)).Count;
        var isInScene = (await history.ListScenesAsync()).Any(s => s.CharacterIds.Contains(character.Id));
        return $"Delete {name}? {(count == 0 ? $"What {name} remembers about you is" : $"{(count == 1 ? "Your conversation" : $"All {count} conversations")} with {name} and what {name} remembers about you are")} deleted for good."
            + (count == 0 ? "" : $" To keep them, first export {name} with conversations.")
            + " The texts, pictures and voice go to the recycle bin."
            + (isInScene ? " What was said in scenes with others stays." : "");
    }

    /// <summary>Makes the selected character the one the chat is with.</summary>
    /// <returns>False when that did not work; <see cref="Error"/> says why.</returns>
    public async Task<bool> ChooseForChatAsync()
    {
        // Also while something runs: opening the chat with somebody else would be worse than not waiting.
        Edits.Commit();
        StopPreview();
        if (Selected is not { } item)
        {
            return false;
        }

        try
        {
            await WaitForStoringAsync();
            await ConversationService.ChooseCharacterAsync(item.Character.Id);
            return true;
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
            return false;
        }
    }

    /// <summary>Waits until the last change is on the disk.</summary>
    public async Task WaitForStoringAsync()
    {
        await _storing.WaitAsync();
        _storing.Release();
    }

    internal string? FindVoiceModelId(CharacterVoice? voice) => VoiceSelection.FindModel(voice, _usableVoices)?.Id;

    /// <summary>Null when the voice does not say, or its model was not looked at yet.</summary>
    internal VoiceGender? FindGender(string? modelId, string? voiceId) =>
        modelId is not null && _voices.TryGetValue(modelId, out var known) ? known.Info.Voices.FirstOrDefault(v => v.Id.Equals(voiceId, StringComparison.OrdinalIgnoreCase))?.Gender : null;

    internal string? FindVoiceEngine(string? modelId) => modelId is null ? null : _library?.Find(modelId)?.Backend;

    /// <param name="hasOtherModel">Chat or voice model, which a conversation with the character then goes on with.</param>
    internal async Task StoreAsync(CharacterItemViewModel item, bool hasOtherModel)
    {
        // Asked first, because listing the voices of another model can make the conversation stop.
        var changesChat = hasOtherModel && chat.IsOpenWith(item.Character.Id);
        await _storing.WaitAsync();
        try
        {
            if (item.IsDeleted)
            {
                return;
            }

            await Task.Run(() => _store.SaveAsync(item.Character));
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
        finally
        {
            _storing.Release();
        }

        if (item == Selected)
        {
            await ShowVoicesAsync(item);
        }

        if (changesChat)
        {
            var before = chat.Error;
            await chat.UseNewModelsAsync();
            Error = chat.HasError ? chat.Error : Error == before ? "" : Error;
        }
    }

    partial void OnSelectedChanged(CharacterItemViewModel? value)
    {
        Viewer.Close();
        _ = ShowVoicesAsync(value);
        _ = ShowMemoryAsync(value);
        _showingPictures = ShowPicturesAsync(value);
    }

    /// <summary>The pictures of whoever was selected last are being read.</summary>
    private Task _showingPictures = Task.CompletedTask;

    private async Task ShowPicturesAsync(CharacterItemViewModel? item)
    {
        try
        {
            await (item is null ? Task.CompletedTask : ShowGalleryAsync(item));
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    private async Task ShowMemoryAsync(CharacterItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        // In line with the changes: one may still be on its way to the disk, and whoever closes the app waits for both.
        await _storing.WaitAsync();
        try
        {
            var history = new ChatHistoryStore(AppFolders.Data);
            var pinned = await history.LoadPinnedAsync(item.Character.Id);
            var facts = await history.LoadMemoryAsync(item.Character.Id);
            var relationship = await history.LoadRelationshipAsync(item.Character.Id);
            item.ShowMemory(pinned, facts, relationship, (await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data))).UserName);
            var (conversation, notes) = await history.LoadCurrentNotesAsync(item.Character.Id) ?? (0, new ConversationNotes());
            item.ShowNotes(conversation, notes);
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
        finally
        {
            _storing.Release();
        }
    }

    /// <param name="old">The stored fact; null adds one.</param>
    /// <param name="updated">Null removes the fact.</param>
    internal Task ChangeMemoryAsync(CharacterItemViewModel item, string? old, string? updated) =>
        StoreMemoryAsync(item, history => history.ChangeMemoryAsync(item.Character.Id, old, updated));

    /// <param name="fact">As it is stored; one that is not known yet is added.</param>
    internal Task PinMemoryAsync(CharacterItemViewModel item, string fact, bool isPinned) =>
        StoreMemoryAsync(item, history => history.SetPinnedAsync(item.Character.Id, fact, isPinned));

    /// <param name="updated">Null removes the note.</param>
    internal Task ChangeNoteAsync(long conversationId, string old, string? updated) =>
        StoreMemoryAsync(null, history => history.ChangeNoteAsync(conversationId, old, updated));

    internal Task ChangeRelationshipAsync(CharacterItemViewModel item, Relationship relationship) =>
        StoreMemoryAsync(item, history => history.ChangeRelationshipAsync(item.Character.Id, relationship));

    /// <summary>The selected character forgets everything about the user.</summary>
    [RelayCommand]
    private async Task ForgetUserAsync()
    {
        if (Selected is { } item && await Confirm("Clear memory", $"Should {item.Character.Name} forget everything about you? Your conversations stay."))
        {
            await StoreMemoryAsync(item, history => history.ClearMemoryAsync(item.Character.Id));
            await ShowMemoryAsync(item);
        }
    }

    /// <param name="item">Whose memory it is; a change that comes after the character was deleted is dropped. Null when that cannot be.</param>
    private async Task StoreMemoryAsync(CharacterItemViewModel? item, Func<ChatHistoryStore, Task> change)
    {
        await _storing.WaitAsync();
        try
        {
            if (item is { IsDeleted: true })
            {
                return;
            }

            await change(new ChatHistoryStore(AppFolders.Data));
            chat.UseNewMemory();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
        finally
        {
            _storing.Release();
        }
    }

    private static async IAsyncEnumerable<string> Once(string text)
    {
        await Task.CompletedTask;
        yield return text;
    }

    /// <summary>Loaded before every action that needs it.</summary>
    private ModelLibrary Library => _library ?? throw new ModelLibraryException("The models are not loaded yet. Open this screen again.");

    private Task<System.Windows.Media.Imaging.BitmapImage?> LoadPortraitAsync(string id) => Task.Run(() => Pictures.Load(_store.FindPortrait(id)));

    private async Task<CharacterItemViewModel> CreateItemAsync(Character character) => new(this, character, await LoadPortraitAsync(character.Id));

    /// <param name="relationship">How the character feels about the user before they have talked.</param>
    private async Task AddAsync(Character character, byte[]? picture, Relationship? relationship = null)
    {
        character = character with
        {
            Id = await Task.Run(async () => _store.CreateId(character.Name, await new ChatHistoryStore(AppFolders.Data).ListCharactersAsync())),
        };
        await Task.Run(async () =>
        {
            await _store.SaveAsync(character);
            if (picture is not null)
            {
                try
                {
                    // Cards can hold huge pictures, and hide the character's data in them.
                    await _store.SavePortraitAsync(character.Id, Pictures.ToPng(picture));
                }
                catch (InvalidDataException)
                {
                    // The character is worth having without it.
                }
            }
        });
        if (relationship is { IsNone: false })
        {
            await StoreMemoryAsync(null, history => history.ChangeRelationshipAsync(character.Id, relationship));
        }

        await ShowNewAsync(character);
    }

    /// <param name="character">Its files are in the store already.</param>
    private async Task ShowNewAsync(Character character)
    {
        var item = await CreateItemAsync(character);
        Characters.Add(item);
        await SelectAsync(item);
        IsGenerating = false;
    }

    private async Task SelectAsync(CharacterItemViewModel? item)
    {
        IsEmpty = Characters.Count == 0;

        // The list of voices has to be there first, or the editor could not show the character's own.
        await ShowVoicesAsync(item);
        Selected = item;
        await _showingPictures;
    }

    /// <summary>Reads the character's pictures again, for example after a picture was drawn in the chat.</summary>
    private async Task ShowGalleryAsync(CharacterItemViewModel item)
    {
        var id = item.Character.Id;
        var pictures = await Task.Run(() => _store.ListPictures(id).Select(path => (Path: path, Thumbnail: Pictures.Load(path), IsPortrait: _store.IsPortrait(id, path))).ToList());
        item.Gallery.Clear();
        foreach (var (path, thumbnail, isPortrait) in pictures)
        {
            item.Gallery.Add(new PictureItemViewModel(path) { Thumbnail = thumbnail, IsPortrait = isPortrait });
        }

        item.HasGallery = item.Gallery.Count > 0;
        item.Portrait = await LoadPortraitAsync(id);
    }

    /// <summary>Makes one of the selected character's pictures the portrait.</summary>
    [RelayCommand]
    private Task UsePictureAsync(PictureItemViewModel? picture) => RunAsync("Saving the picture…", async () =>
    {
        if (Selected is { } item && picture is { IsPortrait: false })
        {
            await Task.Run(() => _store.UseAsPortraitAsync(item.Character.Id, picture.Path));
            await ShowGalleryAsync(item);
        }
    });

    [RelayCommand]
    private Task DeletePictureAsync(PictureItemViewModel? picture) => RunAsync("Deleting…", async () =>
    {
        if (Selected is { } item && picture is not null
            && await Confirm("Delete picture", PictureViewerViewModel.AskToDelete(picture.IsPortrait)))
        {
            await Task.Run(() => _store.DeletePictureAsync(item.Character.Id, picture.Path));
            await ShowGalleryAsync(item);
        }
    });

    /// <summary>Counts the calls of <see cref="ShowVoicesAsync"/>. Only the latest may show something.</summary>
    private int _voicesAsked;

    /// <summary>
    /// Shows the voices this character can have. The files of their model are read first, and by then the user may look at
    /// somebody else, whose voices must not be replaced.
    /// </summary>
    private async Task ShowVoicesAsync(CharacterItemViewModel? item)
    {
        var asked = ++_voicesAsked;
        if (item is null || _library?.Find(item.VoiceModel ?? "") is not { } entry)
        {
            (CanFollowManner, CanDesignVoice) = (false, false);
            if (item is not null)
            {
                ShowNarrators(item, []);
            }

            return;
        }

        try
        {
            var (info, options) = await GetVoicesAsync(entry);
            var hasOwn = info.CopiesVoices && await Task.Run(() => File.Exists(OwnVoice.PathOf(new CharacterStore(AppFolders.Data).FolderOf(item.Character.Id))));
            if (asked != _voicesAsked)
            {
                return;
            }

            CanDesignVoice = info.DesignsVoices;
            Voices = hasOwn ? [new ModelOption(OwnVoice.Id, $"{item.Character.Name}'s own voice"), .. options] : options;

            // The box forgets its choice when its list changes, so the stored voice is chosen again. Only when the
            // voice model is another one does that voice not exist any more; then the talk would use the same one as here.
            var stored = item.VoiceId is { Length: > 0 } chosen && chosen != item.Character.Voice?.VoiceId ? chosen : item.Character.Voice?.VoiceId;
            item.ShowVoice(Voices.FirstOrDefault(v => v.Id.Equals(stored, StringComparison.OrdinalIgnoreCase))?.Id
                ?? (hasOwn ? OwnVoice.Id : info.Voices.Count > 0 ? VoiceSelection.FindVoiceId(item.Character.Voice, info.Voices, _language) : null));
            CanFollowManner = info.FollowsManner;
            ShowNarrators(item, info.Voices);
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    /// <summary>Makes the selected character a voice of its own from the description, and plays it.</summary>
    [RelayCommand]
    private Task CreateVoiceAsync() => RunAsync("Making the voice… The first time takes longer.", async ct =>
    {
        if (Selected is not { } item || _library?.Find(item.VoiceModel ?? "") is not { } entry)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(item.VoiceDescription))
        {
            Error = "Describe the voice first, for example: a young woman, warm and slightly raspy, a little shy.";
            return;
        }

        var description = item.VoiceDescription.Trim();
        var settings = await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data), ct);
        chat.Interrupt();
        using var use = await services.UseModelsAsync("the voice is made", ct);
        var engine = await LoadVoiceAsync(entry);
        var sample = await Task.Run(() => engine.DesignVoiceAsync(description, OwnVoice.SampleSentence, ct), ct);
        var folder = new CharacterStore(AppFolders.Data).FolderOf(item.Character.Id);
        await Task.Run(() => WavFile.WriteAsync(OwnVoice.PathOf(folder), sample, ct), ct);
        item.UseOwnVoice(description, OwnVoice.SampleSentence);

        // A voice made again from the same words changes nothing about the character, so a conversation would keep the old one.
        await Task.Run(() => OwnVoice.Prepare(item.Character, engine, folder, settings.Language), ct);
        await ShowVoicesAsync(item);
        await using var session = await services.OpenSpeakers(settings).OpenAsync(sample.SampleRate, ct);
        await session.Enqueue(Speaker.SetPauses(sample, OwnVoice.SampleSentence)).WaitAsync(ct);
    });

    /// <summary>Reads what the files of a voice model say. No model is loaded for a look at a character, and no conversation has to stop.</summary>
    private async Task<(VoiceModelInfo Info, IReadOnlyList<ModelOption> Options)> GetVoicesAsync(ModelEntry entry)
    {
        if (!_voices.TryGetValue(entry.Id, out var known))
        {
            var models = await services.GetModelsAsync();
            var info = await Task.Run(() => models.DescribeVoice(entry));
            _voices[entry.Id] = known = (info, [.. info.Voices.Select(v => new ModelOption(v.Id, NarratorChoice.Describe(v)))]);
        }

        return known;
    }

    /// <summary>Call it while holding the models. The conversation makes room first if it uses another voice model. It goes on at the next visit to the chat.</summary>
    private async Task<ITextToSpeech> LoadVoiceAsync(ModelEntry entry)
    {
        var models = await services.GetModelsAsync();
        if (!models.IsLoaded(entry))
        {
            await chat.PauseAsync();
        }

        return (await Task.Run(() => models.LoadVoiceAsync(entry))).Engine;
    }

    /// <summary>Uses the chat model for something other than talking. The conversation goes on at the next visit to the chat.</summary>
    private async Task<T> AskChatModelAsync<T>(Func<ILlmEngine, SamplerSettings, Task<T>> ask, CancellationToken ct)
    {
        var library = Library;
        var entry = await Task.Run(async () => TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data)), ct);
        var models = await services.GetModelsAsync();
        chat.Interrupt();
        using var use = await services.UseModelsAsync("the character is written", ct);
        if (!models.IsLoaded(entry))
        {
            await chat.PauseAsync();
        }

        return await Task.Run(async () => await ask((await models.LoadChatAsync(entry, ct)).Engine, entry.Sampler ?? new SamplerSettings()), ct);
    }

    /// <summary>For work that takes long, which the user can cancel.</summary>
    private Task RunAsync(string what, Func<CancellationToken, Task> action) => RunAsync(what, async () =>
    {
        using var cancel = new CancellationTokenSource();
        (_cancel, CanCancel) = (cancel, true);
        try
        {
            await action(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            // The user changed their mind.
        }
        finally
        {
            (_cancel, CanCancel) = (null, false);
        }
    });

    private async Task RunAsync(string what, Func<Task> action)
    {
        if (IsBusy)
        {
            return;
        }

        // Most actions replace what is being edited.
        Edits.Commit();
        Busy = what;
        Error = "";
        try
        {
            await action();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
        finally
        {
            Busy = "";
        }
    }
}
