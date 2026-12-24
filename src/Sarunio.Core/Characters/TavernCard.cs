using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Sarunio.Core.Images;

namespace Sarunio.Core.Characters;

/// <param name="Picture">The card's picture as PNG, when it has one.</param>
public sealed record ImportedCharacter(Character Character, byte[]? Picture)
{
    /// <summary>What else the card says that this app has no use for, in words to list after "Not taken over:". Usually empty.</summary>
    public IReadOnlyList<string> LeftOut { get; init; } = [];
}

/// <summary>
/// Reads Tavern character cards, versions 1 to 3, as used by SillyTavern and KoboldCpp: a JSON file, or a PNG picture
/// with the same JSON hidden in its metadata. Cards come from strangers, so nothing in them is trusted.
/// Writes version 2, which all of them read. What only this app knows, such as the voice, goes into the place for extensions.
/// </summary>
public static class TavernCard
{
    private const int MaxFileBytes = 64 << 20;
    private const int MaxTextBytes = 16 << 20;

    private static readonly byte[] PngSignature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <exception cref="InvalidDataException">The file is not a character card; the message is meant for the user.</exception>
    public static async Task<ImportedCharacter> ReadAsync(string path, CancellationToken ct = default)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
        {
            throw new InvalidDataException("This file is too large for a character card.");
        }

        return Read(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false));
    }

    /// <summary>Never contains what the character remembers about the user, nor conversations.</summary>
    /// <param name="portrait">The character's picture as PNG; null for a card without one.</param>
    /// <returns>A PNG file with a picture, else a JSON file.</returns>
    /// <exception cref="InvalidDataException">The picture is damaged.</exception>
    public static byte[] Write(Character character, byte[]? portrait)
    {
        var json = ToJson(character, isWhole: false);
        return portrait is null ? json : PngEncoder.AddText(portrait, "chara", System.Convert.ToBase64String(json), "chara", "ccv3");
    }

    /// <summary>A card for <see cref="CharacterPack"/>, which also has what only makes sense in this app.</summary>
    internal static byte[] WriteWhole(Character character) => ToJson(character, isWhole: true);

    private static byte[] ToJson(Character character, bool isWhole)
    {
        var card = new
        {
            spec = "chara_card_v2",
            spec_version = "2.0",
            data = new
            {
                name = character.Name,
                description = character.Persona,
                personality = "",
                scenario = character.Scenario,
                first_mes = character.Greeting,
                mes_example = "",
                creator_notes = "",
                system_prompt = character.Style.Length == 0 ? "" : "{{original}}\n" + character.Style,
                post_history_instructions = "",
                alternate_greetings = Array.Empty<string>(),
                tags = Array.Empty<string>(),
                creator = "",
                character_version = "",
                character_book = new
                {
                    extensions = new { },
                    entries = character.Lore.Select((l, i) => new
                    {
                        keys = l.Keys,
                        content = l.Text,
                        extensions = new { },
                        enabled = true,
                        insertion_order = i,
                        constant = l.Keys.Count == 0,
                    }),
                },
                extensions = new
                {
                    sarunio = new Extras
                    {
                        Style = character.Style, Narrates = character.Narrates, NarratesSometimes = character.NarratesSometimes, Narrator = character.Narrator,
                        PortraitPrompt = character.PortraitPrompt, Pronunciations = character.Pronunciations,

                        // The ids of models mean nothing to strangers, but the same person often has the same models on another PC.
                        Voice = character.Voice is { } v ? v with { ModelId = isWhole ? v.ModelId : null } : null,
                        ChatModel = isWhole ? character.ModelOverrides.Chat : null,
                        Changes = isWhole ? character.Changes : null,
                        KnowsAboutUser = isWhole ? character.KnowsAboutUser : null,
                        RemembersUser = isWhole ? character.RemembersUser : null,
                    },
                },
            },
        };
        return Encoding.UTF8.GetBytes(JsonStore.Serialize(card));
    }

    private sealed record Extras
    {
        public string Style { get; init; } = "";

        public bool Narrates { get; init; }

        public bool NarratesSometimes { get; init; }

        public CharacterVoice? Voice { get; init; }

        public Voice.NarratorVoice? Narrator { get; init; }

        public string PortraitPrompt { get; init; } = "";

        public IReadOnlyList<Voice.Pronunciation>? Pronunciations { get; init; }

        /// <summary>This and what follows is only in a <see cref="CharacterPack"/>.</summary>
        public string? ChatModel { get; init; }

        public IReadOnlyList<string>? Changes { get; init; }

        public bool? KnowsAboutUser { get; init; }

        public bool? RemembersUser { get; init; }
    }

    /// <param name="isWhole">False leaves out what is only in a <see cref="CharacterPack"/>.</param>
    private static Extras? ReadExtras(JsonElement card, bool isWhole = false)
    {
        if (!card.TryGetProperty("extensions", out var extensions) || extensions.ValueKind != JsonValueKind.Object || !extensions.TryGetProperty("sarunio", out var extras))
        {
            return null;
        }

        try
        {
            var read = JsonStore.Deserialize<Extras>(extras.GetRawText());
            return read with
            {
                Style = read.Style ?? "",
                PortraitPrompt = read.PortraitPrompt ?? "",
                Pronunciations = [.. (read.Pronunciations ?? []).Where(p => p is { Word.Length: > 0 and <= 100, SaidAs.Length: > 0 and <= 200 }).Take(500)],
                Voice = read.Voice is { } voice ? voice with { ModelId = isWhole ? voice.ModelId : null, Speed = double.IsFinite(voice.Speed) ? Math.Clamp(voice.Speed, 0.5, 2) : 1 } : null,
                ChatModel = isWhole ? read.ChatModel : null,
                Changes = isWhole ? [.. (read.Changes ?? []).Where(c => c is { Length: > 0 and <= 1000 }).Take(Conversation.OutOfCharacter.MostChanges)] : null,
                KnowsAboutUser = isWhole ? read.KnowsAboutUser : null,
                RemembersUser = isWhole ? read.RemembersUser : null,
            };
        }
        catch (JsonException)
        {
            // The rest of the card is still worth having.
            return null;
        }
    }

    internal static bool IsPng(ReadOnlySpan<byte> file) => file.StartsWith(PngSignature);

    /// <summary>Reads what <see cref="WriteWhole"/> wrote.</summary>
    /// <exception cref="InvalidDataException">See <see cref="ReadAsync"/>.</exception>
    internal static Character ReadWhole(byte[] json) => Read(json, isWhole: true).Character;

    internal static ImportedCharacter Read(byte[] file, bool isWhole = false)
    {
        var isPicture = IsPng(file);
        var json = isPicture
            ? ReadPngText(file) ?? throw new InvalidDataException("This picture holds no character. Programs that edit pictures often remove it; use the original card.")
            : file.AsMemory();
        try
        {
            using var document = JsonDocument.Parse(SkipByteOrderMark(json));
            return new ImportedCharacter(Convert(document.RootElement, isWhole), isPicture ? file : null) { LeftOut = ListLeftOut(FindCard(document.RootElement)) };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("This file is not a character card.", e);
        }
    }

    /// <summary>Version 1 has everything at the top, later versions under "data".</summary>
    private static JsonElement FindCard(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data : root;

    /// <summary>Only what would change how the character behaves. A card written by this app loses nothing.</summary>
    private static IReadOnlyList<string> ListLeftOut(JsonElement card)
    {
        bool HasText(string name) => card.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString());
        if (ReadExtras(card) is not null)
        {
            return [];
        }

        var greetings = card.TryGetProperty("alternate_greetings", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Count(g => g.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(g.GetString()))
            : 0;
        return [.. new[]
        {
            HasText("system_prompt") ? "its system prompt" : null,
            HasText("post_history_instructions") ? "its instructions after the conversation" : null,
            greetings switch { 0 => null, 1 => "1 other greeting", _ => $"{greetings} other greetings" },
        }.OfType<string>()];
    }

    private static Character Convert(JsonElement root, bool isWhole)
    {
        var card = FindCard(root);
        string Text(string name) => card.ValueKind == JsonValueKind.Object && card.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? Clean(value.GetString()!)
            : "";

        var name = Text("name");
        if (name.Length == 0)
        {
            throw new InvalidDataException("This file is not a character card: it has no name in it.");
        }

        var extras = ReadExtras(card, isWhole);
        var (lore, always) = ReadLore(card);
        if (extras is not null)
        {
            // Written by this app, which knows facts without keys.
            (lore, always) = ([.. lore, .. always.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(f => new LoreEntry { Text = f })], "");
        }

        var personality = Text("personality");
        var example = Text("mes_example").Replace("<START>", "", StringComparison.OrdinalIgnoreCase).Trim();
        return new Character
        {
            Id = "new",
            Name = name,
            Persona = Join(Text("description"), personality.Length > 0 ? $"Personality: {personality}" : "", always),
            Scenario = Text("scenario"),
            Greeting = Text("first_mes"),
            Lore = lore,
            Voice = extras?.Voice,
            Narrator = extras?.Narrator,
            PortraitPrompt = extras?.PortraitPrompt ?? "",
            Narrates = extras?.Narrates ?? false,
            NarratesSometimes = extras?.NarratesSometimes ?? false,
            Pronunciations = extras?.Pronunciations ?? [],
            ModelOverrides = new CharacterModels { Chat = extras?.ChatModel },
            Changes = extras?.Changes ?? [],
            KnowsAboutUser = extras?.KnowsAboutUser ?? true,
            RemembersUser = extras?.RemembersUser ?? true,
            Style = extras is not null ? extras.Style : Join(CharacterGenerator.DefaultStyle, example.Length > 0 ? $"Example of how {{{{char}}}} talks:\n{example}" : ""),
        };
    }

    /// <returns>Lore that waits for a key, and lore that always applies.</returns>
    private static (IReadOnlyList<LoreEntry> Lore, string Always) ReadLore(JsonElement card)
    {
        if (!card.TryGetProperty("character_book", out var book) || book.ValueKind != JsonValueKind.Object
            || !book.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
        {
            return ([], "");
        }

        static bool IsTrue(JsonElement entry, string name, bool missing) => entry.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.True : missing;
        var lore = new List<LoreEntry>();
        var always = new List<string>();
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !IsTrue(entry, "enabled", missing: true)
                || !entry.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var text = Clean(content.GetString()!);
            List<string> keys = entry.TryGetProperty("keys", out var list) && list.ValueKind == JsonValueKind.Array
                ? [.. list.EnumerateArray().Where(k => k.ValueKind == JsonValueKind.String).Select(k => k.GetString()!.Trim()).Where(k => k.Length > 0)]
                : [];
            if (text.Length == 0)
            {
                continue;
            }

            if (IsTrue(entry, "constant", missing: false))
            {
                always.Add(text);
            }
            else if (keys.Count > 0)
            {
                lore.Add(new LoreEntry { Keys = keys, Text = text });
            }
        }

        return (lore, string.Join("\n", always));
    }

    /// <summary>Uses the placeholders of this app instead of the older ones.</summary>
    private static string Clean(string text) => text
        .Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace("<BOT>", "{{char}}", StringComparison.OrdinalIgnoreCase)
        .Replace("<USER>", "{{user}}", StringComparison.OrdinalIgnoreCase)
        .Trim();

    private static string Join(params string[] parts) => string.Join("\n", parts.Where(p => p.Length > 0));

    private static ReadOnlyMemory<byte> SkipByteOrderMark(ReadOnlyMemory<byte> json) =>
        json.Span.StartsWith(Encoding.UTF8.Preamble) ? json[Encoding.UTF8.Preamble.Length..] : json;

    /// <summary>Walks the chunks of a PNG file. Version 3 cards also contain a version 2 copy, which is only second choice.</summary>
    private static ReadOnlyMemory<byte>? ReadPngText(byte[] file)
    {
        string? older = null;
        for (var at = PngSignature.Length; at + 8 <= file.Length;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            if (length > file.Length - at - 8)
            {
                break;
            }

            var type = Encoding.ASCII.GetString(file, at + 4, 4);
            var (keyword, text) = type is "tEXt" or "zTXt" or "iTXt" ? ReadText(type, file.AsSpan(at + 8, (int)length)) : default;
            if (keyword == "ccv3" && Decode(text) is { } newest)
            {
                return newest;
            }

            older ??= keyword == "chara" ? text ?? "" : null;
            at += 8 + (int)length + 4;
        }

        // Spelled out, because "null" in a conditional expression would turn into an empty text here.
        if (older is null)
        {
            return null;
        }

        return Decode(older) ?? throw new InvalidDataException("The character in this picture is damaged.");
    }

    private static (string? Keyword, string? Text) ReadText(string type, ReadOnlySpan<byte> chunk)
    {
        var end = chunk.IndexOf((byte)0);
        if (end < 0)
        {
            return default;
        }

        var keyword = Encoding.Latin1.GetString(chunk[..end]);
        if (keyword is not ("chara" or "ccv3"))
        {
            return default;
        }

        var rest = chunk[(end + 1)..];
        var isCompressed = type == "zTXt";
        if (type == "zTXt")
        {
            rest = rest.IsEmpty ? rest : rest[1..];
        }
        else if (type == "iTXt")
        {
            // Compression flag and method, then a language and a translated keyword, both ended by a zero.
            if (rest.Length < 2)
            {
                return default;
            }

            isCompressed = rest[0] == 1;
            rest = rest[2..];
            for (var i = 0; i < 2; i++)
            {
                var zero = rest.IndexOf((byte)0);
                if (zero < 0)
                {
                    return default;
                }

                rest = rest[(zero + 1)..];
            }
        }

        return (keyword, isCompressed ? Decompress(rest) : Encoding.Latin1.GetString(rest));
    }

    private static string? Decompress(ReadOnlySpan<byte> data)
    {
        try
        {
            using var stream = new ZLibStream(new MemoryStream(data.ToArray()), CompressionMode.Decompress);

            // A few bytes can unpack to gigabytes, so reading stops at the limit.
            var text = new byte[MaxTextBytes];
            var length = stream.ReadAtLeast(text, text.Length, throwOnEndOfStream: false);
            return length == text.Length ? null : Encoding.Latin1.GetString(text, 0, length);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static ReadOnlyMemory<byte>? Decode(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        try
        {
            return System.Convert.FromBase64String(base64.Trim());
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
