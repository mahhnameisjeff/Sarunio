using System.CommandLine;
using System.Text;
using Sarunio.Core;
using Sarunio.Core.Characters;

namespace Sarunio.Cli;

/// <summary>The "memory" commands: what characters know about the user from earlier conversations.</summary>
internal static class MemoryCommand
{
    private static readonly Option<string> DataOption = Commands.CreateDataOption();

    public static Command Create()
    {
        var character = new Argument<string>("character") { Description = "Id of the character; see: characters list" };
        var list = new Command("list", "List what a character remembers and feels about you.") { character };
        list.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var data = Folder(result);
            var id = result.GetValue(character)!;
            var pinned = await new ChatHistoryStore(data).LoadPinnedAsync(id, ct);
            IReadOnlyList<string> facts = [.. pinned, .. await new ChatHistoryStore(data).LoadMemoryAsync(id, ct)];
            var name = (await new CharacterStore(data).LoadAsync(id, ct))?.Name ?? id;
            var userName = (await AppSettings.LoadAsync(data, ct)).UserName;
            for (var i = 0; i < facts.Count; i++)
            {
                Console.WriteLine($"- {LastingMemory.Show(facts[i], name, userName)}{(i < pinned.Count ? "  (never forgotten)" : "")}");
            }

            Console.WriteLine(facts.Count == 0 ? $"{name} remembers nothing from earlier conversations." : $"{facts.Count} in all.");
            var relationship = await new ChatHistoryStore(data).LoadRelationshipAsync(id, ct);
            Console.WriteLine(relationship.IsNone
                ? $"{name} has no feelings about you yet."
                : $"Feels: {relationship.LevelName}. {relationship.Describe(name, userName)}".TrimEnd());
            return 0;
        });

        var one = new Argument<string?>("character") { Description = "Id of the character. Leave out for all of them.", Arity = ArgumentArity.ZeroOrOne };
        var clear = new Command("clear", "Let one character, or all of them, forget you. The conversations stay.") { one };
        clear.SetSafeAction(async (result, ct) =>
        {
            await new ChatHistoryStore(Folder(result)).ClearMemoryAsync(result.GetValue(one), ct);
            Console.WriteLine(result.GetValue(one) is { } id ? $"{id} has forgotten you." : "Every character has forgotten you.");
            return 0;
        });
        return new Command("memory", "Manage what characters remember about you.") { DataOption, list, clear, RecallCommand.Create(DataOption) };
    }

    private static string Folder(ParseResult result) => Path.GetFullPath(result.GetValue(DataOption)!);
}
