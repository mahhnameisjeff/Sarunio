using System.Text;

namespace Sarunio.Core.Tests;

/// <summary>A temporary folder that can hold small model files with made-up contents.</summary>
internal sealed class TestModelFiles : IDisposable
{
    public string Folder { get; } = Directory.CreateTempSubdirectory("sarunio-tests-").FullName;

    public void Dispose() => Directory.Delete(Folder, recursive: true);

    public string PathOf(string name) => Path.Combine(Folder, name);

    public string Write(string name, byte[] content)
    {
        File.WriteAllBytes(PathOf(name), content);
        return PathOf(name);
    }

    /// <returns>The content of a zip with one file in it.</returns>
    public byte[] WriteZip(string name, string text)
    {
        using var stream = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }

        return stream.ToArray();
    }

    /// <summary>Writes a GGUF v3 file. Values may be uint, string, bool, float, or a list of these or of int.</summary>
    public string WriteGguf(string name, IReadOnlyDictionary<string, object> values, params (string Name, long[] Dimensions, int Bytes)[] tensors)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x46554747u);
        writer.Write(3u);
        writer.Write((long)tensors.Length);
        writer.Write((long)values.Count);
        foreach (var (key, value) in values)
        {
            WriteString(writer, key);
            WriteValue(writer, value);
        }

        long offset = 0;
        foreach (var tensor in tensors)
        {
            WriteString(writer, tensor.Name);
            writer.Write((uint)tensor.Dimensions.Length);
            Array.ForEach(tensor.Dimensions, writer.Write);
            writer.Write(0u);
            writer.Write(offset);
            offset += Align(tensor.Bytes);
        }

        writer.Flush();
        writer.Write(new byte[Align(stream.Length) - stream.Length + offset]);
        writer.Flush();
        return Write(name, stream.ToArray());
    }

    /// <summary>A minimal chat model: one 64-byte tensor per layer.</summary>
    /// <param name="words">Words it says it knows, which is how it pretends to have many parameters.</param>
    public string WriteChatModel(string name, string architecture = "llama", int layers = 4, Dictionary<string, object>? extra = null, bool tied = false, long words = 1000)
    {
        var values = new Dictionary<string, object>
        {
            ["general.architecture"] = architecture,
            ["general.file_type"] = 15u,
            [$"{architecture}.block_count"] = (uint)layers,
            [$"{architecture}.context_length"] = 32768u,
            [$"{architecture}.embedding_length"] = 64u,
            [$"{architecture}.feed_forward_length"] = 256u,
            [$"{architecture}.attention.head_count"] = 8u,
            [$"{architecture}.attention.head_count_kv"] = 2u,
            ["tokenizer.ggml.tokens"] = new[] { "a", "b", "c" },
        };
        foreach (var (key, value) in extra ?? [])
        {
            values[key] = value;
        }

        List<(string, long[], int)> tensors = [("token_embd.weight", [64, words], 320), ("output_norm.weight", [64], 32)];
        if (!tied)
        {
            tensors.Add(("output.weight", [64, 1000], 640));
        }

        tensors.AddRange(Enumerable.Range(0, layers).Select(i => ($"blk.{i}.attn_k.weight", new long[] { 64, 16 }, 64)));
        return WriteGguf(name, values, [.. tensors]);
    }

    /// <summary>A chat model the real engine loads. It knows single bytes and these words, and all its weights are zero.</summary>
    public string WriteLoadableChatModel(string name, string[] words, string? template)
    {
        const int width = 32;
        string[] tokens = ["<unk>", "<s>", "</s>", .. Enumerable.Range(0, 256).Select(i => $"<0x{i:X2}>"), .. words];
        var values = new Dictionary<string, object>
        {
            ["general.architecture"] = "llama",
            ["llama.block_count"] = 1u,
            ["llama.context_length"] = 512u,
            ["llama.embedding_length"] = (uint)width,
            ["llama.feed_forward_length"] = (uint)width,
            ["llama.attention.head_count"] = 2u,
            ["llama.attention.layer_norm_rms_epsilon"] = 1e-5f,
            ["tokenizer.ggml.model"] = "llama",
            ["tokenizer.ggml.tokens"] = tokens,
            ["tokenizer.ggml.token_type"] = tokens.Select((_, i) => i == 0 ? 2 : i is 1 or 2 or > 258 ? 3 : 6).ToArray(),
            ["tokenizer.ggml.scores"] = new float[tokens.Length],
            ["tokenizer.ggml.bos_token_id"] = 1u,
            ["tokenizer.ggml.eos_token_id"] = 2u,
        };
        if (template is not null)
        {
            values["tokenizer.chat_template"] = template;
        }

        (string, long[], int) Tensor(string part, params long[] size) => (part, size, (int)size.Aggregate(4L, (bytes, length) => bytes * length));
        string[] square = ["attn_q", "attn_k", "attn_v", "attn_output", "ffn_gate", "ffn_down", "ffn_up"];
        return WriteGguf(name, values,
        [
            Tensor("token_embd.weight", width, tokens.Length), Tensor("output_norm.weight", width), Tensor("output.weight", width, tokens.Length),
            Tensor("blk.0.attn_norm.weight", width), Tensor("blk.0.ffn_norm.weight", width), .. square.Select(s => Tensor($"blk.0.{s}.weight", width, width)),
        ]);
    }

    public string WriteWhisper(string name, int vocabulary = 51865, int state = 768, int audioLayers = 12, int textLayers = 12, int mels = 80, int fileType = 1009)
    {
        int[] header = [vocabulary, 1500, state, state / 64, audioLayers, 448, state, state / 64, textLayers, mels, fileType];
        return Write(name, [.. BitConverter.GetBytes(0x67676D6Cu), .. header.SelectMany(BitConverter.GetBytes), .. new byte[64]]);
    }

    public string WriteSafetensors(string name, string json, int dataBytes)
    {
        var header = Encoding.UTF8.GetBytes(json);
        return Write(name, [.. BitConverter.GetBytes((long)header.Length), .. header, .. new byte[dataBytes]]);
    }

    /// <summary>The parts of an ONNX file that name its inputs, after some content that has to be skipped.</summary>
    public string WriteOnnx(string name, params string[] inputs)
    {
        static byte[] Field(int number, byte[] content) => [(byte)((number << 3) | 2), (byte)(0x80 | (content.Length & 0x7F)), (byte)(content.Length >> 7), .. content];
        byte[] graph = [.. Field(5, new byte[300]), .. inputs.SelectMany(i => Field(11, Field(1, Encoding.UTF8.GetBytes(i))))];
        return Write(name, [0x08, 0x08, .. Field(2, "test"u8.ToArray()), .. Field(7, graph)]);
    }

    private static long Align(long value) => (value + 31) / 32 * 32;

    private static void WriteString(BinaryWriter writer, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        writer.Write((long)bytes.Length);
        writer.Write(bytes);
    }

    private static void WriteValue(BinaryWriter writer, object value)
    {
        void Scalar(uint type, Action write)
        {
            writer.Write(type);
            write();
        }

        void List<T>(uint type, T[] items, Action<T> write)
        {
            writer.Write(9u);
            writer.Write(type);
            writer.Write((long)items.Length);
            Array.ForEach(items, write);
        }

        switch (value)
        {
            case uint number:
                Scalar(4, () => writer.Write(number));
                break;
            case float number:
                Scalar(6, () => writer.Write(number));
                break;
            case bool flag:
                Scalar(7, () => writer.Write(flag));
                break;
            case string text:
                Scalar(8, () => WriteString(writer, text));
                break;
            case int[] numbers:
                List(5, numbers, writer.Write);
                break;
            case float[] numbers:
                List(6, numbers, writer.Write);
                break;
            case uint[] numbers:
                List(4, numbers, writer.Write);
                break;
            case bool[] flags:
                List(7, flags, writer.Write);
                break;
            case byte[] bytes:
                List(0, bytes, writer.Write);
                break;
            case long[] numbers:
                List(11, numbers, writer.Write);
                break;
            case string[] texts:
                List(8, texts, t => WriteString(writer, t));
                break;
            default:
                throw new NotSupportedException(value.GetType().Name);
        }
    }
}
