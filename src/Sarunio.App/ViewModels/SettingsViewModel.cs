using System.Diagnostics;
using System.IO;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core;
using Sarunio.Core.Audio;
using Sarunio.Core.Characters;
using Sarunio.Core.Speech;

namespace Sarunio.App.ViewModels;

public sealed record ThemeOption(AppTheme Theme, string Name)
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;
}

public sealed record AnswerLengthOption(AnswerLength Length, string Name)
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;
}

public sealed record NarrationOption(NarrationAmount Amount, string Name)
{
    public static IReadOnlyList<NarrationOption> All { get; } =
        [new(NarrationAmount.None, "Speech only"), new(NarrationAmount.Sometimes, "Speech, now and then narration"), new(NarrationAmount.Always, "Speech and narration")];

    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;
}

public sealed record SilenceOption(int Seconds, string Name)
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;
}

public sealed record TextSizeOption(TextSize Size, string Name)
{
    public override string ToString() => Name;
}

public sealed record LineSpacingOption(LineSpacing Spacing, string Name)
{
    public override string ToString() => Name;
}

/// <param name="IsAvailable">False when this PC cannot do it; it is then shown, but cannot be chosen.</param>
public sealed record ImageQualityOption(Core.Images.ImageQuality Quality, string Name, bool IsAvailable = true)
{
    public override string ToString() => Name;
}

public sealed record PictureShapeOption(Core.Images.PictureShape Shape, string Name)
{
    public override string ToString() => Name;
}

/// <summary>The Settings screen. Every change is stored right away; the chat takes it over at the next visit. Used from the UI thread only.</summary>
/// <param name="services">Null in tests that need no models.</param>
/// <param name="openMicrophone">Stand-in for tests; null opens the microphone with the given name.</param>
public sealed partial class SettingsViewModel(AppServices? services = null, Func<string?, IAudioInput>? openMicrophone = null) : ObservableObject
{
    private readonly SemaphoreSlim _storing = new(1, 1);
    private CancellationTokenSource? _test;
    private bool _isReady;

    /// <summary>Counts the calls of <see cref="LoadAsync"/>. Only the latest shows something.</summary>
    private int _loads;

    /// <summary>Counts what was stored, so <see cref="LoadAsync"/> notices a change that came while it was reading.</summary>
    private int _changes;

    /// <summary>The user chose another theme.</summary>
    public event Action<AppTheme>? ThemeChosen;

    /// <summary>Asks the user before something is removed: title and question in, answer out.</summary>
    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(true);

    /// <summary>Called when no character remembers the user any more.</summary>
    public Action MemoryCleared { get; set; } = () => { };

    /// <summary>Called with the id of the key that talks from other apps, or null for none, and whether it is tapped.</summary>
    public Action<string?, bool> TalkKeyChosen { get; set; } = (_, _) => { };

    /// <summary><see cref="Core.Input.TalkKey.Id"/>; empty for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TalkKeyText), nameof(HasTalkKey))]
    public partial string TalkKey { get; set; } = "";

    public bool HasTalkKey => TalkKey.Length > 0;

    /// <summary>Tapped to start and again to send, instead of held.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TalkKeyWay))]
    public partial bool TalkKeyTaps { get; set; }

    /// <summary>Index in <see cref="TalkKeyWays"/>.</summary>
    public int TalkKeyWay
    {
        get => TalkKeyTaps ? 1 : 0;
        set => TalkKeyTaps = value == 1;
    }

    public IReadOnlyList<string> TalkKeyWays { get; } = ["Hold it while you speak", "Tap to start, tap again to send"];

    /// <summary>Waiting for the user to press the key, which the screen then records.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TalkKeyText))]
    public partial bool IsChoosingTalkKey { get; private set; }

    public string TalkKeyText => IsChoosingTalkKey ? "Press a key or mouse side button…"
        : Core.Input.TalkKey.Parse(TalkKey)?.Name ?? "Choose a key…";

    /// <summary>Waits for the next key; meanwhile the old one does nothing, so pressing it is recorded too.</summary>
    [RelayCommand]
    private void ChooseTalkKey()
    {
        IsChoosingTalkKey = true;
        TalkKeyChosen(null, TalkKeyTaps);
    }

    /// <summary>What the screen recorded; null when the user cancelled with Esc.</summary>
    public void FinishChoosingTalkKey(Core.Input.TalkKey? key)
    {
        if (!IsChoosingTalkKey)
        {
            return;
        }

        IsChoosingTalkKey = false;
        if (key is null || key.Id == TalkKey)
        {
            TalkKeyChosen(HasTalkKey ? TalkKey : null, TalkKeyTaps);
            return;
        }

        TalkKey = key.Id;
    }

    [RelayCommand]
    private void TurnOffTalkKey() => TalkKey = "";

    /// <summary>Deletes every conversation. The chat does it, because it may be in the middle of one.</summary>
    public Func<Task> DeleteAllConversations { get; set; } = () => Task.CompletedTask;

    /// <summary>Records what the models get and answer, in memory only.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsDebugLog))]
    public partial bool KeepsDebugLog { get; set; }

    /// <summary>How many conversations are saved, in words.</summary>
    [ObservableProperty]
    public partial string ConversationsText { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteConversationsCommand))]
    public partial bool HasConversations { get; private set; }

    public IReadOnlyList<ThemeOption> Themes { get; } =
        [new(AppTheme.System, "Same as Windows"), new(AppTheme.Light, "Light"), new(AppTheme.Dark, "Dark")];

    private static string VersionNumber { get; } = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";

    public string Version { get; } = $"Sarunio {VersionNumber}";

    /// <summary>What the user can give to someone who helps, exactly as it is copied; empty until it is asked for.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    public partial string Report { get; private set; } = "";

    public bool HasReport => Report.Length > 0;

    /// <summary>Whether copying worked; empty before.</summary>
    [ObservableProperty]
    public partial string ReportNote { get; private set; } = "";

    [RelayCommand]
    private async Task CreateReportAsync(CancellationToken ct)
    {
        if (services is null)
        {
            return;
        }

        (Error, ReportNote) = ("", "");
        try
        {
            Report = await services.CreateReportAsync(VersionNumber, ct);
        }
        catch (OperationCanceledException)
        {
            // Not wanted any more.
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    [RelayCommand]
    private void CopyReport()
    {
        try
        {
            System.Windows.Clipboard.SetText(Report);
            ReportNote = "Copied. Paste it wherever you want to send it.";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            ReportNote = "Another program is using the clipboard. Try again.";
        }
    }

    [RelayCommand]
    private void CloseReport() => (Report, ReportNote) = ("", "");

    public string DataFolder => AppFolders.Data;

    /// <summary>An empty id stands for the Windows default, and other ids are names of devices.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ModelOption> Microphones { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ModelOption> Speakers { get; private set; } = [];

    /// <summary>Null only while the list changes.</summary>
    [ObservableProperty]
    public partial string? Microphone { get; set; }

    [ObservableProperty]
    public partial string? Speaker { get; set; }

    public IReadOnlyList<Language> LanguageOptions { get; } = Languages.All;

    /// <summary>Code of the language the user speaks.</summary>
    [ObservableProperty]
    public partial string? SpokenLanguage { get; set; }

    /// <summary>The user chooses the models, so every screen shows what there is to know about them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsDebugLog), nameof(ShowsGraphicsCards))]
    public partial bool ChoosesModels { get; set; } = true;

    /// <summary>The cards models can run on, by the names in the settings. An empty id leaves the choice to the app.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsGraphicsCards))]
    public partial IReadOnlyList<ModelOption> GraphicsCards { get; private set; } = [];

    /// <summary>Null only while the list changes.</summary>
    [ObservableProperty]
    public partial string? GraphicsCard { get; set; }

    /// <summary>There is something to choose, or a choice to take back.</summary>
    public bool ShowsGraphicsCards => (ChoosesModels && GraphicsCards.Count > 2) || !string.IsNullOrEmpty(GraphicsCard);

    /// <summary>It is about models, but whoever has it on must be able to turn it off.</summary>
    public bool ShowsDebugLog => ChoosesModels || KeepsDebugLog;

    /// <summary>Response times and model names on the chat screen.</summary>
    [ObservableProperty]
    public partial bool ShowsDetails { get; set; }

    /// <summary>In percent.</summary>
    [ObservableProperty]
    public partial double Volume { get; set; } = 100;

    [ObservableProperty]
    public partial string UserName { get; set; } = "";

    /// <summary>What every character knows about the user, in the user's own words; may stay empty.</summary>
    [ObservableProperty]
    public partial string AboutUser { get; set; } = "";

    [ObservableProperty]
    public partial double PauseSeconds { get; set; } = 0.8;

    [ObservableProperty]
    public partial bool WaitsWhileThinking { get; set; } = true;

    /// <summary>Who can read narration aloud; see <see cref="NarratorChoice"/>.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ModelOption> Narrators { get; private set; } = NarratorChoice.Rules;

    private IReadOnlyList<VoiceChoice> _voices = [];

    /// <summary>One of <see cref="Narrators"/>; null only while the list changes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNarrationRead), nameof(CanListenToNarrator))]
    [NotifyCanExecuteChangedFor(nameof(ListenToNarratorCommand))]
    public partial string? Narrator { get; set; }

    public bool IsNarrationRead => Narrator is not null && NarratorChoice.Read(Narrator, [], null) is not { Kind: Core.Voice.NarratorKind.Nobody };

    [ObservableProperty]
    public partial bool NarratorFollowsMood { get; set; }

    /// <summary>A running conversation makes room for a voice that is tried.</summary>
    public Func<Task> PauseChat { get; set; } = () => Task.CompletedTask;

    /// <summary>Which voice a rule finds depends on the character, so only a chosen one can be heard here.</summary>
    private VoiceChoice? NarratorToHear => Narrator is null ? null : _voices.FirstOrDefault(v => NarratorChoice.OptionOf(v.Voice).Id == Narrator);

    public bool CanListenToNarrator => services is not null && NarratorToHear is not null;

    [RelayCommand(CanExecute = nameof(CanListenToNarrator))]
    private async Task ListenToNarratorAsync(CancellationToken ct)
    {
        if (services is null || NarratorToHear is not { } choice)
        {
            return;
        }

        Error = "";
        try
        {
            await WaitForStoringAsync();
            var settings = await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data), ct);
            using var use = await services.UseModelsAsync("the voice has been heard", ct);
            var models = await services.GetModelsAsync();
            if (!models.IsLoaded(choice.Model))
            {
                await PauseChat();
            }

            await Task.Run(async () =>
            {
                var engine = (await models.LoadVoiceAsync(choice.Model, ct)).Engine;
                engine.UseLanguage("en");
                await new Core.Voice.Speaker(services.OpenSpeakers(settings)) { Speakable = new Core.Voice.Speakable(settings.Pronunciations) }.SpeakAsync(
                    engine, Core.Conversation.ReadAloud.Narrate("[tense] *The lights go out, and something moves in the dark.*", choice.Voice.Id, engine.FollowsManner, settings.NarratorFollowsMood), 1, null, ct);
            }, ct);
        }
        catch (OperationCanceledException)
        {
            // The user has left the screen.
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    private void ShowNarrators(AppSettings settings, IReadOnlyList<VoiceChoice> voices)
    {
        _voices = voices;
        var isOneModel = _voices.DistinctBy(v => v.Model.Id).Count() < 2;
        var stored = Core.Voice.NarratorVoice.Of(settings);
        Narrators = NarratorChoice.Complete([.. NarratorChoice.Rules, .. _voices.Select(v => NarratorChoice.OptionOf(v.Voice, isOneModel ? null : v.ModelName))], stored);
        (Narrator, NarratorFollowsMood) = (NarratorChoice.KeyOf(stored), settings.NarratorFollowsMood);
        OnPropertyChanged(nameof(CanListenToNarrator));
        ListenToNarratorCommand.NotifyCanExecuteChanged();
    }

    public IReadOnlyList<AnswerLengthOption> AnswerLengths { get; } =
        [new(AnswerLength.Short, "Short, about 2 sentences"), new(AnswerLength.Medium, "Medium, about 4 sentences"), new(AnswerLength.Long, "Long, about 8 sentences")];

    [ObservableProperty]
    public partial AnswerLength AnswerLength { get; set; } = AnswerLength.Medium;

    public IReadOnlyList<NarrationOption> Narrations => NarrationOption.All;

    /// <summary>How new characters talk.</summary>
    [ObservableProperty]
    public partial NarrationAmount Narration { get; set; }

    /// <summary>What a character does when the user says nothing.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SilenceOption> Silences { get; private set; } = CreateSilences(0);

    [ObservableProperty]
    public partial int SilenceSeconds { get; set; }

    /// <param name="chosen">Another time than these can stand in the file.</param>
    private static IReadOnlyList<SilenceOption> CreateSilences(int chosen) =>
        [.. new[] { 0, 10, 20, 30, 60, chosen }.Distinct().Order().Select(s => new SilenceOption(s, s == 0 ? "They wait for me" : s == 60 ? "They go on after 1 minute" : $"They go on after {s} seconds"))];

    public IReadOnlyList<TextSizeOption> TextSizes { get; } =
        [new(TextSize.Small, "Small"), new(TextSize.Normal, "Normal"), new(TextSize.Large, "Large"), new(TextSize.Larger, "Larger")];

    [ObservableProperty]
    public partial TextSize TextSize { get; set; } = TextSize.Normal;

    public IReadOnlyList<LineSpacingOption> LineSpacings { get; } =
        [new(LineSpacing.Compact, "Close"), new(LineSpacing.Normal, "Normal"), new(LineSpacing.Relaxed, "Wide")];

    [ObservableProperty]
    public partial LineSpacing LineSpacing { get; set; } = LineSpacing.Normal;

    /// <summary>Less room around messages and a smaller portrait.</summary>
    [ObservableProperty]
    public partial bool IsCompact { get; set; }

    /// <summary>Each message shows when it was said.</summary>
    [ObservableProperty]
    public partial bool ShowsTimes { get; set; }

    /// <summary>How the voices say names and made-up words, for every character, one per line.</summary>
    [ObservableProperty]
    public partial string PronunciationText { get; set; } = "";

    /// <summary>In percent.</summary>
    [ObservableProperty]
    public partial double Sensitivity { get; set; } = 50;

    /// <summary>Best is only possible with a graphics card that has the memory; see <see cref="Core.Images.ImageQualities.CanDrawBest"/>.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ImageQualityOption> ImageQualities { get; private set; } = CreateQualities(canDrawBest: true);

    [ObservableProperty]
    public partial Core.Images.ImageQuality ImageQuality { get; set; } = Core.Images.ImageQuality.Balanced;

    /// <summary>Why Best cannot be chosen; empty when it can.</summary>
    [ObservableProperty]
    public partial string ImageQualityHint { get; private set; } = "";

    public IReadOnlyList<PictureShapeOption> SceneShapes { get; } =
        [new(Core.Images.PictureShape.Wide, "Wide"), new(Core.Images.PictureShape.Square, "Square"), new(Core.Images.PictureShape.Tall, "Tall")];

    [ObservableProperty]
    public partial Core.Images.PictureShape SceneShape { get; set; } = Core.Images.PictureShape.Wide;

    /// <summary>Pictures in the chat keep the face of the character's portrait; see <see cref="Core.AppSettings.KeepsFace"/>.</summary>
    [ObservableProperty]
    public partial bool KeepsFace { get; set; } = true;

    /// <summary>A character may send a picture when the user asks for one; see <see cref="Core.AppSettings.CharactersSendPictures"/>.</summary>
    [ObservableProperty]
    public partial bool CharactersSendPictures { get; set; } = true;

    private static IReadOnlyList<ImageQualityOption> CreateQualities(bool canDrawBest) =>
    [
        new(Core.Images.ImageQuality.Fast, "Fast"),
        new(Core.Images.ImageQuality.Balanced, "Balanced"),
        new(Core.Images.ImageQuality.Best, canDrawBest ? "Best" : "Best (needs 12 GB of graphics memory)", canDrawBest),
    ];

    [ObservableProperty]
    public partial AppTheme Theme { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TestText))]
    public partial bool IsTesting { get; private set; }

    public string TestText => IsTesting ? "Stop" : "Test";

    /// <summary>What the user should do now, during the test.</summary>
    [ObservableProperty]
    public partial string TestStep { get; private set; } = "";

    /// <summary>What the last test found; null before it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVerdict), nameof(VerdictSeverity))]
    public partial MicrophoneVerdict? Verdict { get; private set; }

    public Wpf.Ui.Controls.InfoBarSeverity VerdictSeverity =>
        Verdict is { IsGood: true } ? Wpf.Ui.Controls.InfoBarSeverity.Success : Wpf.Ui.Controls.InfoBarSeverity.Warning;

    public bool HasVerdict
    {
        get => Verdict is not null;
        set => Verdict = value ? Verdict : null;
    }

    /// <summary>What the microphone hears during the test, from 0 to 1.</summary>
    [ObservableProperty]
    public partial double Level { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = "";

    public bool HasError
    {
        get => Error.Length > 0;
        set => Error = value ? Error : "";
    }

    /// <summary>Reads everything again, because devices come and go.</summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        var load = ++_loads;
        Error = "";
        try
        {
            // What takes a while comes first. On a second visit the screen already shows everything, and what the user
            // changes there meanwhile must not be lost, so the settings themselves are read last and shown at once.
            var (microphones, speakers) = await Task.Run(() => (AudioDevices.ListMicrophones(), AudioDevices.ListSpeakers()));
            await WaitForStoringAsync();
            var language = (await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data))).Language;
            var voices = services is null ? [] : await services.ListVoicesAsync(language);
            var hardware = await (services?.MeasureAsync() ?? Core.Models.HardwareInfo.DetectAsync(CancellationToken.None));
            int changes;
            AppSettings settings;
            do
            {
                changes = _changes;
                await WaitForStoringAsync();
                settings = await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data));
            }
            while (changes != _changes);

            // Nothing may be awaited from here on, not even a method that is finished already: a click could come between.
            if (load != _loads)
            {
                // The screen was opened again, and that visit shows it.
                return;
            }

            _isReady = false;
            Show(settings, microphones, speakers, voices, hardware);
            _isReady = true;
            await ShowMemoryAsync();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            // Nothing is stored then, so a mistake in the file can still be repaired by hand.
            _isReady = _isReady && load != _loads;
            Error = AppServices.Describe(e);
        }
    }

    /// <summary>Must not wait for anything, because what the user changes while this runs is not stored.</summary>
    private void Show(AppSettings settings, IReadOnlyList<AudioDevice> microphones, IReadOnlyList<AudioDevice> speakers, IReadOnlyList<VoiceChoice> voices, Core.Models.HardwareInfo hardware)
    {
        // The lists first: a box forgets its choice when its list changes.
        (Microphones, var microphone) = CreateOptions(microphones, settings.Microphone);
        (Speakers, var speaker) = CreateOptions(speakers, settings.Speaker);
        (Microphone, Speaker) = (microphone, speaker);
        (Volume, UserName, Theme) = (Math.Round(settings.Volume * 100), settings.UserName, settings.Theme);
        AboutUser = settings.AboutUser;
        Mode.Current.ChoosesModels = ChoosesModels = settings.ChoosesModels;
        (SpokenLanguage, ShowsDetails, KeepsDebugLog) = (settings.Language ?? "en", settings.ShowsDetails, settings.KeepsDebugLog);
        (PauseSeconds, WaitsWhileThinking, Sensitivity) = (settings.PauseSeconds, settings.WaitsWhileThinking, Math.Round(settings.Sensitivity * 100));
        ShowNarrators(settings, voices);
        (AnswerLength, Narration) = (settings.AnswerLength, settings.Narration);
        Silences = CreateSilences(settings.SilenceSeconds);
        SilenceSeconds = settings.SilenceSeconds;
        (TextSize, LineSpacing, IsCompact, ShowsTimes) = (settings.TextSize, settings.LineSpacing, settings.IsCompact, settings.ShowsTimes);
        PronunciationText = Core.Voice.Pronunciation.Show(settings.Pronunciations);
        GraphicsCards = CreateCards(hardware, settings.GraphicsCard);
        GraphicsCard = settings.GraphicsCard ?? "";
        var canDrawBest = Core.Images.ImageQualities.CanDrawBest(hardware);
        ImageQualities = CreateQualities(canDrawBest);
        ImageQualityHint = canDrawBest ? "Best takes about three times as long as Balanced, for more detail."
            : "Best draws at a larger size for more detail, and needs a graphics card with 12 GB of memory or more.";
        (ImageQuality, SceneShape) = (canDrawBest || settings.ImageQuality != Core.Images.ImageQuality.Best ? settings.ImageQuality : Core.Images.ImageQuality.Balanced,
            settings.SceneShape);
        KeepsFace = settings.KeepsFace;
        CharactersSendPictures = settings.CharactersSendPictures;
        (TalkKey, TalkKeyTaps) = (Core.Input.TalkKey.Parse(settings.TalkKey)?.Id ?? "", settings.TalkKeyTaps);
    }

    private static IReadOnlyList<ModelOption> CreateCards(Core.Models.HardwareInfo hardware, string? chosen)
    {
        List<ModelOption> cards = [new("", "Whichever suits best"), .. Core.Models.GraphicsCard.List(hardware).Select(c => new ModelOption(c.Name, c.Name))];
        if (chosen is not null && !cards.Exists(c => c.Id == chosen))
        {
            cards.Add(new(chosen, $"{chosen} (not found)"));
        }

        return cards;
    }

    /// <summary>How much the characters remember about the user, in words.</summary>
    [ObservableProperty]
    public partial string MemoryText { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearMemoryCommand))]
    public partial bool HasMemory { get; private set; }

    private async Task ShowMemoryAsync()
    {
        var history = new ChatHistoryStore(AppFolders.Data);
        var conversations = await history.CountConversationsAsync();
        (HasConversations, ConversationsText) = (conversations > 0, conversations switch
        {
            0 => "None are saved.",
            1 => "1 is saved, on this PC only.",
            _ => $"{conversations} are saved, on this PC only.",
        });
        var (facts, characters) = await history.CountMemoriesAsync();
        HasMemory = facts > 0;
        MemoryText = facts == 0
            ? "Nothing yet. They learn about you when a new conversation starts."
            : $"{facts} {(facts == 1 ? "thing" : "things")} about you, remembered by {characters} {(characters == 1 ? "character" : "characters")}";
    }

    [RelayCommand(CanExecute = nameof(HasConversations))]
    private async Task DeleteConversationsAsync()
    {
        if (!await Confirm("Delete conversations", "Delete every conversation with every character for good? It cannot be undone. What the characters remember about you stays."))
        {
            return;
        }

        try
        {
            await DeleteAllConversations();
            await ShowMemoryAsync();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    /// <summary>Every character forgets the user.</summary>
    [RelayCommand(CanExecute = nameof(HasMemory))]
    private async Task ClearMemoryAsync()
    {
        if (!await Confirm("Clear memory", "Should every character forget everything about you? This cannot be undone. Your conversations stay."))
        {
            return;
        }

        try
        {
            await new ChatHistoryStore(AppFolders.Data).ClearMemoryAsync(null);
            MemoryCleared();
            await ShowMemoryAsync();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    /// <summary>Finds out whether the microphone is good enough, or stops that.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task TestMicrophoneAsync()
    {
        if (_test is not null)
        {
            StopTest();
            return;
        }

        if (services is null)
        {
            return;
        }

        using var test = new CancellationTokenSource();
        (_test, IsTesting, Error, Verdict, TestStep) = (test, true, "", null, "Please be quiet for a moment…");
        var name = string.IsNullOrEmpty(Microphone) ? null : Microphone;
        IProgress<double> progress = new Progress<double>(level => Level = _test == test ? level : 0);
        IProgress<string> step = new Progress<string>(text => TestStep = _test == test ? text : "");
        var shown = 0.0;
        void ShowLevel(float loudest)
        {
            // Ears hear loudness in ratios, not in amounts, so the bar shows 60 decibels. It rises at once and falls
            // within about a second, or it would only flicker.
            var level = Math.Clamp(1 + (Math.Log10(Math.Max(loudest, 1e-6)) / 3), 0, 1);
            shown = Math.Max(level, shown - 0.03);
            progress.Report(shown);
        }

        try
        {
            Verdict = await services.TestMicrophoneAsync(openMicrophone?.Invoke(name) ?? new MicCapture(name),
                () => step.Report("Now say a sentence or two, the way you talk to a character."), ShowLevel, () => step.Report("Writing down what you said…"), test.Token);
        }
        catch (OperationCanceledException)
        {
            // Stopped on purpose.
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
        finally
        {
            (_test, IsTesting, Level, TestStep) = (null, false, 0, "");
        }
    }

    /// <summary>Nobody expects to be listened to after leaving the screen.</summary>
    public void StopTest()
    {
        _test?.Cancel();
        ListenToNarratorCommand.Cancel();
    }

    [RelayCommand]
    private async Task TestSpeakerAsync(CancellationToken ct)
    {
        Error = "";
        var player = new AudioPlayer { Device = string.IsNullOrEmpty(Speaker) ? null : Speaker, Volume = (float)(Volume / 100) };
        try
        {
            await Task.Run(() => Chime.PlayAsync(player, ct), ct);
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    [RelayCommand]
    private static void OpenDataFolder()
    {
        Directory.CreateDirectory(AppFolders.Data);
        Process.Start(new ProcessStartInfo(AppFolders.Data) { UseShellExecute = true })?.Dispose();
    }

    protected override async void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_isReady)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(Microphone) when Microphone is { } microphone:
                StopTest();
                await StoreAsync(s => s with { Microphone = microphone.Length == 0 ? null : microphone });
                break;
            case nameof(Speaker) when Speaker is { } speaker:
                await StoreAsync(s => s with { Speaker = speaker.Length == 0 ? null : speaker });
                break;
            case nameof(SpokenLanguage) when SpokenLanguage is { } language:
                await StoreAsync(s => s with { Language = language });
                break;
            case nameof(ChoosesModels):
                var chooses = Mode.Current.ChoosesModels = ChoosesModels;
                await StoreAsync(s => s with { ChoosesModels = chooses });
                break;
            case nameof(GraphicsCard) when GraphicsCard is { } card:
                await StoreAsync(s => s with { GraphicsCard = card.Length == 0 ? null : card });
                break;
            case nameof(ShowsDetails):
                var details = ShowsDetails;
                await StoreAsync(s => s with { ShowsDetails = details });
                break;
            case nameof(KeepsDebugLog):
                var keeps = DebugLog.IsOn = KeepsDebugLog;
                await StoreAsync(s => s with { KeepsDebugLog = keeps });
                break;
            case nameof(Volume):
                var volume = (float)Math.Round(Volume / 100, 2);
                await StoreAsync(s => s with { Volume = volume });
                break;
            case nameof(UserName) when !string.IsNullOrWhiteSpace(UserName):
                var name = UserName.Trim();
                await StoreAsync(s => s with { UserName = name });
                break;
            case nameof(AboutUser):
                var about = AboutUser.Trim();
                await StoreAsync(s => s with { AboutUser = about });
                break;
            case nameof(PauseSeconds):
                var pause = Math.Round(PauseSeconds, 1);
                await StoreAsync(s => s with { PauseSeconds = pause });
                break;
            case nameof(AnswerLength):
                var length = AnswerLength;
                await StoreAsync(s => s with { AnswerLength = length });
                break;
            case nameof(Narration):
                var narration = Narration;
                await StoreAsync(s => s with { Narration = narration });
                break;
            case nameof(SilenceSeconds):
                var silence = SilenceSeconds;
                await StoreAsync(s => s with { SilenceSeconds = silence });
                break;
            case nameof(TextSize):
                var size = TextSize;
                await StoreAsync(s => s with { TextSize = size });
                break;
            case nameof(LineSpacing):
                var spacing = LineSpacing;
                await StoreAsync(s => s with { LineSpacing = spacing });
                break;
            case nameof(IsCompact):
                var compact = IsCompact;
                await StoreAsync(s => s with { IsCompact = compact });
                break;
            case nameof(ShowsTimes):
                var times = ShowsTimes;
                await StoreAsync(s => s with { ShowsTimes = times });
                break;
            case nameof(PronunciationText):
                var list = Core.Voice.Pronunciation.Parse(PronunciationText);
                await StoreAsync(s => s with { Pronunciations = list });
                break;
            case nameof(ImageQuality):
                var quality = ImageQuality;
                await StoreAsync(s => s with { ImageQuality = quality });
                break;
            case nameof(SceneShape):
                var shape = SceneShape;
                await StoreAsync(s => s with { SceneShape = shape });
                break;
            case nameof(CharactersSendPictures):
                var sendPictures = CharactersSendPictures;
                await StoreAsync(s => s with { CharactersSendPictures = sendPictures });
                break;
            case nameof(KeepsFace):
                var keepsFace = KeepsFace;
                await StoreAsync(s => s with { KeepsFace = keepsFace });
                break;
            case nameof(Narrator) when Narrator is { } reader:
                var voices = _voices.Select(v => v.Voice).ToList();
                await StoreAsync(s => NarratorChoice.Read(reader, voices, s.Narrator) switch
                {
                    { Kind: Core.Voice.NarratorKind.Nobody } => s with { ReadsNarration = false },
                    var narrator => s with { ReadsNarration = true, Narrator = narrator },
                });
                break;
            case nameof(NarratorFollowsMood):
                var follows = NarratorFollowsMood;
                await StoreAsync(s => s with { NarratorFollowsMood = follows });
                break;
            case nameof(WaitsWhileThinking):
                var waits = WaitsWhileThinking;
                await StoreAsync(s => s with { WaitsWhileThinking = waits });
                break;
            case nameof(Sensitivity):
                var sensitivity = Math.Round(Sensitivity / 100, 2);
                await StoreAsync(s => s with { Sensitivity = sensitivity });
                break;
            case nameof(TalkKey) or nameof(TalkKeyTaps):
                var (key, taps) = (TalkKey.Length == 0 ? null : TalkKey, TalkKeyTaps);
                TalkKeyChosen(key, taps);
                await StoreAsync(s => s with { TalkKey = key, TalkKeyTaps = taps });
                break;
            case nameof(Theme):
                var theme = Theme;
                ThemeChosen?.Invoke(theme);
                await StoreAsync(s => s with { Theme = theme });
                break;
        }
    }

    /// <summary>Waits until the last change is on the disk.</summary>
    public async Task WaitForStoringAsync()
    {
        await _storing.WaitAsync();
        _storing.Release();
    }

    /// <returns>The choices, and the one that is stored. A device that is not connected stays in the list, so it is not forgotten.</returns>
    private static (IReadOnlyList<ModelOption> Options, string Chosen) CreateOptions(IReadOnlyList<AudioDevice> devices, string? stored)
    {
        var standard = devices.FirstOrDefault(d => d.IsDefault)?.Name;
        var options = new List<ModelOption> { new("", standard is null ? "Windows default" : $"Windows default ({standard})") };
        options.AddRange(devices.Select(d => new ModelOption(d.Name, d.Name)));
        if (string.IsNullOrWhiteSpace(stored))
        {
            return (options, "");
        }

        var known = AudioDevices.Find(devices, stored);
        if (known is null)
        {
            options.Add(new ModelOption(stored, $"{stored} (not connected)"));
        }

        return (options, known?.Name ?? stored);
    }

    private async Task StoreAsync(Func<AppSettings, AppSettings> change)
    {
        _changes++;
        await _storing.WaitAsync();
        try
        {
            await Task.Run(() => AppSettings.UpdateAsync(AppFolders.Data, change));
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
}
