using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;

namespace Sarunio.Core.Tests;

public sealed class ModelFileInspectorTests : IDisposable
{
    private readonly TestModelFiles _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private static Task<ModelFileInfo> Inspect(string path) => ModelFileInspector.InspectAsync(path, Ct);

    [Fact]
    public async Task ChatModel_ReportsWhatDecidesItsMemoryUse()
    {
        var info = await Inspect(_files.WriteChatModel("any-name.bin"));

        Assert.Equal((ModelRole.Chat, "llama", "Q4_K_M", ModelFileFormat.Gguf), (info.Role, info.Family, info.Quantization, info.Format));
        var chat = info.Chat!;
        Assert.Equal((320L, 672L), (chat.InputBytes, chat.OutputBytes));
        Assert.Equal((64, 256, 8, 32768), (chat.EmbeddingLength, chat.FeedForwardLength, chat.HeadCount, chat.MaxContext));

        // 2 key/value heads x (8 key + 8 value) numbers, from embedding 64 / 8 heads.
        Assert.Equal(Enumerable.Repeat(new ChatModelLayer(64, 32), 4), chat.Layers);
    }

    [Fact]
    public async Task ChatModel_CountsSharedEmbeddingsAsOutputToo()
    {
        var chat = (await Inspect(_files.WriteChatModel("tied.gguf", tied: true))).Chat!;

        Assert.Equal((320L, 32L + 320L), (chat.InputBytes, chat.OutputBytes));
    }

    /// <summary>What templates of well-known kinds write where the answer begins.</summary>
    [Theory]
    [InlineData("{% if add_generation_prompt %}<|im_start|>assistant{% endif %}", "Plain 7B Instruct", ThinkingHabit.None)]
    [InlineData("{% if add_generation_prompt %}<|im_start|>assistant\n<think>\n{% endif %}", "Some 8B", ThinkingHabit.Always)]
    [InlineData("{% if add_generation_prompt %}assistant{% if enable_thinking is defined and enable_thinking is false %}<think>\n\n</think>{% endif %}{% endif %}", "Some 8B", ThinkingHabit.Optional)]
    [InlineData("{% if add_generation_prompt %}assistant{% if enable_thinking %}<think>{% endif %}{% endif %}", "Some 8B", ThinkingHabit.Optional)]
    [InlineData("{% if add_generation_prompt %}{% if not enable_thinking %}<|channel>thought\n<channel|>{% endif %}{% endif %}", "Some 12B", ThinkingHabit.Optional)]
    [InlineData("{% if add_generation_prompt %}assistant{% if thinking_budget == 0 %}{{ think_end_token }}{% endif %}{% endif %}", "Some 36B", ThinkingHabit.Optional)]
    [InlineData("{{ open_tag('think' if thinking else 'response') }}{# add_generation_prompt #}", "Some", ThinkingHabit.Optional)]
    [InlineData("Reasoning: {{ reasoning_effort }}{% if add_generation_prompt %}<|start|>assistant{% endif %}", "Some 20B", ThinkingHabit.Always)]
    [InlineData("{% set levels = {'none': 0, 'high': 1} %}{{ reasoning_effort }}{% if add_generation_prompt %}assistant{% endif %}", "Some 24B", ThinkingHabit.Optional)]
    [InlineData("{# Never writes <think> itself. #}{% if add_generation_prompt %}assistant{% endif %}", "Some 1.2B", ThinkingHabit.None)]
    [InlineData("{{ content.split('</think>')[-1] }}{% if add_generation_prompt %}assistant{% endif %}", "Some 1.2B Instruct", ThinkingHabit.None)]
    [InlineData("{{ content.split('</think>')[-1] }}{% if add_generation_prompt %}assistant{% endif %}", "Some 1.2B Thinking", ThinkingHabit.Always)]
    [InlineData("{% for m in messages %}[THINK]{{ m.thinking }}[/THINK]{% endfor %}", "Some 14B Reasoning", ThinkingHabit.Always)]
    [InlineData("{% for m in messages %}{{ m }}{% endfor %}assistant{% if not enable_thinking %}<|START_THINKING|><|END_THINKING|>{% endif %}", "Some 7B", ThinkingHabit.Optional)]
    [InlineData(null, "Some 14B Reasoning", ThinkingHabit.Always)]
    [InlineData(null, "Some 7B", ThinkingHabit.None)]
    public async Task ChatModel_SaysWhetherItThinksFirst(string? template, string name, ThinkingHabit expected)
    {
        var extra = new Dictionary<string, object> { ["general.name"] = name };
        if (template is not null)
        {
            extra["tokenizer.chat_template"] = template;
        }

        var chat = (await Inspect(_files.WriteChatModel("thinks.gguf", extra: extra))).Chat!;

        Assert.Equal(expected, chat.Thinking);
        Assert.Equal(expected == ThinkingHabit.Always ? ModelSettings.ShortThoughts : 0, new ModelSettings().ThinkingTokensFor(chat));
        Assert.Equal((0, 50, 0), (new ModelSettings { ThinkingTokens = 0 }.ThinkingTokensFor(chat), new ModelSettings { ThinkingTokens = 50 }.ThinkingTokensFor(chat), new ModelSettings().ThinkingTokensFor(null)));
    }

    [Fact]
    public async Task ChatModel_KnowsItsExperts_AndHowManyParametersItHas()
    {
        var plain = (await Inspect(_files.WriteChatModel("plain.gguf"))).Chat!;
        var values = new Dictionary<string, object>
        {
            ["general.architecture"] = "llama", ["llama.block_count"] = 2u, ["llama.embedding_length"] = 64u, ["llama.attention.head_count"] = 8u,
        };
        var experts = (await Inspect(_files.WriteGguf("experts.gguf", values, ("token_embd.weight", [64, 1000], 320), ("per_layer_token_embd.weight", [512, 1000], 320),
            ("blk.0.attn_k.weight", [64, 16], 64), ("blk.0.ffn_gate.weight", [64, 16], 64),
            ("blk.1.attn_k.weight", [64, 16], 64), ("blk.1.ffn_gate_inp.weight", [64, 8], 32), ("blk.1.ffn_gate_exps.weight", [64, 16, 8], 96),
            ("blk.1.ffn_up_exps.weight", [64, 16, 8], 96), ("blk.1.ffn_down_exps.weight", [16, 64, 8], 128), ("blk.1.ffn_up_shexp.weight", [64, 16], 32)))).Chat!;

        Assert.Equal((false, 0L, 64_000L + 64 + 64_000 + (4 * 1024)), (plain.HasExperts, plain.LargestExpertBytes, plain.ParameterCount));
        Assert.Equal((true, 128L, 64_000L + (4 * 1024) + 512 + (3 * 8192)), (experts.HasExperts, experts.LargestExpertBytes, experts.ParameterCount));
        Assert.Equal([(128L, 0L), (448L, 320L)], experts.Layers.Select(l => (l.WeightBytes, l.ExpertBytes)));
    }

    [Fact]
    public async Task ChatModel_UsesStatedHeadSizes_PerLayer()
    {
        var chat = (await Inspect(_files.WriteChatModel("heads.gguf", extra: new()
        {
            ["llama.attention.head_count_kv"] = new uint[] { 1, 2, 4, 0 },
            ["llama.attention.key_length"] = 10u,
            ["llama.attention.value_length"] = 20u,
        }))).Chat!;

        Assert.Equal([30L, 60L, 120L, 0L], chat.Layers.Select(l => l.CacheElementsPerToken));
    }

    [Fact]
    public async Task HybridModel_HasCacheOnlyInAttentionLayers()
    {
        var chat = (await Inspect(_files.WriteChatModel("hybrid.gguf", "qwen35", layers: 8, extra: new()
        {
            ["qwen35.full_attention_interval"] = 4u,
            ["qwen35.ssm.conv_kernel"] = 4u,
            ["qwen35.ssm.state_size"] = 128u,
            ["qwen35.ssm.group_count"] = 16u,
            ["qwen35.ssm.inner_size"] = 4096u,
        }))).Chat!;

        // ((4 - 1) x (4096 + 2 x 16 x 128) + 128 x 4096) x 4 bytes, as llama.cpp's n_embd_r and n_embd_s.
        const long state = 2_195_456;
        Assert.Equal([0L, 0, 0, 32, 0, 0, 0, 32], chat.Layers.Select(l => l.CacheElementsPerToken));
        Assert.Equal([state, state, state, 0, state, state, state, 0], chat.Layers.Select(l => l.RecurrentStateBytes));
    }

    [Theory]
    [InlineData("gemma3", null, new[] { true, true, true, true, true, false, true })]
    [InlineData("gemma3", 2, new[] { true, false, true, false, true, false, true })]
    [InlineData("smallthinker", null, new[] { false, true, true, true, false, true, true })]
    [InlineData("llama", null, new[] { false, false, false, false, false, false, false })]
    public async Task SlidingWindow_FollowsFileThenKnownDefaults(string architecture, int? period, bool[] expected)
    {
        var extra = new Dictionary<string, object> { [$"{architecture}.attention.sliding_window"] = 1024u };
        if (period is { } stated)
        {
            extra[$"{architecture}.attention.sliding_window_pattern"] = (uint)stated;
        }

        var chat = (await Inspect(_files.WriteChatModel("swa.gguf", architecture, layers: 7, extra: extra))).Chat!;

        Assert.Equal(expected, chat.Layers.Select(l => l.SlidingWindow == 1024));
    }

    [Fact]
    public async Task SlidingWindow_AcceptsListPerLayer_AndSharedCaches()
    {
        var chat = (await Inspect(_files.WriteChatModel("gemma4.gguf", "gemma4", extra: new()
        {
            ["gemma4.attention.sliding_window"] = 512u,
            ["gemma4.attention.sliding_window_pattern"] = new[] { true, false, true, true },
            ["gemma4.attention.shared_kv_layers"] = 1u,
        }))).Chat!;

        Assert.Equal([512, null, 512, 512], chat.Layers.Select(l => l.SlidingWindow));
        Assert.Equal([32L, 32, 32, 0], chat.Layers.Select(l => l.CacheElementsPerToken));
    }

    [Fact]
    public async Task SplitModel_AddsUpAllParts()
    {
        Dictionary<string, object> Part(uint number) => new() { ["split.count"] = 2u, ["split.no"] = number };
        var first = _files.WriteChatModel("big-00001-of-00002.gguf", layers: 1, extra: new(Part(0)) { ["llama.block_count"] = 2u });

        var missing = await Assert.ThrowsAsync<InvalidDataException>(() => Inspect(first));
        Assert.Contains("big-00002-of-00002.gguf", missing.Message);

        var second = _files.WriteGguf("big-00002-of-00002.gguf", Part(1), ("blk.1.attn_k.weight", [64, 16], 96));
        var info = await Inspect(first);

        Assert.Equal([64L, 96L], info.Chat!.Layers.Select(l => l.WeightBytes));
        Assert.Equal(new FileInfo(first).Length + new FileInfo(second).Length, info.SizeBytes);
        Assert.Contains("first part", (await Inspect(second)).Problem);
    }

    [Theory]
    [InlineData("general.type", "adapter", "LoRA")]
    [InlineData("general.type", "mmproj", "vision add-on")]
    [InlineData("general.architecture", "qwen3-tts-tokenizer", "helper file")]
    public async Task FilesThatAreNotAModel_SayWhy(string key, object value, string expected)
    {
        var info = await Inspect(_files.WriteChatModel("other.gguf", extra: new() { [key] = value }));

        Assert.Contains(expected, info.Problem);
        Assert.Null(info.Role);
    }

    /// <summary>Older files do not say how they make one vector of a text, and some can only read short ones.</summary>
    [Theory]
    [InlineData("bert", 1u, 512u, 512, true)]
    [InlineData("bert", null, 512u, 512, false)]
    [InlineData("nomic-bert", 0u, 2048u, 2048, false)]
    [InlineData("gemma-embedding2", 1u, 262144u, 2048, true)]
    [InlineData("lfm2", 2u, null, 512, true)]
    public async Task EmbeddingModels_SayHowMuchTheyRead_AndHowTheySumUp(string architecture, uint? pooling, uint? context, int expected, bool hasPooling)
    {
        var values = new Dictionary<string, object> { ["general.architecture"] = architecture, ["general.name"] = "Multilingual E5 Small" };
        if (pooling is { } kind)
        {
            values[$"{architecture}.pooling_type"] = kind;
        }

        if (context is { } length)
        {
            values[$"{architecture}.context_length"] = length;
        }

        var info = await Inspect(_files.WriteGguf("search.gguf", values, ("token_embd.weight", [64, 1000], 320)));

        Assert.Equal((ModelRole.Embedding, null), (info.Role, info.Problem));
        Assert.Equal((expected, hasPooling, "passage: "), (info.Embedding!.ContextSize, info.Embedding.HasPooling, info.Embedding.Words.Memory));
    }

    [Fact]
    public async Task ModelThatOnlySortsResults_IsNotForRemembering()
    {
        var info = await Inspect(_files.WriteGguf("reranker.gguf", new Dictionary<string, object> { ["general.architecture"] = "bert", ["bert.pooling_type"] = 4u }, ("token_embd.weight", [64, 1000], 320)));

        Assert.Contains("puts search results in order", info.Problem);
    }

    [Fact]
    public async Task EmbeddingModels_AreRecognised()
    {
        var info = await Inspect(_files.WriteChatModel("embedding.gguf", "qwen3", extra: new() { ["qwen3.pooling_type"] = 3u }));

        Assert.Equal((ModelRole.Embedding, null, "qwen3"), (info.Role, info.Problem, info.Family));
        Assert.Null(info.Chat);
    }

    [Theory]
    [InlineData("kokoro")]
    [InlineData("qwen3-tts")]
    public async Task VoiceModels_AreRecognised(string architecture)
    {
        var path = _files.WriteGguf("voice.gguf", new Dictionary<string, object> { ["general.architecture"] = architecture }, ("talker.blk.0.x", [4], 16));

        Assert.Equal(ModelRole.Tts, (await Inspect(path)).Role);
    }

    [Fact]
    public async Task ImageModelWithoutAnyMetadata_IsRecognisedByTensorNames()
    {
        var path = _files.WriteGguf("image.gguf", new Dictionary<string, object>(),
            ("conditioner.embedders.1.model.ln_final.weight", [4], 16),
            ("model.diffusion_model.input_blocks.0.0.weight", [4], 16),
            ("first_stage_model.decoder.conv_in.weight", [4], 16));

        var info = await Inspect(path);

        Assert.Equal(ModelRole.Image, info.Role);
        Assert.Equal(new ImageModelShape(ImageModelFamily.StableDiffusionXl, HasTextEncoder: true, HasVae: true), info.Image);
    }

    [Theory]
    [InlineData("model.diffusion_model.double_blocks.0.img_attn.qkv.weight", ImageModelFamily.Flux)]
    [InlineData("model.diffusion_model.joint_blocks.0.x_block.attn.proj.weight", ImageModelFamily.StableDiffusion3)]
    [InlineData("model.diffusion_model.noise_refiner.0.attention.qkv.weight", ImageModelFamily.ZImage)]
    [InlineData("model.diffusion_model.input_blocks.0.0.weight", ImageModelFamily.StableDiffusion1)]
    public async Task Safetensors_AreRecognisedByTensorNames(string tensor, ImageModelFamily family)
    {
        var json = "{\"__metadata__\":{\"format\":\"pt\"},\"" + tensor + "\":{\"dtype\":\"F16\",\"shape\":[8],\"data_offsets\":[0,16]}}";

        var info = await Inspect(_files.WriteSafetensors("image.safetensors", json, 16));

        Assert.Equal((ModelRole.Image, "F16", ModelFileFormat.Safetensors), (info.Role, info.Quantization, info.Format));
        Assert.Equal((family, false, false), (info.Image!.Family, info.Image.HasTextEncoder, info.Image.HasVae));
    }

    [Fact]
    public async Task SafetensorsLora_IsNotAModel()
    {
        var path = _files.WriteSafetensors("lora.safetensors",
            """{"lora_unet_input_blocks_1.lora_up.weight":{"dtype":"F16","shape":[8],"data_offsets":[0,16]}}""", 16);

        Assert.Contains("LoRA", (await Inspect(path)).Problem);
    }

    [Theory]
    [InlineData(51865, 12, 12, 80, 1009, "whisper small", "Q5_1", false)]
    [InlineData(51864, 24, 24, 80, 1008, "whisper medium, English only", "Q5_0", true)]
    [InlineData(51866, 32, 32, 128, 1, "whisper large-v3", "F16", false)]
    [InlineData(51866, 32, 4, 128, 2008, "whisper large-v3-turbo", "Q5_0", false)]
    public async Task Whisper_IsReadFromItsHeader(
        int vocabulary, int audioLayers, int textLayers, int mels, int fileType, string family, string quantization, bool english)
    {
        var info = await Inspect(_files.WriteWhisper("stt.bin", vocabulary, 768, audioLayers, textLayers, mels, fileType));

        Assert.Equal((ModelRole.Stt, family, quantization), (info.Role, info.Family, info.Quantization));
        Assert.Equal(new WhisperModelShape(1500, 768, audioLayers, 448, textLayers, english), info.Whisper);
    }

    [Fact]
    public async Task UnknownFiles_HaveNoRole()
    {
        Assert.Equal(ModelFileFormat.Unknown, (await Inspect(_files.Write("notes.txt", new byte[100]))).Format);
        Assert.Equal(ModelFileFormat.Unknown, (await Inspect(_files.WriteWhisper("vad.bin", vocabulary: 10))).Format);
        var onnx = await Inspect(_files.Write("voice.onnx", new byte[100]));
        Assert.Equal((ModelFileFormat.Onnx, null), (onnx.Format, onnx.Role));
    }

    [Fact]
    public async Task TruncatedFiles_AreReported_NeverACrash()
    {
        var whole = await File.ReadAllBytesAsync(_files.WriteChatModel("whole.gguf"), Ct);

        // Cuts inside the final 64-byte tensor cannot be noticed: the header does not give its size.
        for (var length = 0; length <= whole.Length - 64; length += 7)
        {
            var path = _files.Write("cut.gguf", whole[..length]);
            await Assert.ThrowsAsync<InvalidDataException>(() => Inspect(path));
        }
    }

    [Fact]
    public async Task RandomlyDamagedHeaders_NeverCrash()
    {
        var whole = await File.ReadAllBytesAsync(_files.WriteChatModel("whole.gguf"), Ct);
        var random = new Random(1);
        for (var attempt = 0; attempt < 20_000; attempt++)
        {
            var damaged = (byte[])whole.Clone();
            for (var i = 0; i < 4; i++)
            {
                damaged[random.Next(4, damaged.Length)] = (byte)random.Next(256);
            }

            try
            {
                var metadata = GgufMetadataReader.Read(new MemoryStream(damaged), Ct);
                GgufModelReader.Describe("damaged.gguf", damaged.Length, metadata, metadata.Tensors);
            }
            catch (InvalidDataException)
            {
                // The expected way to refuse a damaged file.
            }
        }
    }

    [Fact]
    public async Task SafetensorsWithMissingData_IsIncomplete()
    {
        var path = _files.WriteSafetensors("cut.safetensors", """{"a":{"dtype":"F16","shape":[8],"data_offsets":[0,16]}}""", 8);

        Assert.Contains("incomplete", (await Assert.ThrowsAsync<InvalidDataException>(() => Inspect(path))).Message);
    }
}
