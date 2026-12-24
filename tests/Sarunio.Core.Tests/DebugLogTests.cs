using System.Runtime.CompilerServices;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

/// <summary>The log is shared by the whole app, so tests look for their own words in it.</summary>
[Collection(Shared)]
public sealed class DebugLogTests : IDisposable
{
    /// <summary>For all tests that turn the log on: one would turn it off for the other.</summary>
    internal const string Shared = "Debug log";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => DebugLog.IsOn = false;

    private static async Task<string> ReadAsync(ILlmEngine engine, string question)
    {
        var reply = "";
        await foreach (var piece in engine.StreamReplyAsync([new(ChatRole.System, "Be kind."), new(ChatRole.User, question)], new SamplerSettings(), Ct))
        {
            reply += piece;
        }

        return reply;
    }

    [Fact]
    public async Task RecordsPromptAndAnswer_OnlyWhenTheUserWantsIt_AndForgetsWhenTurnedOff()
    {
        var engine = new LoggedChat(new Parrot(), new ModelRun(ModelRole.Chat, "llama", "on the processor"));
        DebugLog.IsOn = false;
        Assert.Equal("Echo: secret one", await ReadAsync(engine, "secret one"));
        Assert.DoesNotContain(DebugLog.Read(), e => e.Text.Contains("secret one"));

        DebugLog.IsOn = true;
        Assert.Equal("Echo: secret two", await ReadAsync(engine, "secret two"));
        Assert.Equal("{}", await engine.WriteJsonAsync([new(ChatRole.User, "notes three")], "{}", new SamplerSettings(), Ct));

        var entry = DebugLog.Read().Single(e => e.Text.Contains("secret two"));
        Assert.Contains("Echo: secret two", entry.Text);
        Assert.Contains("[system]\nBe kind.", entry.Text);
        Assert.Contains("temperature 0.8", entry.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Chat model: Reply in", DebugLog.Format([entry]));
        Assert.Contains(DebugLog.Read(), e => e.Text.Contains("notes three"));

        DebugLog.IsOn = false;
        Assert.DoesNotContain(DebugLog.Read(), e => e.Text.Contains("secret two"));
    }

    [Fact]
    public async Task DetailLog_GetsEverything_AlsoWhenTheUserWantsNoLog()
    {
        var seen = new System.Collections.Concurrent.ConcurrentQueue<DebugEntry>();
        DebugLog.IsOn = false;
        DetailLog.Written += seen.Enqueue;
        try
        {
            DebugLog.Write("Test", "short cobalt", "text cobalt");
            DebugLog.Write("Test", "known cobalt", "text cobalt", isKnown: true);
            await ReadAsync(new LoggedChat(new Parrot(), new ModelRun(ModelRole.Chat, "llama", "on the processor")), "cobalt question");
        }
        finally
        {
            DetailLog.Written -= seen.Enqueue;
        }

        Assert.Equal("text cobalt", seen.Single(e => e.Title == "short cobalt").Text);
        Assert.Equal("", seen.Single(e => e.Title == "known cobalt").Text);
        Assert.Contains(seen, e => e is { Title: "The whole answer", Text: "Echo: cobalt question" });
        Assert.DoesNotContain(DebugLog.Read(), e => e.ToString().Contains("cobalt", StringComparison.Ordinal));
    }

    [Fact]
    public void Log_NeverGrowsWithoutEnd()
    {
        DebugLog.IsOn = true;
        for (var i = 0; i < 700; i++)
        {
            DebugLog.Write("Test", $"entry {i}", new string('x', 20_000));
        }

        var entries = DebugLog.Read();
        Assert.InRange(entries.Count, 1, 500);
        Assert.True(entries.Sum(e => (long)e.Text.Length) <= 5_000_000);
    }

    [Fact]
    public async Task DeletedConversations_AreGoneFromTheFile_AlsoThoseOfDeletedCharacters_AndWordsTakenBack()
    {
        var folder = Path.Combine(Path.GetTempPath(), "sarunio-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChatHistoryStore(folder);
            bool IsInFile(string word) => System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder, "history.db"))).Contains(word, StringComparison.Ordinal);
            var first = await store.OpenAsync("mira", Ct);
            await store.AddMessageAsync(first.Id, 0, new ChatMessage(ChatRole.User, "I said heliotrope."), Ct);
            Assert.True(IsInFile("heliotrope"));
            await store.DeleteFromAsync(first.Id, 0, Ct);
            Assert.False(IsInFile("heliotrope"));

            await store.AddMessageAsync(first.Id, 0, new ChatMessage(ChatRole.User, "I said marigold."), Ct);
            var gone = await store.OpenAsync("gone", Ct);
            await store.AddMessageAsync(gone.Id, 0, new ChatMessage(ChatRole.User, "I said edelweiss."), Ct);
            await store.ChangeMemoryAsync("mira", null, "{{user}} likes flowers.", Ct);
            Assert.Equal(2, await store.CountConversationsAsync(Ct));

            await store.DeleteAllAsync(Ct);

            Assert.Equal((0, false, false), (await store.CountConversationsAsync(Ct), IsInFile("marigold"), IsInFile("edelweiss")));
            Assert.Single(await store.LoadMemoryAsync("mira", Ct));
            Assert.Empty((await store.OpenAsync("mira", Ct)).Messages);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class Parrot : ILlmEngine
    {
        public Task LoadAsync(LlmOptions options, CancellationToken ct) => Task.CompletedTask;

        public async IAsyncEnumerable<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            yield return "Echo: ";
            yield return messages[^1].Text;
        }

        public Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct) => Task.FromResult("{}");

        public Task<int> CountTokensAsync(string text, CancellationToken ct) => Task.FromResult(1);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
