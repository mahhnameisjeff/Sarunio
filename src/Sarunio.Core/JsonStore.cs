using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sarunio.Core.Privacy;

namespace Sarunio.Core;

/// <summary>Reads and writes the app's JSON files. Users may also edit them by hand, unless they are protected; see <see cref="PrivateFiles"/>.</summary>
internal static class JsonStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>For files from elsewhere: what must be there has to be, and may not be null.</summary>
    private static readonly JsonSerializerOptions Strict = new(Options) { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    /// <returns>Null when the file does not exist yet.</returns>
    /// <exception cref="InvalidDataException">The file is not valid; it is left untouched.</exception>
    public static async Task<T?> LoadAsync<T>(string path, CancellationToken ct)
        where T : class
    {
        if (!BusyFile.Exists(path))
        {
            return null;
        }

        DetailLog.Write("Files", $"Reading {path}");
        try
        {
            using var content = new MemoryStream(await PrivateFiles.ReadAsync(path, ct).ConfigureAwait(false));
            return await JsonSerializer.DeserializeAsync<T>(content, Options, ct).ConfigureAwait(false)
                ?? throw new InvalidDataException($"{path} is empty. Delete it to start over.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path} has a mistake near line {e.LineNumber + 1}: {e.Message}", e);
        }
    }

    /// <exception cref="JsonException">The text is not valid.</exception>
    public static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("The text is empty.");

    /// <summary>The same for a file from elsewhere. Only lists can still hold null.</summary>
    /// <exception cref="JsonException">The text is not valid, or something is missing.</exception>
    public static T DeserializeStrictly<T>(ReadOnlySpan<byte> json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Strict) ?? throw new JsonException("The text is empty.");
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException)
        {
            throw new JsonException("The text is not valid.", e);
        }
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <inheritdoc cref="PrivateFiles.WriteAsync"/>
    public static Task SaveAsync<T>(string path, T value, CancellationToken ct)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(value, Options);
        if (DetailLog.IsOn)
        {
            DetailLog.Write("Files", $"Saving {path}", Encoding.UTF8.GetString(json));
        }

        return PrivateFiles.WriteAsync(path, json, ct: ct);
    }
}
