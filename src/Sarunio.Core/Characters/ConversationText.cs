using System.Globalization;
using System.Text;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Characters;

/// <summary>A conversation as a plain text file, for people and for any program.</summary>
internal static class ConversationText
{
    /// <param name="number">Tells conversations apart that ended in the same minute.</param>
    public static string FileName(DateTimeOffset lastSaidAt, long number) =>
        string.Create(CultureInfo.InvariantCulture, $"{lastSaidAt.LocalDateTime:yyyy-MM-dd HHmm} ({number}).txt");

    /// <param name="characterName">For what nobody is named for.</param>
    public static string Write(IEnumerable<(ChatMessage Message, DateTimeOffset SaidAt)> messages, string characterName, string userName)
    {
        var text = new StringBuilder();
        foreach (var (message, saidAt) in messages)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{(message.Role == ChatRole.User ? userName : message.By?.Name ?? characterName)}, {saidAt.LocalDateTime:yyyy-MM-dd HH:mm}")
                .AppendLine(message.Text).AppendLine();
        }

        return text.ToString();
    }
}
