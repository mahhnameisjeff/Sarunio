using System.Runtime.CompilerServices;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Conversation;

/// <summary>
/// What the voice says of a reply while it is being written: the character's words in the mood of the moment and, when
/// a narrator reads it, the narration in the narrator's voice. Tones of voice stay in the reply, but only the voice gets them.
/// </summary>
public static class ReadAloud
{
    /// <summary>How the narrator reads, for voices that follow a manner.</summary>
    public const string NarratorManner = "A calm storyteller, even and unhurried.";

    /// <summary>A text for a narrator alone, to try a voice.</summary>
    /// <param name="followsManner">The voice can be told how to speak.</param>
    public static IAsyncEnumerable<SpokenLine> Narrate(string text, string narratorId, bool followsManner, bool followsMood) =>
        LinesAsync(new[] { text }.ToAsyncEnumerable(), narratorId, narratorId, followsManner ? "" : null, followsMood);

    /// <param name="narratorId">Null leaves narration out.</param>
    /// <param name="manner">The character's lasting way of speaking, empty for none; null when the voice cannot be told one.</param>
    /// <param name="narratorFollowsMood">Narration is read in the mood of the words around it, and not always the same.</param>
    /// <param name="sounds">What the voice can do besides speaking; see <see cref="ITextToSpeech.Sounds"/>. A narrator only reads.</param>
    public static async IAsyncEnumerable<SpokenLine> LinesAsync(
        IAsyncEnumerable<string> pieces, string voiceId, string? narratorId, string? manner, bool narratorFollowsMood = false,
        IReadOnlyList<VoiceSound>? sounds = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var mood = new ReplyMood(sounds);
        var speech = new SentenceSplitter();
        IEnumerable<SpokenLine> Said(IEnumerable<string> sentences)
        {
            foreach (var sentence in sentences)
            {
                if (mood.Follow(sentence) is { Length: > 0 } text)
                {
                    yield return new SpokenLine(text, voiceId, manner is null ? null : ReplyMood.Combine(manner, mood.Mood)) { Mood = mood.Mood };
                }
            }
        }

        IEnumerable<SpokenLine> Read(IReadOnlyList<ReplyPart> parts)
        {
            foreach (var part in parts)
            {
                if (!part.IsNarration)
                {
                    foreach (var line in Said(speech.Add(part.Text)))
                    {
                        yield return line;
                    }

                    continue;
                }

                // What was said before it is complete, so it is spoken before it.
                foreach (var line in Said(speech.Finish()))
                {
                    yield return line;
                }

                speech = new SentenceSplitter();

                // A mood that stands before the narration, or in it, counts from there on.
                mood.Follow(part.Text);
                var how = manner is null ? null : ReplyMood.Combine(NarratorManner, narratorFollowsMood ? mood.Mood : null);
                var told = new SentenceSplitter();
                foreach (var sentence in told.Add(ReplyMood.Remove(part.Text)).Concat(told.Finish()))
                {
                    yield return new SpokenLine(sentence, narratorId!, how, IsNarration: true);
                }
            }
        }

        var reader = new NarrationReader();
        await foreach (var piece in pieces.WithCancellation(ct).ConfigureAwait(false))
        {
            // Without a narrator, the splitter leaves narration out by itself.
            foreach (var line in narratorId is null ? Said(speech.Add(piece)) : Read(reader.Add(piece)))
            {
                yield return line;
            }
        }

        foreach (var line in (narratorId is null ? [] : Read(reader.Finish())).Concat(Said(speech.Finish())))
        {
            yield return line;
        }
    }
}
