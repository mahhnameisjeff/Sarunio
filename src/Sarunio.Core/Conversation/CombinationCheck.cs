using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Conversation;

/// <param name="Detail">What was measured, in a few words.</param>
public sealed record CheckStep(string Name, bool Passed, string Detail);

/// <summary>
/// Checks that a chat model, a speech recognition model and a voice work well together on this PC: that they fit into
/// memory, hear each other, and hold a short conversation as the app needs it. A combination that passes can be verified.
/// </summary>
public static partial class CombinationCheck
{
    /// <summary>Asked for, as in the app's Medium answer length.</summary>
    private const int AnswerSentences = 4;

    private static readonly Script English = new("en", 0.8, ["Listen carefully, the guards change at midnight and the gate stays open."],
        ["Good evening.", "*sits down* I brought your money. Most of it.", "Did you hear that noise outside?", "Thank you for everything."]);

    /// <summary>For voices that speak only this language, which would mangle the English text.</summary>
    private static readonly Script[] Others =
    [
        // On recorded Latvian speech the better recognition model gets 81 % of the words, the small one 44 %. The limit lies between them.
        // Many sentences, because the voice says each a little differently every time, and one alone says little.
        new("lv", 0.6,
            [
                "Klausies uzmanīgi, sargi mainās pusnaktī, un vārti paliek vaļā.", "Šodien ir silta diena, un mēs dzeram kafiju dārzā.",
                "Vakar mana māsa atbrauca no Rīgas ar vilcienu.", "Es gribētu pastāstīt tev vienu garu stāstu.", "Cikos tu rīt nāksi mājās?",
                "Veikalā nopirku maizi, pienu un sviestu.", "Bērni spēlējas pagalmā pie vecā ozola.", "Ziemā šeit ir auksts, un snieg gandrīz katru dienu.",
                "Paldies, man šī dziesma ļoti patīk.", "Nākamajā nedēļā mēs brauksim uz jūru.",
            ],
            ["Labvakar.", "*apsēžas* Es atnesu tavu naudu. Lielāko daļu.", "Vai tu dzirdēji to troksni ārā?", "Paldies par visu."]),
    ];

    private static readonly Character Bartender = new()
    {
        Id = "check",
        Name = "Mira",
        Persona = "{{char}} is a bartender with a dry sense of humour.",
        Scenario = "Night, a tavern back room. {{user}} owes {{char}} money.",
    };

    /// <param name="progress">Says which step runs.</param>
    /// <returns>Every step; the combination passes when all of them do.</returns>
    public static async Task<IReadOnlyList<CheckStep>> RunAsync(ModelManager models, TalkModels set, IProgress<string>? progress, CancellationToken ct)
    {
        var steps = new List<CheckStep>();
        progress?.Report("Loading the three models together");
        var clock = Stopwatch.StartNew();
        await models.UnloadExceptAsync([set.SpeechToText, set.Chat, set.Voice], ct).ConfigureAwait(false);
        var speech = await models.LoadSpeechToTextAsync(set.SpeechToText, ct).ConfigureAwait(false);
        var voice = await models.LoadVoiceAsync(set.Voice, ct).ConfigureAwait(false);
        var chat = await models.LoadChatAsync(set.Chat, ct).ConfigureAwait(false);
        steps.Add(new CheckStep("Memory", chat.ReducedFrom is null && speech.UsesGpu,
            Invariant($"loaded in {clock.Elapsed.TotalSeconds:F0} s; the chat model keeps {chat.Fit.ContextSize} tokens{(chat.ReducedFrom is { } wanted ? $" of {wanted}" : "")}")
                + (speech.UsesGpu ? "" : ", speech recognition had to move to the processor")));

        progress?.Report("The voice speaks, speech recognition listens");
        var voiceId = voice.Engine.Voices[0].Id;
        var script = voice.Engine.Speaks(English.Language) ? English : Others.FirstOrDefault(s => voice.Engine.Speaks(s.Language)) ?? English;
        voice.Engine.UseLanguage(script.Language);
        var (spoken, made, written) = (TimeSpan.Zero, TimeSpan.Zero, new List<string>());
        foreach (var sentence in script.Heard)
        {
            clock.Restart();
            var audio = await voice.Engine.SynthesizeAsync(sentence, voiceId, 1, ct).ConfigureAwait(false);
            (spoken, made) = (spoken + audio.Duration, made + clock.Elapsed);
            written.Add((await speech.Engine.TranscribeAsync(ToSpeechFormat(audio), script.Language, ct).ConfigureAwait(false)).Text.Trim());
        }

        var known = script.Heard.Zip(written, Overlap).Average();
        steps.Add(new CheckStep("Hearing", known >= script.HeardAtLeast, Invariant($"{known:P0} of the words heard back: \"{string.Join(' ', written)}\"")));
        steps.Add(new CheckStep("Voice speed", made < spoken,
            Invariant($"{spoken.TotalSeconds:F1} s of speech in {made.TotalSeconds:F1} s ({spoken / made:F1}x real time)")));

        progress?.Report("A short conversation");
        var sampler = chat.Entry.Sampler ?? new SamplerSettings();
        var memory = new ConversationMemory(Bartender, "Peter", chat.Engine, sampler, chat.Fit.ContextSize ?? FitEstimator.DefaultContextSize)
        {
            GivesMoods = voice.Engine.FollowsManner,
            MakesSounds = voice.Engine.Sounds.Count > 0,
            AnswerSentences = AnswerSentences,
            Language = script.Language,
        };
        var (answered, cut, moods, firstWords) = (0, 0, 0, new List<double>());
        foreach (var line in script.Lines)
        {
            await memory.AddAsync(new ChatMessage(ChatRole.User, line), ct).ConfigureAwait(false);
            var guard = new ReplyGuard(Bartender.Name, "Peter", ReplyGuard.Limit(AnswerSentences));
            var reply = new System.Text.StringBuilder();
            clock.Restart();
            var prompt = await memory.BuildPromptAsync(ct).ConfigureAwait(false);
            await foreach (var piece in guard.LimitAsync(chat.Engine.StreamReplyAsync(prompt, KnownNames.Protect(sampler, prompt, memory.Names), ct), ct).ConfigureAwait(false))
            {
                if (reply.Length == 0)
                {
                    firstWords.Add(clock.Elapsed.TotalSeconds);
                }

                reply.Append(piece);
            }

            var text = reply.ToString().Trim();
            await memory.AddAsync(new ChatMessage(ChatRole.Assistant, text), ct).ConfigureAwait(false);
            answered += ReplyMood.Remove(text).Length > 0 && !UserLabel().IsMatch(text) ? 1 : 0;
            cut += guard.WasCut ? 1 : 0;
            moods += text.StartsWith('[') ? 1 : 0;
        }

        steps.Add(new CheckStep("Answers", answered == script.Lines.Length && cut <= 1,
            $"{answered} of {script.Lines.Length} answered in character, {cut} ran on too long"));
        if (voice.Engine.FollowsManner)
        {
            steps.Add(new CheckStep("Moods", moods >= script.Lines.Length - 1, $"{moods} of {script.Lines.Length} answers gave the voice a mood"));
        }

        var waited = firstWords.Count > 0 ? firstWords.Average() : double.PositiveInfinity;
        steps.Add(new CheckStep("Chat speed", waited < 5, Invariant($"first words after {waited:F1} s on average")));
        return steps;
    }

    /// <summary>One line for the list of verified sets.</summary>
    public static string Summarize(IReadOnlyList<CheckStep> steps) => string.Join("; ", steps.Select(s => $"{s.Name}: {s.Detail}"));

    /// <summary>Speech recognition takes 16 kHz.</summary>
    private static float[] ToSpeechFormat(SpeechAudio audio)
    {
        var step = (double)audio.SampleRate / SpeechFormat.SampleRate;
        var result = new float[(int)(audio.Samples.Length / step)];
        for (var i = 0; i < result.Length; i++)
        {
            var at = i * step;
            var low = Math.Min((int)at, audio.Samples.Length - 1);
            var high = Math.Min(low + 1, audio.Samples.Length - 1);
            result[i] = audio.Samples[low] + ((float)(at - low) * (audio.Samples[high] - audio.Samples[low]));
        }

        return result;
    }

    /// <returns>The share of the words said that were also written down.</returns>
    private static double Overlap(string said, string written)
    {
        static string[] Words(string text) => [.. Word().Matches(text.ToLowerInvariant()).Select(m => m.Value)];
        var heard = Words(written).ToHashSet();
        var words = Words(said);
        return words.Length == 0 ? 0 : (double)words.Count(heard.Contains) / words.Length;
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <param name="Heard">What the voice says and speech recognition has to understand.</param>
    /// <param name="Lines">What the user says in the conversation.</param>
    /// <param name="HeardAtLeast">The share of the words that has to come back.</param>
    private sealed record Script(string Language, double HeardAtLeast, string[] Heard, string[] Lines);

    [GeneratedRegex(@"[\p{L}\p{Nd}']+")]
    private static partial Regex Word();

    [GeneratedRegex(@"(?im)^\s*\**(Peter|User|You)\**\s*:")]
    private static partial Regex UserLabel();
}
