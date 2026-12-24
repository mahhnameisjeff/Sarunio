using Sarunio.Core.Characters;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Conversation;

/// <summary>
/// Explains, in plain words, models that do not work well together. Many users never choose models themselves, so the
/// app has to notice a poor combination for them.
/// </summary>
public static class ModelAdvice
{
    /// <summary>Of the last replies, this many without a tone of voice mean the chat model does not keep to it.</summary>
    private const int ForgottenMoods = 3;

    private const int RecentReplies = 4;

    /// <summary>In parameters: between models of 2 billion and those of 3 billion.</summary>
    private const long SmallestForPictures = 2_600_000_000;

    /// <param name="language">What the user speaks, as a two-letter code or "auto".</param>
    /// <param name="choosesModels">See <see cref="AppSettings.ChoosesModels"/>. Whoever does not is told what else helps, and no names of models.</param>
    /// <returns>One sentence or two per problem; empty when all is well.</returns>
    public static IReadOnlyList<string> Check(string characterName, string language, LoadedVoiceModel voice, LoadedChatModel chat, bool choosesModels, LoadedSpeechModel? hearing = null)
    {
        var advice = new List<string>();
        if (language != Languages.Automatic && !voice.Engine.Speaks(language))
        {
            advice.Add($"{(choosesModels ? $"The voice model {voice.Entry.Id}" : "This voice")} cannot speak {Languages.NameOf(language)}, so {characterName} will sound wrong. "
                + $"“Check this PC” in the settings says whether there is a voice for {Languages.NameOf(language)}.");
        }

        if (language != Languages.Automatic && hearing?.Engine.Understands(language) == false)
        {
            advice.Add(choosesModels
                ? $"The speech recognition model {hearing.Entry.Id} does not know {Languages.NameOf(language)}, so {characterName} will misunderstand you. Choose another one on the Models screen."
                : $"The speech recognition does not know {Languages.NameOf(language)}, so {characterName} will misunderstand you. “Check this PC” in the settings can bring a better one.");
        }

        if (voice.UsesGpu && chat.ReducedFrom is { } wanted && chat.Fit.ContextSize is { } got)
        {
            var share = 100 * got / wanted;
            advice.Add(choosesModels
                ? $"The voice and the chat model {chat.Entry.Id} do not fit into the graphics memory together, so {characterName} remembers only about "
                    + $"{share}% as much of the conversation. A smaller chat model, or a voice that runs on the processor, leaves more room."
                : $"The graphics card has little free memory, so {characterName} remembers only about {share}% as much of the conversation. "
                    + "It helps to close other programs, such as games, and to start Sarunio again.");
        }

        return advice;
    }

    /// <summary>
    /// Whether a character sends pictures only when asked; see <see cref="PictureRequest"/>. The smallest chat models also
    /// send them in small talk, and are wrong too when they are asked about it.
    /// </summary>
    public static bool KnowsWhenToSendPictures(LoadedChatModel chat) =>
        chat.Shape is not { ParameterCount: > 0 } shape || shape.ParameterCount >= SmallestForPictures;

    /// <summary>In a scene: the voice model has fewer voices than there are characters.</summary>
    /// <param name="voiceModel">Null for someone who does not choose models.</param>
    public static string DescribeSameVoices(IReadOnlyList<string> characterNames, string? voiceModel) =>
        $"{Cast.Join(characterNames)} sound the same, because {(voiceModel is null ? "there are" : $"the voice model {voiceModel} has")} not enough voices for everyone here.";

    /// <param name="replies">For each recent reply, whether it had a tone of voice; the newest last.</param>
    public static bool ForgetsMoods(IReadOnlyList<bool> replies) =>
        replies.Count >= RecentReplies && replies.TakeLast(RecentReplies).Count(hadMood => !hadMood) >= ForgottenMoods;

    /// <param name="chatModel">Null for someone who does not choose models.</param>
    public static string DescribeForgottenMoods(string characterName, string? chatModel) => chatModel is null
        ? $"{characterName} mostly speaks in one tone, because the moods are often left out. A PC with a stronger graphics card does this better."
        : $"The chat model {chatModel} often leaves out the mood, so {characterName} mostly speaks in one tone. A larger chat model keeps to it better.";
}
