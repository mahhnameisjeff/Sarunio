using System.Text.Json;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Images;

/// <summary>Lets the chat model describe what a character looks like, in the words image models understand.</summary>
public static class PortraitPrompter
{
    /// <summary>What portraits should not have.</summary>
    public const string NegativePrompt = "text, watermark, signature, frame, blurry, lowres, deformed face, bad anatomy, extra fingers, extra limbs, multiple people, nudity, cleavage, revealing clothes";

    /// <summary>In characters, as in the schema below.</summary>
    private const int MostOfPart = 160;

    private const string Schema = """
        {
          "type": "object",
          "properties": {
            "person": { "type": "string", "maxLength": 160 },
            "face": { "type": "string", "maxLength": 160 },
            "clothes": { "type": "string", "maxLength": 160 },
            "background": { "type": "string", "maxLength": 160 },
            "style": { "type": "string", "maxLength": 160 }
          },
          "required": ["person", "face", "clothes", "background", "style"], "additionalProperties": false
        }
        """;

    private const string Instructions = """
        You describe a person for an image generator that draws a portrait of head and shoulders. Write JSON with short phrases in English, separated by commas, no full sentences and no names.
        - person: gender, age, build and role, for example "cheerful woman in her forties, primary school teacher" or "weathered man in his fifties, broad-shouldered blacksmith". For a creature, say what it is.
        - face: hair, eyes, skin, distinguishing marks and expression.
        - clothes: practical clothes that suit the role and cover shoulders and chest, for example "knitted sweater, scarf" or "worn leather coat with a high collar, linen shirt".
        - background: the place behind the character, and the light.
        - style: the kind of picture that fits the person and their world, for example "natural portrait photo, soft light", "digital painting, detailed" or "anime illustration".
        Use what the description says about looks. Where it says nothing, choose something that fits the personality and the world. Only things one can see.
        """;

    /// <returns>A prompt of about 50 words; more is cut off by many image models.</returns>
    /// <exception cref="EngineException">The model failed, or did not finish its answer.</exception>
    public static async Task<string> WriteAsync(ILlmEngine engine, SamplerSettings sampler, Character character, CancellationToken ct)
    {
        string Fill(string text) => text.Replace("{{char}}", character.Name, StringComparison.OrdinalIgnoreCase).Replace("{{user}}", "someone", StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<ChatMessage> messages =
        [
            new(ChatRole.System, Instructions),
            new(ChatRole.User, Fill($"Name: {character.Name}\nDescription: {character.Persona}{DescribeChanges(character)}\nScene: {character.Scenario}")),
        ];
        var json = await engine.WriteJsonAsync(messages, Schema, sampler with { MaxReplyTokens = 400, RepeatPenalty = 1, Dry = 0 }, ct).ConfigureAwait(false);
        try
        {
            var look = JsonStore.Deserialize<Look>(json);
            var parts = new[] { look.Person, look.Face, look.Clothes, look.Background, look.Style }.Select(p => LongestAnswer.TakePhrases(p, MostOfPart).Trim().TrimEnd('.', ',')).Where(p => p.Length > 0).ToList();
            return parts.Count > 0 ? $"portrait, head and shoulders, {string.Join(", ", parts)}" : throw new JsonException("Nothing was described.");
        }
        catch (JsonException e)
        {
            throw new EngineException("The chat model did not finish the description. Try again, or write it yourself.", e) { Plain = "The description was not finished. Try again, or write it yourself." };
        }
    }

    /// <summary>What the user has changed out of character. It may be about the looks, such as "{{char}} has short hair".</summary>
    internal static string DescribeChanges(Character character) => character.Changes.Count == 0 ? ""
        : $"\nChanged since, and counts more than the description when it is about something one can see: {string.Join(' ', character.Changes)}";

    private sealed record Look
    {
        public string Person { get; init; } = "";

        public string Face { get; init; } = "";

        public string Clothes { get; init; } = "";

        public string Background { get; init; } = "";

        public string Style { get; init; } = "";
    }
}
