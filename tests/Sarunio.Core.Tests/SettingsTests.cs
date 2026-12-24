using Sarunio.Core.Audio;

namespace Sarunio.Core.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sarunio-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public SettingsTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Task WriteAsync(string json) => File.WriteAllTextAsync(Path.Combine(_folder, "settings.json"), json, Ct);

    [Fact]
    public async Task ChangesAtTheSameTime_AllSurvive()
    {
        await Task.WhenAll(
            AppSettings.UpdateAsync(_folder, s => s with { Volume = 0.4f }, Ct),
            AppSettings.UpdateAsync(_folder, s => s with { Character = "mira" }, Ct),
            AppSettings.UpdateAsync(_folder, s => s with { Theme = AppTheme.Dark }, Ct),
            AppSettings.UpdateAsync(_folder, s => s with { Window = new WindowPlace(-5, 10, 900, 700, true) }, Ct));

        Assert.Equal(
            AppSettings.Fresh with { Volume = 0.4f, Character = "mira", Theme = AppTheme.Dark, Window = new WindowPlace(-5, 10, 900, 700, true) },
            await AppSettings.LoadAsync(_folder, Ct));
    }

    [Fact]
    public async Task AboutTheUser_IsKept_CutWhenItIsTooLong_AndNeedsANewStart()
    {
        await AppSettings.UpdateAsync(_folder, s => s with { AboutUser = "I am a nurse." }, Ct);
        var read = await AppSettings.LoadAsync(_folder, Ct);
        Assert.Equal("I am a nurse.", read.AboutUser);
        Assert.False(new AppSettings().IsSameForConversation(read));

        await WriteAsync($$"""{"aboutUser":"{{new string('x', AppSettings.LongestAboutUser + 1)}}"}""");
        Assert.Equal(AppSettings.LongestAboutUser, (await AppSettings.LoadAsync(_folder, Ct)).AboutUser.Length);
        await WriteAsync("""{"aboutUser":null}""");
        Assert.Equal("", (await AppSettings.LoadAsync(_folder, Ct)).AboutUser);
    }

    /// <summary>Nobody misses a screen they know, and nobody new sees more than they need.</summary>
    [Fact]
    public async Task ChoosingModels_StaysOn_ForWhoeverHadTheAppBefore_AndIsOffForAllOthers()
    {
        Assert.False((await AppSettings.LoadAsync(_folder, Ct)).ChoosesModels);
        await AppSettings.UpdateAsync(_folder, s => s with { Volume = 0.4f }, Ct);
        Assert.False((await AppSettings.LoadAsync(_folder, Ct)).ChoosesModels);

        await WriteAsync("""{"volume":0.4}""");
        var before = await AppSettings.LoadAsync(_folder, Ct);
        Assert.True(before.ChoosesModels);
        Assert.False(before.IsSameForConversation(before with { ChoosesModels = false }));

        await WriteAsync("{ broken");
        Assert.False((await AppSettings.LoadOrResetAsync(_folder, Ct)).Settings.ChoosesModels);
    }

    [Fact]
    public async Task PronunciationList_IsKept_AndComparedByItsEntries()
    {
        await AppSettings.UpdateAsync(_folder, s => s with { Pronunciations = [new("Saoirse", "Seer-sha")] }, Ct);

        var read = await AppSettings.LoadAsync(_folder, Ct);
        Assert.Equal(AppSettings.Fresh with { Pronunciations = [new("Saoirse", "Seer-sha")] }, read);
        Assert.NotEqual(new AppSettings(), read);
        Assert.True(AppSettings.Fresh.IsSameForConversation(read));
    }

    [Fact]
    public async Task HandWrittenFiles_StillWork_WithinLimits()
    {
        await WriteAsync("""{ "microphone": "Realtek", "volume": 7, "userName": " ", "pauseSeconds": 99, "sensitivity": -1, "theme": "light" }""");
        var settings = await AppSettings.LoadAsync(_folder, Ct);
        Assert.Equal(new AppSettings { Microphone = "Realtek", Volume = 1, UserName = "Friend", PauseSeconds = 3, Sensitivity = 0.1, Theme = AppTheme.Light }, settings);
        Assert.Equal((0.9f, TimeSpan.FromSeconds(3)), (settings.ToListeningSettings().Threshold, settings.ToListeningSettings().EndOfSpeechDelay));

        // What applied before there was a screen still applies to whoever changes nothing.
        Assert.Equal(new Speech.ListeningSettings(), new AppSettings().ToListeningSettings());
    }

    [Fact]
    public async Task BrokenFile_IsNeverOverwritten()
    {
        await WriteAsync("{ broken");
        await Assert.ThrowsAsync<InvalidDataException>(() => AppSettings.UpdateAsync(_folder, s => s with { Volume = 0 }, Ct));
        Assert.Equal("{ broken", await File.ReadAllTextAsync(Path.Combine(_folder, "settings.json"), Ct));
    }

    [Fact]
    public void OnlySoundAndName_NeedANewStart()
    {
        var settings = new AppSettings();
        Assert.True(settings.IsSameForConversation(settings with { Theme = AppTheme.Dark, Window = new WindowPlace(0, 0, 1, 1, false), Character = "x", ModelsFolder = "x" }));

        // Coming back from the small window, or choosing how pictures are drawn, must not cut the character off.
        Assert.True(settings.IsSameForConversation(settings with
        {
            SmallWindow = new WindowPlace(0, 0, 1, 1, false), TalkKey = "F9", TalkKeyTaps = true, GraphicsCard = "x",
            ImageQuality = Images.ImageQuality.Best, SceneShape = Images.PictureShape.Square,
            Narration = Characters.NarrationAmount.Always,
        }));
        Assert.All(
            [settings with { Speaker = "x" }, settings with { Microphone = "x" }, settings with { Volume = 0.5f }, settings with { UserName = "x" }, settings with { PauseSeconds = 1 }, settings with { WaitsWhileThinking = false }, settings with { ReadsNarration = true }, settings with { Narrator = Voice.NarratorVoice.Same }, settings with { NarratorFollowsMood = true }, settings with { AnswerLength = AnswerLength.Short }, settings with { Sensitivity = 0.6 }],
            other => Assert.False(settings.IsSameForConversation(other)));
    }

    [Fact]
    public void Devices_AreFoundByNameOrPart_AndMissingOnesExplained()
    {
        AudioDevice[] devices = [new("1", "CABLE 2 Output", false), new("2", "CABLE", false), new("3", "Headset (USB)", true)];
        Assert.Equal((null, "2", "3"), (AudioDevices.FindId(devices, " ", "microphone"), AudioDevices.FindId(devices, "cable", "microphone"), AudioDevices.FindId(devices, "usb", "microphone")));

        // Earbuds in their case: the default meanwhile, and the user hears why.
        Assert.Null(AudioDevices.FindId(devices, "Headset (OnePlus Buds 4)", "microphone"));
        var notes = AudioDevices.ExplainMissing("Headset (OnePlus Buds 4)", "Headphones (OnePlus Buds 4)", devices, devices);
        Assert.Equal(2, notes.Count);
        Assert.Contains("Headset (OnePlus Buds 4), is not connected", notes[0]);
        Assert.Empty(AudioDevices.ExplainMissing("usb", null, devices, devices));
    }

    [Fact]
    public void Chime_StartsAndEndsWithoutAClick_AndIsNotTooLoud()
    {
        var samples = Chime.Create().Samples;
        Assert.InRange(samples.Max(Math.Abs), 0.1f, 0.7f);
        Assert.True(Math.Abs(samples[0]) < 0.01f && samples.TakeLast(100).All(s => Math.Abs(s) < 0.01f));
    }
}
