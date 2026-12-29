using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Conversation;

/// <summary>
/// Tones of voice in a reply, for voices that follow one: "[warm, teasing] Oh, it is you. [tense] Wait." The
/// conversation keeps them, because a model that sees its own moods goes on writing them; the user never sees or hears them.
/// </summary>
/// <param name="sounds">What the voice can do besides speaking. A laugh in brackets then stays in the sentence, as <see cref="VoiceSounds.MarkOf"/> writes it.</param>
public sealed partial class ReplyMood(IReadOnlyList<VoiceSound>? sounds = null)
{
    /// <summary>Stands for the first sound while a sentence is read; the others follow it. No text has these characters.</summary>
    private const char FirstSound = '\uE000';

    /// <summary>The tone of voice for the sentence that was passed on last; null when there is none yet.</summary>
    public string? Mood { get; private set; }

    private string? _next;

    /// <summary>
    /// Passes sentences on without their tones of voice, and keeps the one for each in <see cref="Mood"/>: a tone at the
    /// start of a sentence counts from there, one further on from the next sentence.
    /// </summary>
    public async IAsyncEnumerable<string> FollowAsync(IAsyncEnumerable<string> sentences, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var sentence in sentences.WithCancellation(ct).ConfigureAwait(false))
        {
            if (Follow(sentence) is { Length: > 0 } text)
            {
                yield return text;
            }
        }
    }

    /// <summary>Takes the tones of voice off one sentence, in the order the sentences are spoken.</summary>
    /// <returns>The sentence without them; empty when it held nothing else. <see cref="Mood"/> is then the one to speak it in.</returns>
    public string Follow(string sentence)
    {
        if (_next is { } next)
        {
            (Mood, _next) = (next, null);
        }

        sentence = HideSounds(sentence);
        var moods = Moods().Matches(sentence);
        if (moods.Count == 0)
        {
            return ShowSounds(sentence);
        }

        if (sentence[..moods[0].Index].All(c => char.IsWhiteSpace(c) || IsSound(c)))
        {
            Mood = Clean(moods[0]) ?? Mood;
        }

        var text = Remove(sentence);

        // One further on, or a sentence that is nothing but a mood, counts from the next sentence.
        if (moods[^1].Index > 0 || text.Length == 0)
        {
            _next = Clean(moods[^1]);
        }

        return ShowSounds(text);
    }

    private bool IsSound(char c) => c >= FirstSound && c < FirstSound + Enum.GetValues<VoiceSound>().Length;

    /// <summary>Takes the sounds out of the brackets, so that only tones of voice are left there: "[sighs, amused]" has both.</summary>
    private string HideSounds(string sentence) => sounds is not { Count: > 0 } known ? sentence : Moods().Replace(sentence, m =>
    {
        var parts = m.Groups["mood"].Value.Split(',').Select(p => (Text: p, Sound: VoiceSounds.Find(p) is { } sound && known.Contains(sound) ? sound : (VoiceSound?)null)).ToList();
        var made = string.Concat(parts.Select(p => p.Sound).OfType<VoiceSound>().Distinct().Select(s => (char)(FirstSound + (int)s)));
        var mood = string.Join(',', parts.Where(p => p.Sound is null).Select(p => p.Text)).Trim();
        return made.Length == 0 ? m.Value : mood.Length == 0 ? made : $"[{mood}]{made}";
    });

    private string ShowSounds(string sentence) => sentence.Any(IsSound)
        ? Spaces().Replace(string.Concat(sentence.Select(c => IsSound(c) ? $" {VoiceSounds.MarkOf((VoiceSound)(c - FirstSound))} " : c.ToString())), " ").Trim()
        : sentence;

    /// <summary>The reply as the user sees it.</summary>
    /// <param name="isWriting">The reply is still coming in, so a bracket at the end may be a tone of voice that is not finished yet.</param>
    public static string Remove(string text, bool isWriting = false)
    {
        var shown = Moods().Replace(text, "");
        shown = isWriting ? OpenMood().Replace(shown, "") : shown;
        return Spaces().Replace(shown, " ").Trim();
    }

    /// <summary>A character's lasting way of speaking, and the tone of one reply, as one instruction for the voice.</summary>
    public static string? Combine(string? manner, string? mood)
    {
        var parts = new[] { manner, mood }.Select(p => p?.Trim().TrimEnd('.').Trim() ?? "").Where(p => p.Length > 0)
            .Select(p => char.ToUpperInvariant(p[0]) + p[1..]).ToList();
        return parts.Count == 0 ? null : string.Join(". ", parts) + ".";
    }

    private static string? Clean(Match mood) => mood.Groups["mood"].Value.Trim() is { Length: > 0 } text ? text : null;

    /// <summary>Short, on one line, and without a word in it that looks like a link or a number in brackets.</summary>
    [GeneratedRegex(@"\[(?<mood>[^\[\]\n\d]{1,80})\]")]
    private static partial Regex Moods();

    [GeneratedRegex(@"\[[^\[\]\n\d]{0,80}\z")]
    private static partial Regex OpenMood();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex Spaces();
}
