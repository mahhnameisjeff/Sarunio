using System.Net.Http.Json;
using System.Text.Json;
using Sarunio.Backends.LlamaServer;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;

namespace Sarunio.Core.Tests;

public sealed class ChatFormatTests : IDisposable
{
    private const string Broken = "{% for message in messages %}{{ message['content'] ";

    private readonly TestModelFiles _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    /// <param name="words">Beside many others, because a real vocabulary is too long to be kept.</param>
    private async Task<ChatModelShape> Inspect(string name, string[] words, string? template = null, int others = 100)
    {
        var extra = new Dictionary<string, object> { ["tokenizer.ggml.tokens"] = Enumerable.Range(0, others).Select(i => $"a rather long word of a vocabulary {i}").Concat(words).ToArray() };
        if (template is not null)
        {
            extra["tokenizer.chat_template"] = template;
        }

        return (await ModelFileInspector.InspectAsync(_files.WriteChatModel(name + ".gguf", extra: extra), Ct)).Chat!;
    }

    [Theory]
    [InlineData("any", "<|im_start|> <|im_end|>", "ChatML")]
    [InlineData("any", "<|im_end|>", "Alpaca")]
    [InlineData("any", "<|start_header_id|> <|end_header_id|> <|eot_id|>", "Llama 3")]
    [InlineData("any", "<start_of_turn> <end_of_turn>", "Gemma")]
    [InlineData("any", "<|turn> <turn|>", "Gemma 4")]
    [InlineData("any", "<|user|> <|assistant|> <|end|>", "Phi")]
    [InlineData("Wizard-Vicuna-13B", "[INST] [/INST]", "Mistral")]
    [InlineData("Wizard-Vicuna-13B", "", "Vicuna")]
    [InlineData("llama-2-13b-chat.Q4_K_M", "", "Llama 2")]
    [InlineData("Mistral-7B-Instruct-v0.1", "", "Mistral")]
    [InlineData("TieFighter-Holodeck-Mythomax-20B", "", "Alpaca")]
    public async Task WithoutATemplate_TheVocabularyDecides_AndThenTheName(string name, string words, string expected)
    {
        foreach (var others in new[] { 0, 100 })
        {
            var chat = await Inspect(name, words.Split(' '), others: others);

            Assert.Equal((false, expected), (chat.HasTemplate, chat.Format!.Name));
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("  ", false)]
    [InlineData("{{ messages }}", true)]
    public async Task AnEmptyTemplate_IsNone(string? template, bool expected) => Assert.Equal(expected, (await Inspect("any", [], template)).HasTemplate);

    [Fact]
    public void TheEngine_GetsAFormat_OnlyWhenTheFileAndTheUserSayNothing()
    {
        var format = ChatFormat.Find(new HashSet<string>());
        List<string> Arguments(bool needs, string? own) =>
            [.. ServerCommand.BuildArguments(new("a.gguf", new() { EngineArguments = own }, 4096, 0, null) { Format = format, NeedsFormat = needs }, null, 1)];

        var arguments = Arguments(needs: true, own: null);
        Assert.Equal(format.Template, arguments[arguments.IndexOf("--chat-template") + 1]);
        Assert.DoesNotContain("--chat-template", Arguments(needs: false, own: null));
        Assert.Equal("chatml", Assert.Single(Arguments(needs: true, own: "--chat-template chatml").SkipWhile(a => a != "--chat-template").Skip(1).Take(1)));
        Assert.DoesNotContain("--chat-template", Arguments(needs: true, own: "--chat-template-file D:/a.jinja"));
        Assert.DoesNotContain("--chat-template", Arguments(needs: true, own: "--no_jinja"));
    }

    [Theory]
    [InlineData("0.00.128.486 E srv          init: init: chat template parsing error: parser: Parser Error", true)]
    [InlineData("error: unknown model architecture: 'new'", false)]
    public void ABrokenTemplate_IsSeenInTheLog(string line, bool expected) => Assert.Equal(expected, LlamaServerEngine.IsTemplateBroken(["starting", line]));

    /// <summary>Every format in the real engine, on the processor, with a model that knows only letters.</summary>
    [Theory]
    [Trait("Category", "Gpu")]
    [InlineData("any", "", "S\n\n### Instruction:\nU1\n\n### Response:\nA1</s>\n\n### Instruction:\nU2\n\n### Response:\n")]
    [InlineData("vicuna", "", "S\n\nUSER: U1\nASSISTANT: A1</s>\nUSER: U2\nASSISTANT:")]
    [InlineData("llama-2-7b-chat", "", "[INST] <<SYS>>\nS\n<</SYS>>\n\nU1 [/INST] A1 </s>[INST] U2 [/INST]")]
    [InlineData("any", "[INST] [/INST]", "[INST] S\n\nU1 [/INST] A1</s>[INST] U2 [/INST]")]
    [InlineData("any", "<start_of_turn> <end_of_turn>", "<start_of_turn>user\nS\n\nU1<end_of_turn>\n<start_of_turn>model\nA1<end_of_turn>\n<start_of_turn>user\nU2<end_of_turn>\n<start_of_turn>model\n")]
    [InlineData("any", "<|turn> <turn|>", "<|turn>system\nS<turn|>\n<|turn>user\nU1<turn|>\n<|turn>model\nA1<turn|>\n<|turn>user\nU2<turn|>\n<|turn>model\n")]
    [InlineData("any", "<|start_header_id|> <|end_header_id|> <|eot_id|>", "<|start_header_id|>system<|end_header_id|>\n\nS<|eot_id|><|start_header_id|>user<|end_header_id|>\n\nU1<|eot_id|><|start_header_id|>assistant<|end_header_id|>\n\nA1<|eot_id|><|start_header_id|>user<|end_header_id|>\n\nU2<|eot_id|><|start_header_id|>assistant<|end_header_id|>\n\n")]
    [InlineData("any", "<|START_OF_TURN_TOKEN|> <|END_OF_TURN_TOKEN|> <|USER_TOKEN|>", "<|START_OF_TURN_TOKEN|><|SYSTEM_TOKEN|>S<|END_OF_TURN_TOKEN|><|START_OF_TURN_TOKEN|><|USER_TOKEN|>U1<|END_OF_TURN_TOKEN|><|START_OF_TURN_TOKEN|><|CHATBOT_TOKEN|>A1<|END_OF_TURN_TOKEN|><|START_OF_TURN_TOKEN|><|USER_TOKEN|>U2<|END_OF_TURN_TOKEN|><|START_OF_TURN_TOKEN|><|CHATBOT_TOKEN|>")]
    [InlineData("any", "<|im_start|> <|im_end|>", "<|im_start|>system\nS<|im_end|>\n<|im_start|>user\nU1<|im_end|>\n<|im_start|>assistant\nA1<|im_end|>\n<|im_start|>user\nU2<|im_end|>\n<|im_start|>assistant\n")]
    [InlineData("any", "<|user|> <|assistant|> <|end|>", "<|system|>\nS<|end|>\n<|user|>\nU1<|end|>\n<|assistant|>\nA1<|end|>\n<|user|>\nU2<|end|>\n<|assistant|>\n")]
    public async Task RealServer_WritesTheConversationInTheFormat(string name, string words, string expected)
    {
        var (path, options) = await PrepareAsync(name, words, template: null);
        await using var server = ServerProcess.Start(path, options, device: null);
        using var client = LlamaServerEngine.CreateClient(server.Address, server.ApiKey, new SocketsHttpHandler { UseProxy = false });
        await LlamaServerEngine.WaitUntilReadyAsync(server, client, Ct);

        using var response = await client.PostAsJsonAsync("apply-template", new
        {
            messages = new[] { new { role = "system", content = "S" }, new { role = "user", content = "U1" }, new { role = "assistant", content = "A1" }, new { role = "user", content = "U2" } },
        }, Ct);

        Assert.Equal(expected, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("prompt").GetString());
    }

    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealServer_LoadsAModelWithABrokenTemplate()
    {
        var (path, options) = await PrepareAsync("any", "", Broken);
        Assert.False(options.NeedsFormat);
        await using var engine = new LlamaServerEngine([Path.GetDirectoryName(Path.GetDirectoryName(path))!], new HashSet<string>());

        await engine.LoadAsync(options, Ct);

        Assert.True(engine.IsAlive);
        await foreach (var _ in engine.StreamReplyAsync([new(ChatRole.User, "Hi")], new() { MaxReplyTokens = 4 }, Ct))
        {
        }
    }

    private async Task<(string ServerPath, LlmOptions Options)> PrepareAsync(string name, string words, string? template)
    {
        var servers = ServerCommand.FindServers(AppFolders.ListTools("llama-server"), null);
        Assert.SkipWhen(servers.Count == 0, "llama-server is not installed.");
        var model = _files.WriteLoadableChatModel(name + ".gguf", words.Split(' ', StringSplitOptions.RemoveEmptyEntries), template);
        var chat = (await ModelFileInspector.InspectAsync(model, Ct)).Chat!;
        return (servers[0], new LlmOptions(model, new(), 512, 0, null) { Format = chat.Format, NeedsFormat = !chat.HasTemplate });
    }
}
