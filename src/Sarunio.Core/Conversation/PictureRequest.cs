using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Conversation;

/// <summary>
/// The user asked for a picture and the character agreed: the model then starts its answer with a mark, which nobody
/// sees or hears. The mark costs nothing at other turns. Weak models set it unasked now and then, so where it appears,
/// one short question makes sure that the user asked.
/// </summary>
public sealed partial class PictureRequest
{
    /// <summary>What an answer that sends a picture starts with.</summary>
    public const string Mark = "[picture]";

    /// <summary>
    /// What the model is told. It says only what to do when the user asks: "even with your hands full" and "when they did not
    /// ask" came back in answers that had nothing to do with pictures. Without "wherever you are", small models said that they cannot send any.
    /// </summary>
    public const string Instruction = " When {{user}} asks for a picture, a photo or a drawing, you can send one from wherever you are: "
        + "the answer begins with " + Mark + ", which sends it at once, and then says a few words about what it shows.";

    /// <summary>The messages the question is about.</summary>
    private const int MessagesToRead = 4;

    private const string Schema = """
        { "type": "object", "properties": { "asks": { "type": "boolean" } }, "required": ["asks"], "additionalProperties": false }
        """;

    /// <summary>The model wrote the mark.</summary>
    public bool IsAccepted { get; private set; }

    /// <summary>Passes an answer on without the mark, wherever the model put it.</summary>
    public async IAsyncEnumerable<string> TakeMarkAsync(IAsyncEnumerable<string> pieces, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var pending = "";
        await foreach (var piece in pieces.WithCancellation(ct).ConfigureAwait(false))
        {
            pending = Marks().Replace(pending + piece, _ =>
            {
                IsAccepted = true;
                return "";
            });

            // What follows an opening bracket is kept back while it may still become the mark.
            var ready = OpenMark().Match(pending) is { Success: true } open ? open.Index : pending.Length;
            if (ready > 0)
            {
                yield return pending[..ready];
                pending = pending[ready..];
            }
        }

        if (pending.Length > 0 && !UnfinishedMark().IsMatch(pending))
        {
            yield return pending;
        }
    }

    /// <summary>Whether the user asked for a picture in what they said last.</summary>
    /// <param name="messages">The conversation up to the character's answer.</param>
    /// <exception cref="EngineException">The model failed.</exception>
    public static async Task<bool> IsAskedForAsync(ILlmEngine engine, SamplerSettings sampler, string characterName, string userName, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
    {
        var request = new StringBuilder("The conversation:\n");
        foreach (var message in messages.TakeLast(MessagesToRead))
        {
            request.Append(message.Role == ChatRole.User ? userName : characterName).Append(": ").Append(ReplyMood.Remove(message.Text).ReplaceLineEndings(" ")).Append('\n');
        }

        request.Append($"\nThe last thing {userName} said: \"{messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text.ReplaceLineEndings(" ")}\"\n")
            .Append($"Does {userName} ask {characterName} there to send, take or show a picture, a photo, a selfie or a drawing, or to show what something looks like?");
        var json = await engine.WriteJsonAsync(
        [
            new(ChatRole.System, "You read a conversation in any language and answer one question about it as JSON: \"asks\" is true or false. "
                + "\"Show me your room\" asks for one too. Only talking about pictures, or asking what somebody does, sees or thinks, is not asking for a picture: then it is false."),
            new(ChatRole.User, request.ToString()),
        ], Schema, sampler with { MaxReplyTokens = 20, Temperature = 0, RepeatPenalty = 1, Dry = 0 }, ct).ConfigureAwait(false);
        try
        {
            using var answer = JsonDocument.Parse(json);
            return answer.RootElement.GetProperty("asks").GetBoolean();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Better no picture than one nobody asked for.
            return false;
        }
    }

    /// <summary>What the picture should show, for the chat model that describes it.</summary>
    /// <param name="messages">The conversation up to the character's answer.</param>
    public static string DescribeWish(string characterName, string userName, IReadOnlyList<ChatMessage> messages)
    {
        var asked = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";
        var answered = messages is [.., { Role: ChatRole.Assistant, Text: var text }] ? ReplyMood.Remove(text) : "";
        return $"This is a picture that {characterName} sends to {userName}. {userName} asked: \"{asked.ReplaceLineEndings(" ").Trim()}\""
            + (answered.Length > 0 ? $" {characterName} answered: \"{answered.ReplaceLineEndings(" ").Trim()}\"" : "") + " Show exactly what was asked for.";
    }

    /// <summary>
    /// The mark in other words: "[sending photo]", "[Npicture]" or "[Nicture]" from a slip at the first letters, or in the language
    /// they speak, "[Foto]" or "[Bildē]". Chinese, Japanese, Korean and Thai have no spaces that would set the word apart.
    /// </summary>
    private const string Word = @"(?:\b\w{0,2}(?:icture|photo\w{0,5}|selfie|foto\w{0,5}|image|imagen|imagem|immagine|bild\w{0,3}|bilde|billede|afbeelding|attēl\w{0,2}|"
        + @"obraz\w{0,3}|zdjęci\w|kuva|resim|gambar|фото\w{0,7}|картинк\w|снимок|изображени\w|зображення|εικόνα|φωτογραφία|صورة|תמונה)\b|"
        + "图片|圖片|照片|相片|写真|画像|사진|그림|รูป|ภาพ|चित्र|तस्वीर|फोटो)";

    /// <summary>Models like to add inside the brackets what it shows. The question makes up for a wrong guess.</summary>
    [GeneratedRegex(@"\[[^\[\]]{0,20}" + Word + @"[^\[\]]{0,400}\]", RegexOptions.IgnoreCase)]
    private static partial Regex Marks();

    /// <summary>What may still become the mark: so many characters may stand before the word, and it has up to thirteen.</summary>
    [GeneratedRegex(@"\[(?:[^\[\]]{0,33}|[^\[\]]{0,20}" + Word + @"[^\[\]]{0,400})\z", RegexOptions.IgnoreCase)]
    private static partial Regex OpenMark();

    [GeneratedRegex(@"\A\[[^\[\]]{0,20}" + Word, RegexOptions.IgnoreCase)]
    private static partial Regex UnfinishedMark();
}
