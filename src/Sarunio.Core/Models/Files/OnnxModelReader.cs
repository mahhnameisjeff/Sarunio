using System.Text;

namespace Sarunio.Core.Models.Files;

/// <summary>
/// Reads the names of an ONNX model's inputs, which tell the kinds of voice model apart. An ONNX file is one
/// protobuf message; everything but the names is skipped without being read.
/// </summary>
internal static class OnnxModelReader
{
    // Field numbers from onnx.proto.
    private const int ModelGraph = 7;
    private const int GraphInput = 11;
    private const int ValueName = 1;

    private const int MaxNameBytes = 1024;

    /// <returns>Empty when the file is not a readable ONNX model.</returns>
    public static IReadOnlyList<string> ReadInputNames(string path, CancellationToken ct)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1 << 16);
        var names = new List<string>();
        try
        {
            foreach (var (_, graphEnd) in Fields(file, file.Length, ModelGraph, ct))
            {
                foreach (var (_, inputEnd) in Fields(file, graphEnd, GraphInput, ct))
                {
                    foreach (var (start, end) in Fields(file, inputEnd, ValueName, ct))
                    {
                        if (end - start <= MaxNameBytes)
                        {
                            var name = new byte[end - start];
                            file.ReadExactly(name);
                            names.Add(Encoding.UTF8.GetString(name));
                        }
                    }
                }
            }
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
        {
            return [];
        }

        return names;
    }

    /// <summary>Walks one message and stops at every length-delimited field with the wanted number.</summary>
    private static IEnumerable<(long Start, long End)> Fields(FileStream file, long messageEnd, int wanted, CancellationToken ct)
    {
        while (file.Position < messageEnd)
        {
            ct.ThrowIfCancellationRequested();
            var tag = ReadVarint(file);
            var length = (tag & 7) switch
            {
                0 => SkipVarint(file),
                1 => 8UL,
                2 => ReadVarint(file),
                5 => 4UL,
                _ => throw new InvalidDataException(),
            };
            var start = file.Position;
            if (tag >> 3 == 0 || length > (ulong)(messageEnd - start))
            {
                throw new InvalidDataException();
            }

            var end = start + (long)length;
            if (tag == (((ulong)wanted << 3) | 2))
            {
                yield return (start, end);
            }

            file.Position = end;
        }
    }

    private static ulong SkipVarint(FileStream file)
    {
        ReadVarint(file);
        return 0;
    }

    private static ulong ReadVarint(FileStream file)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            var next = file.ReadByte();
            if (next < 0)
            {
                throw new EndOfStreamException();
            }

            value |= (ulong)(next & 0x7F) << shift;
            if (next < 0x80)
            {
                return value;
            }
        }

        throw new InvalidDataException();
    }
}
