using Sarunio.Core.Voice;

namespace Sarunio.Core.Characters;

/// <summary>
/// A voice made for one character from a description. Its sample is kept in the character's folder, and every engine that
/// copies voices can speak with it; the character's voice id is then <see cref="Id"/>.
/// </summary>
public static class OwnVoice
{
    /// <summary>What <see cref="CharacterVoice.VoiceId"/> holds for a character's own voice.</summary>
    public const string Id = "own";

    public const string FileName = "voice.wav";

    /// <summary>What a new voice says in its sample: varied sounds and a question, in a calm tone.</summary>
    public const string SampleSentence = "Well, look who finally walked in. Sit down, the night is long, and I have a story you will want to hear.";

    public static string PathOf(string characterFolder) => Path.Combine(characterFolder, FileName);

    /// <summary>Gives the engine the character's own voice when it has one, and finds the id to speak with.</summary>
    /// <param name="characterFolder">Where the character's files are.</param>
    /// <param name="language">What is spoken from now on, as a two-letter code. It also decides for a character whose voice this engine does not have.</param>
    /// <returns>The id of the character's own voice, or of the engine's voice the character chose.</returns>
    public static string Prepare(Character character, ITextToSpeech engine, string characterFolder, string? language)
    {
        engine.UseLanguage(language is Speech.Languages.Automatic ? null : language);
        var path = PathOf(characterFolder);
        if (character.Voice is { VoiceId: Id, SampleText: { Length: > 0 } text } && engine.CopiesVoices && File.Exists(path))
        {
            var id = $"{Id}:{character.Id}";
            engine.AddVoice(new VoiceInfo(id, $"{character.Name}'s own voice", ""), WavFile.Read(path), text);
            return id;
        }

        return VoiceSelection.FindVoiceId(character.Voice, engine.Voices, language);
    }
}
