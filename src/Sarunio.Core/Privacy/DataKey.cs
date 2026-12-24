using System.Security.Cryptography;
using System.Text;

namespace Sarunio.Core.Privacy;

/// <summary>The files are protected, and the key for them is not there. The message is for the user.</summary>
public sealed class LockedFilesException(string message) : IOException(message)
{
    public LockedFilesException()
        : this("Your files are protected, and this PC cannot open them yet. Start Sarunio and enter your recovery key.")
    {
    }
}

/// <summary>
/// Seals files, so that only whoever has this key can read them or change them unnoticed. Everything comes from the
/// recovery key, which people can write down: with it alone every file can be opened, even when all else is lost.
/// </summary>
public sealed class DataKey
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int IdSize = 8;

    /// <summary>Letters and digits that nobody mistakes for one another.</summary>
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>Of the recovery key: 130 random bits, then two characters that show typing mistakes.</summary>
    private const int RandomLength = 26;
    private const int CheckLength = 2;

    private readonly string _secret;
    private readonly byte[] _key;
    private readonly byte[] _id;

    private DataKey(string secret)
    {
        _secret = secret;
        _key = Derive("files");
        _id = Derive("id")[..IdSize];
    }

    /// <summary>At the start of every sealed file. No picture, sound or text begins like this.</summary>
    private static ReadOnlySpan<byte> Mark => "SARUNIO\u0001"u8;

    /// <summary>How much of a file says whether it is sealed.</summary>
    internal const int MarkSize = 8;

    /// <summary>How much of a file says which key it needs.</summary>
    internal const int HeaderSize = MarkSize + IdSize;

    /// <summary>By how much a sealed file is longer than what is in it.</summary>
    public const int Overhead = HeaderSize + NonceSize + TagSize;

    public static DataKey Create() => new(string.Concat(RandomNumberGenerator.GetBytes(RandomLength).Select(b => Alphabet[b & 31])));

    /// <summary>In groups of four, to be written down.</summary>
    public string RecoveryKey => string.Join('-', (_secret + CheckOf(_secret)).Chunk(4).Select(c => new string(c)));

    /// <summary>Tells this key from others, and gives nothing away about it.</summary>
    public string Id => Convert.ToHexStringLower(_id);

    /// <summary>For the database, which seals its pages itself. As a "raw" key, or SQLite would take 30 ms at every opening to make one from it.</summary>
    internal string DatabaseKey => "raw:" + Convert.ToHexStringLower(Derive("database"));

    /// <param name="text">A recovery key as people type it: in any case, with or without the dashes.</param>
    /// <returns>Null when there is a typing mistake.</returns>
    public static DataKey? FromRecoveryKey(string text)
    {
        var typed = new StringBuilder();
        foreach (var c in text.ToUpperInvariant().Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '–' or '—')))
        {
            typed.Append(c switch { 'O' => '0', 'I' or 'L' => '1', _ => c });
        }

        var all = typed.ToString();
        return all.Length == RandomLength + CheckLength && all.All(Alphabet.Contains) && all[RandomLength..] == CheckOf(all[..RandomLength])
            ? new DataKey(all[..RandomLength])
            : null;
    }

    public static bool IsSealed(ReadOnlySpan<byte> content) => content.StartsWith(Mark);

    /// <returns><see cref="Id"/> of the key that something was sealed with; null when it is not sealed.</returns>
    internal static string? IdOf(ReadOnlySpan<byte> content) =>
        IsSealed(content) && content.Length >= HeaderSize ? Convert.ToHexStringLower(content[MarkSize..HeaderSize]) : null;

    public byte[] Seal(ReadOnlySpan<byte> content)
    {
        var file = new byte[Overhead + content.Length];
        Mark.CopyTo(file);
        _id.CopyTo(file.AsSpan(MarkSize));
        var nonce = file.AsSpan(HeaderSize, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var cipher = new AesGcm(_key, TagSize);
        cipher.Encrypt(nonce, content, file.AsSpan(Overhead), file.AsSpan(HeaderSize + NonceSize, TagSize), file.AsSpan(0, HeaderSize));
        return file;
    }

    /// <param name="name">What the message calls it when something is wrong.</param>
    /// <exception cref="InvalidDataException">It was sealed with another key, is damaged, or was changed by something else than the app.</exception>
    public byte[] Open(ReadOnlySpan<byte> file, string name = "A protected file")
    {
        if (!IsSealed(file) || file.Length < Overhead)
        {
            throw new InvalidDataException($"{name} is damaged, or was changed by another program.");
        }

        if (!file[MarkSize..HeaderSize].SequenceEqual(_id))
        {
            throw new InvalidDataException($"{name} was protected with another recovery key. Perhaps it comes from another PC.");
        }

        var content = new byte[file.Length - Overhead];
        try
        {
            using var cipher = new AesGcm(_key, TagSize);
            cipher.Decrypt(file.Slice(HeaderSize, NonceSize), file[Overhead..], file.Slice(HeaderSize + NonceSize, TagSize), content, file[..HeaderSize]);
            return content;
        }
        catch (AuthenticationTagMismatchException e)
        {
            throw new InvalidDataException($"{name} is damaged, or was changed by another program.", e);
        }
    }

    /// <summary>The secret is random and long, so it needs no slow hashing as a password would.</summary>
    private byte[] Derive(string use) => HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.ASCII.GetBytes(_secret), 32, info: Encoding.ASCII.GetBytes($"Sarunio {use}"));

    private static string CheckOf(string secret) =>
        string.Concat(SHA256.HashData(Encoding.ASCII.GetBytes(secret)).Take(CheckLength).Select(b => Alphabet[b & 31]));
}
