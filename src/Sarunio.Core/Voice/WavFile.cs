using System.Text;
using Sarunio.Core.Privacy;

namespace Sarunio.Core.Voice;

/// <summary>Voice samples on disk, as 16-bit WAV files that any player opens.</summary>
public static class WavFile
{
    /// <inheritdoc cref="PrivateFiles.WriteAsync"/>
    public static Task WriteAsync(string path, SpeechAudio audio, CancellationToken ct = default) => PrivateFiles.WriteAsync(path, ToBytes(audio), ct: ct);

    private static byte[] ToBytes(SpeechAudio audio)
    {
        var data = audio.Samples.Length * 2;
        using var file = new MemoryStream(44 + data);
        using var writer = new BinaryWriter(file);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + data);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(audio.SampleRate);
        writer.Write(audio.SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(data);
        foreach (var sample in audio.Samples)
        {
            writer.Write((short)Math.Round(Math.Clamp(sample, -1f, 1f) * short.MaxValue));
        }

        writer.Flush();
        return file.ToArray();
    }

    /// <summary>Reads what <see cref="WriteAsync"/> wrote: one channel of 16-bit samples.</summary>
    /// <exception cref="InvalidDataException">Another kind of file.</exception>
    public static SpeechAudio Read(string path) => Parse(PrivateFiles.Read(path), path);

    /// <param name="path">For the message.</param>
    /// <inheritdoc cref="Read"/>
    internal static SpeechAudio Parse(byte[] file, string path)
    {
        using var reader = new BinaryReader(new MemoryStream(file));
        if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "RIFF")
        {
            throw new InvalidDataException($"{path} is not a WAV file.");
        }

        reader.ReadBytes(8);
        var (rate, channels, bits) = (0, 0, 0);
        while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
        {
            var id = Encoding.ASCII.GetString(reader.ReadBytes(4));
            var size = reader.ReadInt32();
            if (size < 0 || (id == "fmt " && size < 16))
            {
                throw new InvalidDataException($"{path} is damaged.");
            }

            if (id == "fmt ")
            {
                var format = reader.ReadBytes(size);
                if (format.Length < 16)
                {
                    break;
                }

                (channels, rate, bits) = (BitConverter.ToInt16(format, 2), BitConverter.ToInt32(format, 4), BitConverter.ToInt16(format, 14));
            }
            else if (id == "data")
            {
                if (bits != 16 || channels != 1)
                {
                    throw new InvalidDataException($"{path} is not a voice sample of this app.");
                }

                var bytes = reader.ReadBytes(size);
                var samples = new float[bytes.Length / 2];
                for (var i = 0; i < samples.Length; i++)
                {
                    samples[i] = BitConverter.ToInt16(bytes, i * 2) / (float)short.MaxValue;
                }

                return new SpeechAudio(samples, rate);
            }
            else
            {
                reader.BaseStream.Seek(size + (size & 1), SeekOrigin.Current);
            }
        }

        throw new InvalidDataException($"{path} has no sound.");
    }
}
