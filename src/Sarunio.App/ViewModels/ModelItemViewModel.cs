using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Wpf.Ui.Controls;

namespace Sarunio.App.ViewModels;

/// <summary>A file an image model takes beside its own, for the user to choose.</summary>
/// <param name="isRequired">The model cannot draw without it.</param>
public sealed partial class ImageFileViewModel(ModelItemViewModel owner, ImageCompanion companion, string? path, bool isRequired) : ObservableObject
{
    public bool IsRequired => isRequired;

    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;

    public string Name => companion.Name;

    public ImageCompanion Companion => companion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(HasPath))]
    [NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    public partial string? FilePath { get; private set; } = path;

    public bool HasPath => FilePath is not null;

    public string Text => FilePath is { } path ? Path.GetFileName(path) : "Not chosen";

    public Task ChooseAsync(string path) => SetAsync(path);

    [RelayCommand(CanExecute = nameof(HasPath))]
    private Task ClearAsync() => SetAsync(null);

    private Task SetAsync(string? path)
    {
        FilePath = path;
        return owner.StoreFileAsync(this);
    }
}

/// <summary>A LoRA file an image model draws with.</summary>
public sealed partial class AddOnViewModel(ModelItemViewModel owner, ImageAddOn addOn) : ObservableObject
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;

    public string Name => Path.GetFileNameWithoutExtension(addOn.Path);

    public string FilePath => addOn.Path;

    /// <summary>An emptied box means as its maker meant it.</summary>
    [ObservableProperty]
    public partial double? Strength { get; set; } = addOn.Strength;

    [ObservableProperty]
    public partial string Words { get; set; } = addOn.Words ?? "";

    internal ImageAddOn AddOn => addOn with { Strength = Strength ?? 1, Words = string.IsNullOrWhiteSpace(Words) ? null : Words.Trim() };

    partial void OnStrengthChanged(double? value) => _ = owner.StoreAddOnsAsync();

    partial void OnWordsChanged(string value) => _ = owner.StoreAddOnsAsync();

    [RelayCommand]
    private Task RemoveAsync() => owner.RemoveAddOnAsync(this);
}

/// <summary>One of several ways to draw, for a list to choose from.</summary>
/// <param name="Id">Empty leaves it to the app.</param>
public sealed record DrawingOption(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>One model in the library. Every change is stored right away.</summary>
public sealed partial class ModelItemViewModel : ObservableObject
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Title;

    private readonly ModelsViewModel _owner;
    private bool _isReady;

    public ModelItemViewModel(ModelsViewModel owner, ModelEntry entry, ModelFileInfo? file, bool usesGpu, string? problem)
    {
        (_owner, Entry, File, UsesGpu) = (owner, entry, file, usesGpu);
        Problem = problem ?? "";
        ContextSize = entry.Settings.ContextSize;
        GpuLayers = entry.Settings.GpuLayers.Count;
        ExpertLayersInRam = entry.Settings.ExpertLayersInRam;
        FlashAttention = entry.Settings.FlashAttention;
        KvCacheType = entry.Settings.KvCacheType;
        ThinkingTokens = entry.Settings.ThinkingTokens;
        var sampler = entry.Sampler ?? new SamplerSettings();
        (Temperature, RepeatPenalty, Dry, MaxReplyTokens) = (sampler.Temperature, sampler.RepeatPenalty, sampler.Dry, sampler.MaxReplyTokens);
        (MinP, TopP, TopK) = (sampler.MinP, sampler.TopP, sampler.TopK);
        EngineArguments = entry.Settings.EngineArguments ?? "";
        ImageFiles = ListImageFiles();
        AddOns = [.. (entry.Settings.AddOns ?? []).Select(a => new AddOnViewModel(this, a))];
        var image = entry.Image ?? new ImageSettings();
        (ImageSteps, ImageGuidance, ImageSize) = (image.Steps, image.Guidance, image.Size);
        (ImageSampler, ImageSchedule, ImageWords, ImageUnwanted) = (image.Sampler ?? "", image.Schedule ?? "", image.Words ?? "", image.Unwanted ?? "");
        ImageVersion = ImageVersions.ChosenIn(entry.Settings) ?? "";
        ImageEdits = file?.Image is { } shape && ImageCompanions.Edits(file.Path, shape, entry.Settings);
        _isReady = true;
    }

    public ModelEntry Entry { get; private set; }

    public ModelFileInfo? File { get; }

    public bool UsesGpu { get; }

    public string Title => Path.GetFileNameWithoutExtension(Entry.Source.Path) ?? Entry.Id;

    public ModelRole Role => Entry.Role;

    /// <summary>The heading above all models of this type.</summary>
    public string RoleName => NameOf(Role);

    public string Details => File is null
        ? ""
        : string.Join("  ·  ", new[] { $"{File.SizeBytes / (double)(1L << 30):F1} GB", File.Image is null ? File.Family : DrawsAs.Name, File.Quantization }.Where(s => !string.IsNullOrEmpty(s)));

    public string FilePath => Entry.Source.Path ?? "";

    public SymbolRegular Icon => IconOf(Entry.Role);

    public static SymbolRegular IconOf(ModelRole role) => role switch
    {
        ModelRole.Chat => SymbolRegular.Chat24,
        ModelRole.Stt => SymbolRegular.Mic24,
        ModelRole.Tts => SymbolRegular.Speaker224,
        ModelRole.Image => SymbolRegular.Image24,
        ModelRole.Embedding => SymbolRegular.BrainCircuit24,
        _ => SymbolRegular.Cube24,
    };

    public bool IsChat => Entry.Role == ModelRole.Chat;

    public bool IsImage => Entry.Role == ModelRole.Image;

    public bool IsStt => Entry.Role == ModelRole.Stt;

    /// <summary>Why the model cannot be used, for example because its file was moved or another file is missing. Empty when it can.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(HasProblemInHeader), nameof(CanTest), nameof(CanBeUsed))]
    public partial string Problem { get; set; }

    public bool HasProblem => Problem.Length > 0;

    /// <summary>The open card of an image model says it right below, beside what solves it.</summary>
    public bool HasProblemInHeader => HasProblem && !(IsOpen && IsImage);

    /// <summary>Its settings are shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblemInHeader))]
    public partial bool IsOpen { get; set; }

    /// <summary>What a model still needs is seen at once. Whoever closes it again is not bothered twice.</summary>
    partial void OnProblemChanged(string oldValue, string newValue)
    {
        if (_isReady && string.IsNullOrEmpty(oldValue) && newValue.Length > 0 && NeedsFiles)
        {
            IsOpen = true;
        }
    }

    public bool CanTest => !HasProblem && Entry.Role is ModelRole.Chat or ModelRole.Stt or ModelRole.Tts or ModelRole.Image;

    public int MaxContext => File?.Chat?.MaxContext ?? 0;

    public IReadOnlyList<KvCacheType> CacheTypes { get; } = Enum.GetValues<KvCacheType>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FitText), nameof(FitShare), nameof(Suggestion), nameof(HasSuggestion), nameof(FitDetails))]
    [NotifyCanExecuteChangedFor(nameof(LowerContextCommand))]
    public partial FitEstimate? Fit { get; set; }

    /// <summary>GPU memory available to this model, which the estimate is measured against.</summary>
    public long UsableGpuBytes { get; set; }

    /// <summary>
    /// GPU memory that speech recognition and voice in use take beside a chat model, which the estimate leaves to them; 0 when
    /// they take none. Set before <see cref="Fit"/>, like the next one.
    /// </summary>
    public long OthersGpuBytes { get; set; }

    /// <summary>Without the others all of it would go on the GPU.</summary>
    public bool FitsAlone { get; set; }

    public string FitText => Fit is null ? "" : Describe(Fit, UsesGpu, IsImage);

    public double FitShare => Fit is null ? 0 : ShareOf(Fit.GpuBytes > 0 || UsesGpu ? Fit.GpuBytes : 0, UsableGpuBytes);

    public string FitDetails => Fit is null ? "" : UsesGpu
        ? $"Needs about {Fit.GpuBytes / (double)(1L << 30):F1} GB of GPU memory and {Fit.RamBytes / (double)(1L << 30):F1} GB of RAM.{OthersText}"
        : $"Needs about {Fit.RamBytes / (double)(1L << 30):F1} GB of RAM.";

    private string OthersText => OthersGpuBytes == 0 ? ""
        : $" This leaves {OthersGpuBytes / (double)(1L << 30):F1} GB to the speech recognition and voice in use, which run at the same time."
            + (Fit!.Level != FitLevel.Green && FitsAlone ? " Without them it would fit." : "");

    /// <summary>The largest context that fits, when the chosen one does not.</summary>
    private int? SuggestedContext => Fit is { Level: not FitLevel.Green, LargestGpuContext: { } largest } && largest < Fit.ContextSize ? largest : null;

    public bool HasSuggestion => SuggestedContext is not null;

    public string Suggestion => SuggestedContext is { } context ? $"Lower context to {context:N0}" : "";

    [ObservableProperty]
    public partial double? ContextSize { get; set; }

    /// <summary>Null for automatic.</summary>
    [ObservableProperty]
    public partial double? GpuLayers { get; set; }

    /// <summary>It is made of experts, which can stay in RAM while the rest is on the GPU.</summary>
    public bool HasExperts => File?.Chat?.HasExperts == true;

    /// <summary>Null for automatic.</summary>
    [ObservableProperty]
    public partial double? ExpertLayersInRam { get; set; }

    [ObservableProperty]
    public partial bool FlashAttention { get; set; }

    [ObservableProperty]
    public partial KvCacheType KvCacheType { get; set; }

    /// <summary>Null for what suits the model.</summary>
    [ObservableProperty]
    public partial double? ThinkingTokens { get; set; }

    public string ThinkingHint => File?.Chat?.Thinking switch
    {
        ThinkingHabit.Always => $"This model always thinks first and answers badly without. Automatic is {ModelSettings.ShortThoughts}",
        ThinkingHabit.Optional => "This model can think first, but then you wait longer for each answer. Automatic is off",
        _ => "Its file does not say that this model thinks first. Automatic is off",
    };

    /// <summary>The file does not say how a conversation is written for this model.</summary>
    public bool HasNoTemplate => File?.Chat is { HasTemplate: false };

    public string FormatHint => $"Its file does not say how a conversation is written for this model, so Sarunio uses the {File?.Chat?.Format?.Name} format. "
        + "If the answers make no sense, look up the right one where the model comes from and set it with --chat-template-file.";

    [ObservableProperty]
    public partial double? Temperature { get; set; }

    [ObservableProperty]
    public partial double? RepeatPenalty { get; set; }

    [ObservableProperty]
    public partial double? Dry { get; set; }

    /// <summary>Null leaves it to the engine, like the next two.</summary>
    [ObservableProperty]
    public partial double? MinP { get; set; }

    [ObservableProperty]
    public partial double? TopP { get; set; }

    [ObservableProperty]
    public partial double? TopK { get; set; }

    [ObservableProperty]
    public partial double? MaxReplyTokens { get; set; }

    /// <summary>More options for the program that runs a chat model, as on its command line.</summary>
    [ObservableProperty]
    public partial string EngineArguments { get; set; }

    /// <summary>What an image model can take beside its own file.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RequiredFiles), nameof(OptionalFiles), nameof(NeedsFiles), nameof(HasOptionalFiles))]
    public partial IReadOnlyList<ImageFileViewModel> ImageFiles { get; private set; }

    /// <summary>What it needs depends on its version, and on whether it edits.</summary>
    private IReadOnlyList<ImageFileViewModel> ListImageFiles() => File?.Image is not { } shape ? []
        : [.. ImageCompanions.ListFor(shape, Entry.Settings)
            .Select(c => new ImageFileViewModel(this, c, ImageCompanions.PathOf(c, Entry.Settings), ImageCompanions.IsRequired(c, shape, Entry.Settings, File.Path)))];

    /// <summary>Those it cannot draw without, which are never hidden under Advanced.</summary>
    public IEnumerable<ImageFileViewModel> RequiredFiles => ImageFiles.Where(f => f.IsRequired);

    /// <summary>Those that only take the place of what its own file has.</summary>
    public IEnumerable<ImageFileViewModel> OptionalFiles => ImageFiles.Where(f => !f.IsRequired);

    public bool NeedsFiles => RequiredFiles.Any();

    public bool HasOptionalFiles => OptionalFiles.Any();

    /// <summary>LoRA files it draws with.</summary>
    public ObservableCollection<AddOnViewModel> AddOns { get; }

    /// <summary>Why the last one that was chosen was not added; empty when it was.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAddOnProblem))]
    public partial string AddOnProblem { get; private set; } = "";

    public bool HasAddOnProblem => AddOnProblem.Length > 0;

    public async Task AddAddOnAsync(string path)
    {
        try
        {
            var file = await ModelFileInspector.InspectAsync(path);
            AddOnProblem = AddOns.Any(a => string.Equals(a.FilePath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) ? $"“{Path.GetFileName(path)}” is there already."
                : ImageAddOns.FindProblem(File?.Image?.Family ?? ImageModelFamily.Other, file) ?? "";
            if (!HasAddOnProblem)
            {
                AddOns.Add(new AddOnViewModel(this, new ImageAddOn(Path.GetFullPath(path)) { Words = file.AddOn?.Words }));
                await StoreAddOnsAsync();
            }
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            AddOnProblem = AppServices.Describe(e);
        }
    }

    internal Task RemoveAddOnAsync(AddOnViewModel addOn)
    {
        AddOns.Remove(addOn);
        AddOnProblem = "";
        return StoreAddOnsAsync();
    }

    internal Task StoreAddOnsAsync()
    {
        Entry = Entry with { Settings = ImageAddOns.With(Entry.Settings, [.. AddOns.Select(a => a.AddOn)]) };

        // One that draws in few steps changes what is best for the rest, and one may let the model change pictures.
        ShowEditing();
        ShowVersion();
        return _owner.StoreAsync(this);
    }

    internal Task StoreFileAsync(ImageFileViewModel file)
    {
        Entry = Entry with { Settings = ImageCompanions.With(Entry.Settings, file.Companion, file.FilePath) };
        ShowEditing();
        return _owner.StoreAsync(this);
    }

    /// <summary>The file is not where it was; it can be pointed at again.</summary>
    public bool IsLost { get; init; }

    /// <summary>Conversations use this one for its job.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanBeUsed))]
    public partial bool IsInUse { get; set; }

    public bool CanBeUsed => !IsInUse && !HasProblem;

    /// <summary>What using it changes.</summary>
    [ObservableProperty]
    public partial string UseHint { get; set; } = "";

    /// <summary>The list has to show it once, for it may be far down.</summary>
    public bool IsJustAdded { get; set; }

    [ObservableProperty]
    public partial bool IsTesting { get; set; }

    /// <summary>Null for automatic, like the next two.</summary>
    [ObservableProperty]
    public partial double? ImageSteps { get; set; }

    [ObservableProperty]
    public partial double? ImageGuidance { get; set; }

    [ObservableProperty]
    public partial double? ImageSize { get; set; }

    /// <summary>The engine's name for a sampler; empty for automatic, like the next one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRiskySampler))]
    public partial string ImageSampler { get; set; }

    [ObservableProperty]
    public partial string ImageSchedule { get; set; }

    /// <summary>Words that go before every description.</summary>
    [ObservableProperty]
    public partial string ImageWords { get; set; }

    /// <summary>What must not be in any picture, beside what the app always leaves out.</summary>
    [ObservableProperty]
    public partial string ImageUnwanted { get; set; }

    /// <summary>Id of the version the user chose; empty leaves it to the app.</summary>
    [ObservableProperty]
    public partial string ImageVersion { get; set; }

    /// <summary>It changes pictures it is given, and so keeps the person of a portrait.</summary>
    [ObservableProperty]
    public partial bool ImageEdits { get; set; }

    /// <summary>What the model draws as, which decides everything that is left on automatic.</summary>
    private Core.Images.ImageVersion DrawsAs => ImageVersions.Find(File?.Image ?? new(ImageModelFamily.Other, true, true), Entry.Settings, File?.Path);

    public IReadOnlyList<DrawingOption> Versions => File?.Image is not { } shape ? []
        : [new("", $"Recognised: {ImageVersions.Recognize(shape, File.Path).Name}"), .. ImageVersions.ListFor(shape).Reverse().Select(v => new DrawingOption(v.Id, v.Name))];

    public bool HasVersions => Versions.Count > 2;

    public bool CanEdit => File?.Image is { } shape && ImageCompanions.CanEdit(shape);

    /// <summary>Changing pictures is switched on, and nothing is there that lets this model do it.</summary>
    public bool LacksEditAddOn => ImageEdits && File?.Image is { } shape && ImageCompanions.LacksAddOnForEditing(File.Path, shape, Entry.Settings);

    public string AutomaticSteps => $"Auto: {DrawsAs.Steps}";

    public string AutomaticGuidance => $"Auto: {DrawsAs.Guidance:0.#}";

    public string AutomaticSize => $"Auto: {DrawsAs.Size}";

    /// <summary>These lists never change, for a box that gets another list forgets what was chosen. The hint says what automatic is.</summary>
    public static IReadOnlyList<DrawingOption> Samplers { get; } = [new("", "Automatic"), .. ImageQualities.Samplers.Select(c => new DrawingOption(c.Id, c.Name))];

    public static IReadOnlyList<DrawingOption> Schedules { get; } = [new("", "Automatic"), .. ImageQualities.Schedules.Select(c => new DrawingOption(c.Id, c.Name))];

    public string SamplerHint => $"How the picture is worked out step by step. Automatic is {ShortName(Samplers, DrawsAs.Sampler)}";

    /// <summary>The chosen sampler may spoil the pictures of this model.</summary>
    public bool HasRiskySampler => File?.Image is not null && !DrawsAs.SuitsSampler(ImageSampler);

    public string RiskySamplerHint => $"This model was made for {ShortName(Samplers, DrawsAs.Sampler)}. Another sampler can make its pictures harsh, with far too much colour. If they are, choose Automatic.";

    public string ScheduleHint => DrawsAs.Schedule is { } schedule ? $"How much each step does. Automatic is {ShortName(Schedules, schedule)}" : "How much each step does. Automatic is what suits the sampler";

    private static string ShortName(IReadOnlyList<DrawingOption> options, string id) => (options.FirstOrDefault(o => o.Id == id)?.Name ?? id).Split(':')[0];

    /// <summary>Without guidance a model never looks at them.</summary>
    public string UnwantedHint => DrawsAs.ReadsGuidance || (ImageGuidance ?? DrawsAs.Guidance) <= 1
        ? "This model draws without a list of what to leave out, so these words change nothing."
        : "Added to what the app always leaves out.";

    [ObservableProperty]
    public partial string TestResult { get; set; } = "";

    [ObservableProperty]
    public partial bool TestFailed { get; set; }

    public static string NameOf(ModelRole role) => role switch
    {
        ModelRole.Chat => "Chat",
        ModelRole.Stt => "Speech recognition",
        ModelRole.Tts => "Voice",
        ModelRole.Image => "Image",
        ModelRole.Embedding => "Remembering by meaning",
        _ => "Speech detection",
    };

    /// <summary>The bar is never quite empty for something that needs memory, and never longer than full.</summary>
    public static double ShareOf(long bytes, long usable) => bytes <= 0 ? 0 : usable <= 0 ? 1 : Math.Clamp((double)bytes / usable, 0.02, 1);

    /// <param name="draws">Image models always draw on the graphics card. What does not fit there waits in RAM.</param>
    public static string Describe(FitEstimate fit, bool usesGpu, bool draws = false) => fit switch
    {
        { Level: FitLevel.Red, IsWorthTrying: true } => "More than your GPU has free. It is tried anyway, because you set the layers",
        { Level: FitLevel.Red } => "Too big for this PC",
        { Level: FitLevel.Green } => usesGpu ? "Fits on your GPU" : "Runs on the processor",
        { ExpertLayersInRam: > 0 } when fit.GpuLayers == fit.TotalLayers => "Partly in RAM, somewhat slower",
        { GpuLayers: > 0 } => "Partly on the processor, slower",
        _ when draws => "Partly in RAM, slower",
        _ => "On the processor, slower",
    };

    /// <summary>Takes over changed settings without storing them, for the estimate.</summary>
    protected override async void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_isReady || e.PropertyName is not (nameof(ContextSize) or nameof(GpuLayers) or nameof(ExpertLayersInRam) or nameof(FlashAttention) or nameof(KvCacheType)
            or nameof(ThinkingTokens) or nameof(Temperature) or nameof(RepeatPenalty) or nameof(Dry) or nameof(MaxReplyTokens)
            or nameof(MinP) or nameof(TopP) or nameof(TopK) or nameof(EngineArguments)
            or nameof(ImageSteps) or nameof(ImageGuidance) or nameof(ImageSize) or nameof(ImageSampler) or nameof(ImageSchedule)
            or nameof(ImageWords) or nameof(ImageUnwanted) or nameof(ImageVersion) or nameof(ImageEdits)))
        {
            return;
        }

        // An emptied box keeps its last value, except where empty means automatic.
        var old = Entry.Settings;
        var sampler = Entry.Sampler ?? new SamplerSettings();
        Entry = Entry with
        {
            Settings = old with
            {
                ContextSize = ContextSize is { } context ? (int)context : old.ContextSize,
                GpuLayers = new GpuLayers((int?)GpuLayers),
                ExpertLayersInRam = (int?)ExpertLayersInRam,
                FlashAttention = FlashAttention,
                KvCacheType = KvCacheType,
                ThinkingTokens = (int?)ThinkingTokens,
                EngineArguments = string.IsNullOrWhiteSpace(EngineArguments) ? null : EngineArguments.Trim(),
            },
            Image = ReadImageSettings(),
            Sampler = !IsChat ? Entry.Sampler : sampler with
            {
                Temperature = Temperature ?? sampler.Temperature,
                RepeatPenalty = RepeatPenalty ?? sampler.RepeatPenalty,
                Dry = Dry ?? sampler.Dry,
                MinP = MinP,
                TopP = TopP,
                TopK = (int?)TopK,
                MaxReplyTokens = (int)(MaxReplyTokens ?? sampler.MaxReplyTokens),
            },
        };
        if (e.PropertyName is nameof(ImageVersion) or nameof(ImageEdits))
        {
            TakeOverVersion(isNew: e.PropertyName == nameof(ImageVersion));
        }
        else if (e.PropertyName == nameof(ImageGuidance))
        {
            OnPropertyChanged(nameof(UnwantedHint));
        }

        await _owner.StoreAsync(this);
    }

    /// <summary>Null when all of it is automatic.</summary>
    private ImageSettings? ReadImageSettings()
    {
        var settings = new ImageSettings
        {
            Steps = (int?)ImageSteps,
            Guidance = ImageGuidance,
            Size = (int?)ImageSize,
            Sampler = Given(ImageSampler),
            Schedule = Given(ImageSchedule),
            Words = Given(ImageWords),
            Unwanted = Given(ImageUnwanted),
        };
        return settings == new ImageSettings() ? null : settings;

        static string? Given(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <param name="isNew">Whether it edits is then up to the version again. Otherwise the user said so for this file.</param>
    private void TakeOverVersion(bool isNew)
    {
        if (File?.Image is not { } shape)
        {
            return;
        }

        var settings = ImageVersions.With(ImageCompanions.WithEdits(Entry.Settings, null), string.IsNullOrEmpty(ImageVersion) ? null : ImageVersion);
        if (!isNew && ImageEdits != ImageCompanions.Edits(File.Path, shape, settings))
        {
            settings = ImageCompanions.WithEdits(settings, ImageEdits);
        }

        Entry = Entry with { Settings = settings };
        if (isNew)
        {
            _isReady = false;
            ImageEdits = ImageCompanions.Edits(File.Path, shape, settings);
            _isReady = true;
        }

        ImageFiles = ListImageFiles();
        ShowVersion();
    }

    /// <summary>Whether the model changes pictures can depend on its other files, as long as the user has not said it.</summary>
    private void ShowEditing()
    {
        if (File?.Image is not { } shape || ImageCompanions.Edits(File.Path, shape, Entry.Settings) == ImageEdits)
        {
            return;
        }

        _isReady = false;
        ImageEdits = !ImageEdits;
        _isReady = true;
        ImageFiles = ListImageFiles();
    }

    /// <summary>All that depends on what the model draws as.</summary>
    private void ShowVersion()
    {
        foreach (var name in new[] { nameof(Details), nameof(AutomaticSteps), nameof(AutomaticGuidance), nameof(AutomaticSize), nameof(SamplerHint), nameof(ScheduleHint), nameof(UnwantedHint), nameof(LacksEditAddOn),
            nameof(HasRiskySampler), nameof(RiskySamplerHint) })
        {
            OnPropertyChanged(name);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSuggestion))]
    private void LowerContext() => ContextSize = SuggestedContext;

    [RelayCommand]
    private Task TestAsync(CancellationToken ct) => _owner.TestAsync(this, ct);

    [RelayCommand]
    private void StopTest() => _owner.StopTest();

    [RelayCommand]
    private Task UseAsync() => _owner.UseForConversationAsync(this);

    public Task RelocateAsync(string path) => _owner.RelocateAsync(this, path);

    [RelayCommand]
    private Task RemoveAsync() => _owner.RemoveAsync(this);
}
