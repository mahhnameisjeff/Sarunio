using System.Runtime.CompilerServices;
using System.Windows.Threading;
using Microsoft.Extensions.Time.Testing;
using Sarunio.App.Services;
using Sarunio.App.ViewModels;
using Sarunio.Core;
using Sarunio.Core.Audio;
using Sarunio.Core.Characters;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Core.Speech;
using Sarunio.Core.Tests;
using Sarunio.Core.Voice;

// Every test has the app's folder to itself, and there is only one of those at a time.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace Sarunio.App.Tests;

/// <summary>The app without windows: its view models, its own data folder, and engines that do what a test wants.</summary>
internal sealed class TestApp : IAsyncDisposable
{
    private readonly TestModelFiles _files = new();

    private TestApp()
    {
        AppFolders.UseRoot(_files.Folder);
        var registry = new BackendRegistry();
        foreach (var backend in Enum.GetValues<ModelRole>().Select(role => new FakeBackend(role, Engine)))
        {
            registry.Register(backend);
        }

        const ulong gb = 1UL << 30;
        var gpu = new GpuInfo("Card", 1, new Version(1, 3), null, 12 * gb, 10 * gb);
        Services = new AppServices(Task.FromResult(registry), Task.FromResult(new HardwareInfo("CPU", 8, 32 * gb, 16 * gb, [gpu]))) { OpenSpeakers = _ => new FakeSpeakers() };
        var conversations = new ConversationService(Services, _ => Microphone, (_, _) => new FakeSpeakers()) { CharactersSpeakFirst = false, Time = Time };
        Chat = new ChatViewModel(conversations, () => Task.CompletedTask, Dispatcher.CurrentDispatcher) { IsOnScreen = true };
        Characters = new CharactersViewModel(Services, Chat);
        Models = new ModelsViewModel(Services, Chat);
        Past = new PastConversationsViewModel(Chat);
    }

    public FakeEngine Engine { get; } = new();

    /// <summary>Only for how long nobody says anything.</summary>
    public FakeTimeProvider Time { get; } = new();

    public FakeMicrophone Microphone { get; } = new();

    public AppServices Services { get; }

    public ChatViewModel Chat { get; }

    public CharactersViewModel Characters { get; }

    public ModelsViewModel Models { get; }

    public PastConversationsViewModel Past { get; }

    public TestModelFiles Files => _files;

    /// <summary>Runs a test on a thread like the one of a WPF app.</summary>
    public static void Run(Func<TestApp, Task> test)
    {
        Exception? problem = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            async Task RunAsync()
            {
                try
                {
                    await using var app = new TestApp();
                    await app.SetUpAsync();
                    await test(app).WaitAsync(TimeSpan.FromSeconds(30));
                }
                catch (Exception e)
                {
                    problem = e;
                }
                finally
                {
                    Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            }

            _ = RunAsync();
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The test hangs.");
        if (problem is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(problem);
        }
    }

    public static async Task Until(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string what = "")
    {
        for (var i = 0; !condition(); i++)
        {
            Assert.True(i < 1000, $"Never happened: {what}");
            await Task.Delay(10);
        }
    }

    public async Task StartChatAsync()
    {
        await Chat.StartAsync();
        Assert.Equal("", Chat.Error);
        Assert.True(Chat.IsReady);
    }

    public async Task<string> SayAsync(string text)
    {
        var before = Chat.Messages.Count;
        Chat.Input = text;
        Chat.SendCommand.Execute(null);
        await Until(() => Chat.HasError || (Chat.Messages.Count >= before + 2 && Chat.State == Core.Conversation.ConversationState.Idle));
        return Chat.HasError ? Chat.Error : Chat.Messages[^1].Text;
    }

    public async ValueTask DisposeAsync()
    {
        Engine.Drawing.TrySetResult();
        await Chat.StopAsync();
        await Characters.WaitForStoringAsync();
        await Services.DisposeAsync();
        _files.Dispose();
    }

    private async Task SetUpAsync()
    {
        // As in a data folder from before there was a choice.
        Mode.Current.ChoosesModels = (await AppSettings.UpdateAsync(AppFolders.Data, s => s with { ChoosesModels = true })).ChoosesModels;
        var store = new CharacterStore(AppFolders.Data);
        await store.SaveAsync(new Character { Id = "anna", Name = "Anna", PortraitPrompt = "a woman" });
        await store.SaveAsync(new Character { Id = "bert", Name = "Bert" });
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await Services.GetBackendsAsync());
        await library.AddAsync(_files.WriteChatModel("chat.gguf", words: 50_000_000));
        await library.AddAsync(_files.WriteWhisper("ears.bin"));
        await library.AddAsync(_files.WriteOnnx("voice1.onnx", "tokens", "style", "speed"), ModelRole.Tts);
        await library.AddAsync(_files.WriteOnnx("voice2.onnx", "tokens", "style", "speed"), ModelRole.Tts);
        await library.AddAsync(_files.WriteGguf("art.gguf", new Dictionary<string, object>(),
            ("model.diffusion_model.input_blocks.0.0.weight", [4], 16), ("first_stage_model.x", [4], 16), ("cond_stage_model.x", [4], 16)));
    }
}
