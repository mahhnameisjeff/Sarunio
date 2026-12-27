using System.Buffers.Binary;
using System.Text;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Models.Files;

/// <param name="Type">ggml tensor type number; see <see cref="GgmlNames"/>.</param>
/// <param name="SizeBytes">Size in the file, including alignment padding.</param>
internal sealed record GgufTensor(string Name, uint Type, IReadOnlyList<long> Dimensions, long SizeBytes);

/// <summary>The header of one GGUF file.</summary>
internal sealed class GgufMetadata(
    IReadOnlyDictionary<string, object> values, IReadOnlyDictionary<string, (long Length, long Position)> arrays, IReadOnlyList<GgufTensor> tensors)
{
    public IReadOnlyList<GgufTensor> Tensors => tensors;

    /// <summary>Those of <see cref="ChatFormat.Words"/> that are in the vocabulary, which is too long to keep.</summary>
    public IReadOnlySet<string> KnownWords { get; init; } = new HashSet<string>();

    public string? GetString(string key) => values.GetValueOrDefault(key) as string;

    /// <summary>Reads a whole number or boolean; null when the key is missing or holds something else.</summary>
    public long? GetInteger(string key) => values.GetValueOrDefault(key) as long?;

    /// <summary>Reads any number.</summary>
    public double? GetNumber(string key) => values.GetValueOrDefault(key) as double? ?? GetInteger(key);

    /// <summary>Reads a list of whole numbers or booleans. Long lists such as vocabularies are not kept.</summary>
    public IReadOnlyList<long>? GetIntegers(string key) => values.GetValueOrDefault(key) as long[];

    /// <summary>Reads a short list of texts. Long lists such as vocabularies are not kept.</summary>
    public IReadOnlyList<string>? GetStrings(string key) => values.GetValueOrDefault(key) as string[];

    public long? GetArrayLength(string key) => arrays.TryGetValue(key, out var array) ? array.Length : null;

    /// <summary>Where the first item of a list is in the file, for lists that are not kept.</summary>
    public long? GetArrayPosition(string key) => arrays.TryGetValue(key, out var array) ? array.Position : null;

    public bool HasKey(string key) => values.ContainsKey(key) || arrays.ContainsKey(key);
}

/// <summary>
/// Reads the header of a GGUF file as specified in ggml's docs/gguf.md. Model files come from the
/// internet, so every length is checked against the file before it is used.
/// </summary>
internal static class GgufMetadataReader
{
    private const int MaxKeptArrayLength = 4096;
    private const int MaxKeptStrings = 64;
    private const int MaxDimensions = 8;
    private const int MaxArrayDepth = 4;

    /// <summary>In bytes. No longer word of a vocabulary matters.</summary>
    private static readonly int LongestWord = ChatFormat.Words.Max(Encoding.UTF8.GetByteCount);

    private enum ValueType : uint
    {
        UInt8, Int8, UInt16, Int16, UInt32, Int32, Float32, Bool, String, Array, UInt64, Int64, Float64,
    }

    /// <exception cref="InvalidDataException">The file is damaged, incomplete or an unsupported version.</exception>
    public static GgufMetadata Read(string path, CancellationToken ct)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1 << 18, FileOptions.SequentialScan);
        return Read(file, ct);
    }

    /// <inheritdoc cref="Read(string, CancellationToken)"/>
    internal static GgufMetadata Read(Stream file, CancellationToken ct)
    {
        try
        {
            return Read(new Cursor(file, ct));
        }
        catch (EndOfStreamException e)
        {
            throw new InvalidDataException("The file ends too early. The download is probably incomplete.", e);
        }
    }

    private static GgufMetadata Read(Cursor cursor)
    {
        if (cursor.ReadUInt32() != 0x46554747)
        {
            throw new InvalidDataException("This is not a GGUF file.");
        }

        var version = cursor.ReadUInt32();
        if (version is not (2 or 3))
        {
            throw new InvalidDataException(BinaryPrimitives.ReverseEndianness(version) is 2 or 3
                ? "This GGUF file was made for big-endian computers. Download the standard version."
                : $"GGUF version {version} is not supported. Download a newer conversion of this model.");
        }

        var tensorCount = cursor.ReadCount(minimumItemBytes: 24);
        var valueCount = cursor.ReadCount(minimumItemBytes: 13);

        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        var arrays = new Dictionary<string, (long Length, long Position)>(StringComparer.Ordinal);
        var knownWords = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0L; i < valueCount; i++)
        {
            var key = cursor.ReadString();
            var type = (ValueType)cursor.ReadUInt32();
            if (type == ValueType.Array)
            {
                // The type and the number of items come first.
                var position = cursor.Position + sizeof(uint) + sizeof(long);
                var (length, kept) = ReadArray(cursor, depth: 1, key == "tokenizer.ggml.tokens" ? knownWords : null);
                arrays[key] = (length, position);
                if (kept is not null)
                {
                    values[key] = kept;
                }
            }
            else
            {
                values[key] = ReadScalar(cursor, type);
            }
        }

        return new GgufMetadata(values, arrays, ReadTensors(cursor, tensorCount, values)) { KnownWords = knownWords };
    }

    private static List<GgufTensor> ReadTensors(Cursor cursor, long count, Dictionary<string, object> values)
    {
        var headers = new List<(string Name, uint Type, long[] Dimensions, long Offset)>();
        for (var i = 0L; i < count; i++)
        {
            var name = cursor.ReadString();
            var dimensionCount = cursor.ReadUInt32();
            if (dimensionCount > MaxDimensions)
            {
                throw Damaged();
            }

            var dimensions = new long[dimensionCount];
            for (var d = 0; d < dimensions.Length; d++)
            {
                dimensions[d] = cursor.ReadInt64();
            }

            headers.Add((name, cursor.ReadUInt32(), dimensions, cursor.ReadInt64()));
        }

        var alignment = values.GetValueOrDefault("general.alignment") as long? ?? 32;
        if (alignment is <= 0 or > 1 << 20)
        {
            throw Damaged();
        }

        var dataStart = (cursor.Position + alignment - 1) / alignment * alignment;
        var dataLength = cursor.Length - dataStart;

        // The gap to the next tensor gives each size without a table of quantization formats, so files
        // that use formats newer than this app are still measured correctly.
        var offsets = headers.Select(h => h.Offset).Order().ToList();
        if (offsets.Count > 0 && (offsets[0] < 0 || offsets[^1] >= dataLength))
        {
            throw new InvalidDataException("The file is shorter than its contents list. The download is probably incomplete.");
        }

        return [.. headers.Select(h =>
        {
            var next = offsets.BinarySearch(h.Offset) + 1;
            while (next < offsets.Count && offsets[next] == h.Offset)
            {
                next++;
            }

            return new GgufTensor(h.Name, h.Type, h.Dimensions, (next < offsets.Count ? offsets[next] : dataLength) - h.Offset);
        })];
    }

    private static object ReadScalar(Cursor cursor, ValueType type) => type switch
    {
        ValueType.UInt8 => (long)cursor.ReadByte(),
        ValueType.Int8 => (long)(sbyte)cursor.ReadByte(),
        ValueType.UInt16 => (long)cursor.ReadUInt16(),
        ValueType.Int16 => (long)(short)cursor.ReadUInt16(),
        ValueType.UInt32 => (long)cursor.ReadUInt32(),
        ValueType.Int32 => (long)(int)cursor.ReadUInt32(),
        ValueType.UInt64 or ValueType.Int64 => cursor.ReadInt64(),
        ValueType.Bool => cursor.ReadByte() != 0 ? 1L : 0L,
        ValueType.Float32 => (double)BitConverter.UInt32BitsToSingle(cursor.ReadUInt32()),
        ValueType.Float64 => BitConverter.Int64BitsToDouble(cursor.ReadInt64()),
        ValueType.String => cursor.ReadString(),
        _ => throw Damaged(),
    };

    /// <summary>Keeps short lists of whole numbers or texts and skips everything else.</summary>
    /// <param name="knownWords">Gets those of <see cref="ChatFormat.Words"/> that are in the list; null when it is no vocabulary.</param>
    private static (long Length, object? Kept) ReadArray(Cursor cursor, int depth, HashSet<string>? knownWords = null)
    {
        var type = (ValueType)cursor.ReadUInt32();
        if (type == ValueType.Array)
        {
            var arrays = cursor.ReadCount(minimumItemBytes: 12);
            for (var i = 0L; i < arrays; i++)
            {
                if (depth >= MaxArrayDepth)
                {
                    throw Damaged();
                }

                ReadArray(cursor, depth + 1);
            }

            return (arrays, null);
        }

        if (type == ValueType.String)
        {
            var strings = cursor.ReadCount(minimumItemBytes: 8);
            if (strings <= MaxKeptStrings)
            {
                var texts = new string[strings];
                for (var i = 0; i < texts.Length; i++)
                {
                    texts[i] = cursor.ReadString();
                }

                knownWords?.UnionWith(texts.Where(ChatFormat.Words.Contains));

                return (strings, texts);
            }

            for (var i = 0L; i < strings; i++)
            {
                if (knownWords is null)
                {
                    cursor.SkipString();
                }
                else if (cursor.ReadShortString(LongestWord) is { } word && ChatFormat.Words.Contains(word))
                {
                    knownWords.Add(word);
                }
            }

            return (strings, null);
        }

        var itemBytes = type switch
        {
            ValueType.UInt8 or ValueType.Int8 or ValueType.Bool => 1,
            ValueType.UInt16 or ValueType.Int16 => 2,
            ValueType.UInt32 or ValueType.Int32 or ValueType.Float32 => 4,
            ValueType.UInt64 or ValueType.Int64 or ValueType.Float64 => 8,
            _ => throw Damaged(),
        };
        var length = cursor.ReadCount(itemBytes);
        if (length > MaxKeptArrayLength || type is ValueType.Float32 or ValueType.Float64)
        {
            cursor.Skip(length * itemBytes);
            return (length, null);
        }

        var kept = new long[length];
        for (var i = 0; i < kept.Length; i++)
        {
            kept[i] = (long)ReadScalar(cursor, type);
        }

        return (length, kept);
    }

    private static InvalidDataException Damaged() => new("The GGUF header is damaged. Download the file again.");

    /// <summary>Little-endian reader that never trusts a length beyond the end of the file.</summary>
    private sealed class Cursor(Stream file, CancellationToken ct)
    {
        private const int MaxTextBytes = 4 << 20;

        private readonly byte[] _buffer = new byte[8];

        public long Length { get; } = file.Length;

        public long Position => file.Position;

        public byte ReadByte() => Fill(1)[0];

        public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Fill(2));

        public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Fill(4));

        public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Fill(8));

        public long ReadCount(int minimumItemBytes)
        {
            ct.ThrowIfCancellationRequested();
            var count = ReadInt64();
            if (count < 0)
            {
                throw Damaged();
            }

            return count <= (Length - Position) / minimumItemBytes ? count : throw new EndOfStreamException();
        }

        public string ReadString()
        {
            // Chat templates are the longest texts, and stay far below this. A damaged length could ask for gigabytes.
            var count = ReadCount(minimumItemBytes: 1);
            var bytes = new byte[count <= MaxTextBytes ? count : throw Damaged()];
            file.ReadExactly(bytes);
            return Encoding.UTF8.GetString(bytes);
        }

        public void SkipString() => Skip(ReadInt64());

        /// <returns>Null for a longer text, which is skipped.</returns>
        public string? ReadShortString(int longest)
        {
            var count = ReadInt64();
            if (count < 0 || count > longest)
            {
                Skip(count);
                return null;
            }

            Span<byte> bytes = stackalloc byte[(int)count];
            file.ReadExactly(bytes);
            return Encoding.UTF8.GetString(bytes);
        }

        public void Skip(long bytes)
        {
            if (bytes < 0)
            {
                throw Damaged();
            }

            if (bytes > Length - Position)
            {
                throw new EndOfStreamException();
            }

            file.Seek(bytes, SeekOrigin.Current);
        }

        private ReadOnlySpan<byte> Fill(int count)
        {
            file.ReadExactly(_buffer, 0, count);
            return _buffer.AsSpan(0, count);
        }
    }
}
