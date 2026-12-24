using System.CommandLine;
using System.Globalization;
using System.Text;
using Sarunio.Core.Characters;

namespace Sarunio.Cli;

/// <summary>The "conversations" commands: what the app remembers of earlier talks.</summary>
internal static class ConversationsCommand
{
    private const int MostShown = 60;

    private static readonly Option<string> DataOption = Commands.CreateDataOption();

    public static Command Create()
    {
        var character = new Argument<string>("character") { Description = "Id of the character or the scene; see: characters list, conversations scenes" };
        var id = new Argument<long>("id") { Description = "Number of the conversation; see: conversations list" };

        var list = new Command("list", "List a character's conversations, latest first.") { character };
        list.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var conversations = await Open(result).ListAsync(result.GetValue(character)!, ct);
            foreach (var c in conversations)
            {
                var words = c.FirstWords.ReplaceLineEndings(" ");
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{(c.IsCurrent ? "*" : " ")} {c.Id,4}  {c.LastSaidAt.ToLocalTime():yyyy-MM-dd HH:mm}  {c.MessageCount,4} messages  {(words.Length > MostShown ? words[..MostShown] + "…" : words)}"));
            }

            Console.WriteLine(conversations.Count > 0 ? "* is the one the character goes on with." : "There are no conversations with this character.");
            return 0;
        });

        var last = new Option<int>("--last") { Description = "How many of the newest messages to show.", DefaultValueFactory = _ => 10 };
        var show = new Command("show", "Show the newest messages of the conversation a character goes on with, and when they were said.") { character, last };
        show.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var conversation = await Open(result).OpenAsync(result.GetValue(character)!, ct);
            var first = Math.Max(0, conversation.Messages.Count - Math.Max(1, result.GetValue(last)));
            for (var i = first; i < conversation.Messages.Count; i++)
            {
                var time = i < conversation.SaidAt.Count && conversation.SaidAt[i] is { } said
                    ? Core.Reading.FormatTime(said, DateTimeOffset.Now, CultureInfo.CurrentCulture) : "?";
                var words = conversation.Messages[i].Text.ReplaceLineEndings(" ");
                Console.WriteLine($"{time,-16} {conversation.Messages[i].By?.Name ?? conversation.Messages[i].Role.ToString(),-9} {(words.Length > MostShown ? words[..MostShown] + "…" : words)}");
            }

            Console.WriteLine($"Conversation {conversation.Id}: {conversation.Messages.Count} messages.");
            return 0;
        });

        var open = new Command("open", "Let a character go on with an earlier conversation.") { character, id };
        open.SetSafeAction(async (result, ct) =>
        {
            await Open(result).ReopenAsync(result.GetValue(character)!, result.GetValue(id), ct);
            Console.WriteLine($"{result.GetValue(character)} goes on with conversation {result.GetValue(id)}.");
            return 0;
        });

        var scenes = new Command("scenes", "List the scenes with several characters.");
        scenes.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var all = await Open(result).ListScenesAsync(ct);
            foreach (var scene in all)
            {
                Console.WriteLine($"{scene.Id}  {(scene.Name.Length > 0 ? scene.Name + ": " : "")}{string.Join(", ", scene.CharacterIds)}");
            }

            Console.WriteLine(all.Count > 0 ? $"{all.Count} scenes." : "There are no scenes.");
            return 0;
        });

        var delete = new Command("delete", "Delete a conversation for good.") { character, id };
        delete.SetSafeAction(async (result, ct) =>
        {
            if (!await Open(result).DeleteAsync(result.GetValue(character)!, result.GetValue(id), ct))
            {
                throw new IOException($"{result.GetValue(character)} has no conversation {result.GetValue(id)}.");
            }

            Console.WriteLine($"Deleted conversation {result.GetValue(id)}.");
            return 0;
        });
        return new Command("conversations", "Manage the saved conversations.") { DataOption, list, show, open, scenes, delete };
    }

    private static ChatHistoryStore Open(ParseResult result) => new(Path.GetFullPath(result.GetValue(DataOption)!));
}
