using Sarunio.Core.Models;

namespace Sarunio.Core;

/// <summary>A problem that can also be told to someone who leaves the models to the app; see <see cref="AppSettings.ChoosesModels"/>.</summary>
public interface IPlainProblem
{
    /// <summary>The message without names of models and the words of the trade; null when it has none.</summary>
    string? Plain { get; }
}

/// <summary>What models do, in words for someone who does not know what a model is.</summary>
public static class PlainWords
{
    /// <summary>Problems with a message for the user, as opposed to mistakes in the app.</summary>
    public static bool IsExpected(Exception e) =>
        e is EngineException or ModelLibraryException or Characters.SceneException or InvalidDataException or IOException or UnauthorizedAccessException;

    /// <summary>The message that suits the user.</summary>
    /// <param name="choosesModels">See <see cref="AppSettings.ChoosesModels"/>.</param>
    public static string Describe(Exception problem, bool choosesModels) =>
        !choosesModels && problem is IPlainProblem { Plain: { } plain } ? plain : problem.Message;

    /// <summary>For a heading.</summary>
    public static string TitleOf(ModelRole role) => role switch
    {
        ModelRole.Chat => "Conversation",
        ModelRole.Stt => "Hearing",
        ModelRole.Tts => "Voice",
        ModelRole.Image => "Pictures",
        ModelRole.Embedding => "Remembering",
        _ => "Listening",
    };

    public static string NoMemoryFor(ModelRole role) => $"There is not enough free memory for {JobOf(role)}. Close other programs, such as games, and try again.";

    public static string NoFileFor(ModelRole role) => $"A file for {JobOf(role)} is missing. “Check this PC” in Settings can bring it back.";

    public static string NoEngineFor(ModelRole role) => $"The file for {JobOf(role)} does not work with this version of the app. “Check this PC” in Settings can bring another one.";

    public static string NoPartFor(ModelRole role) => $"An optional part for {JobOf(role)} is missing. Add it on the Settings screen.";

    /// <summary>To follow "for".</summary>
    private static string JobOf(ModelRole role) => role switch
    {
        ModelRole.Chat => "the conversation",
        ModelRole.Stt => "understanding your voice",
        ModelRole.Tts => "the voice",
        ModelRole.Image => "drawing",
        ModelRole.Embedding => "remembering",
        _ => "listening",
    };
}
