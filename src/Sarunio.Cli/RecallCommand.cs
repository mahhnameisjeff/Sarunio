using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sarunio.Core;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Recall;
using static Sarunio.Cli.Output;

namespace Sarunio.Cli;

/// <summary>The "memory recall" command: what a character would recall by meaning before answering some words.</summary>
internal static class RecallCommand
{
    public static Command Create(Option<string> dataOption)
    {
        var character = new Argument<string>("character") { Description = "Id of the character; see: characters list" };
        var text = new Argument<string>("text") { Description = "What the user says." };
        var model = new Option<string?>("--model") { Description = "Id of the embedding model; see: models list" };
        var all = new Option<bool>("--all") { Description = "Also show the closest that are not close enough, with their scores." };
        var command = new Command("recall", "Show what a character recalls by meaning before answering, and why. Makes missing vectors first.")
        {
            character, text, model, all,
        };
        command.SetSafeAction((result, ct) => RunAsync(
            Path.GetFullPath(result.GetValue(dataOption)!), result.GetValue(character)!, result.GetValue(text)!, result.GetValue(model), result.GetValue(all), ct));
        return command;
    }

    /// <summary>The embedding model to use: the one asked for, else the profile's, else the first in the library; null when there is none.</summary>
    internal static async Task<ModelEntry?> ChooseAsync(string dataFolder, ModelLibrary library, string? wanted, CancellationToken ct)
    {
        if (wanted is not null)
        {
            return library.Find(wanted) switch
            {
                { Role: ModelRole.Embedding } found => found,
                null => throw new ModelLibraryException($"There is no model '{wanted}' in the library. See: models list"),
                var other => throw new ModelLibraryException($"'{other.Id}' is not an embedding model."),
            };
        }

        return TalkModels.ChooseEmbedding(library, await Profiles.LoadAsync(dataFolder, ct));
    }

    private static async Task<int> RunAsync(string dataFolder, string characterId, string text, string? modelId, bool all, CancellationToken ct)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var character = await new CharacterStore(dataFolder).LoadAsync(characterId, ct)
            ?? throw new InvalidDataException($"There is no character '{characterId}'. See: characters list");
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(dataFolder, backends, ct);
        var entry = await ChooseAsync(dataFolder, library, modelId, ct)
            ?? throw new ModelLibraryException("The library has no embedding model. Add one with: models add <file>");
        var userName = (await AppSettings.LoadAsync(dataFolder, ct)).UserName;

        await using var models = await Commands.CreateManagerAsync(backends, ct);
        var clock = Stopwatch.StartNew();
        Console.Write($"Loading {entry.Id} on the processor ... ");
        var loaded = await models.LoadEmbeddingAsync(entry, ct);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ready in {clock.Elapsed.TotalSeconds:F1} s"));

        var store = new ChatHistoryStore(dataFolder);
        var saved = await store.OpenAsync(character.Id, ct);
        var recall = loaded.CreateIndex(character, userName, saved.Id, store);
        recall.KeepsAll = all;
        clock.Restart();
        await recall.LoadAsync(ct);
        var (_, waiting) = recall.Count;
        Console.Write($"Making vectors for {waiting} passages that have none ... ");
        var made = await recall.IndexAsync(saved.Messages, saved.Memory, ct);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{made} made in {clock.Elapsed.TotalSeconds:F1} s; {recall.Count.Ready} texts can be recalled."));

        var reply = saved.Messages.LastOrDefault(m => m.Role == ChatRole.Assistant)?.Text;

        // Twice: the first time also warms up the engine, the second shows what a reply waits for.
        _ = await recall.FindAsync(text + " ", reply, saved.Messages.Count, saved.Memory, [], [], DateTimeOffset.Now, ct);
        clock.Restart();
        var hits = await recall.FindAsync(text, reply, saved.Messages.Count, saved.Memory, [], [], DateTimeOffset.Now, ct);
        var elapsed = clock.Elapsed;
        Console.WriteLine();
        foreach (var hit in hits.Take(all ? 12 : int.MaxValue))
        {
            Console.ForegroundColor = hit.Score >= recall.LastThreshold ? ConsoleColor.Green : ConsoleColor.DarkGray;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{hit.Score:F2} {hit.Kind.ToString().ToLowerInvariant()}, {hit.Origin}{(hit.SaidAt is null ? "" : ", " + RecallIndex.DescribeAge(hit.SaidAt, DateTimeOffset.Now))}"));
            Console.ResetColor();
            Console.WriteLine("     " + hit.Text.Replace("\n", "\n     ", StringComparison.Ordinal));
        }

        Console.WriteLine(hits.Count == 0 ? "Nothing is close enough." : "");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Finding took {elapsed.TotalMilliseconds:F0} ms, with the vector of the words{(reply is null ? "" : " and of the last reply")}. Recalled from {recall.LastThreshold:F2}. This model was measured to need {recall.Limits}; {recall.Count.Ready} texts were compared."));
        return 0;
    }
}
