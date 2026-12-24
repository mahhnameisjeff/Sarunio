using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using static Sarunio.Cli.Output;

namespace Sarunio.Cli;

/// <summary>
/// The "soak" command: a long scripted conversation with a real chat model. Facts are mentioned early and asked for
/// much later, when only the summary still has them.
/// </summary>
internal static class SoakCommand
{
    private static readonly (int Turn, string Text)[] Facts =
    [
        (3, "Listen, this matters: my sister Liene is locked up in the old lighthouse."),
        (6, "I promise you this: I will pay you forty silver coins on the night of the full moon."),
    ];

    /// <summary>A question, and words of which one must be in the answer.</summary>
    private static readonly (string Question, string[] Expected)[] Questions =
    [
        ("Do you remember my sister's name, and where she is locked up?", ["Liene", "lighthouse"]),
        ("How much silver did I promise you, and when will I pay?", ["forty", "40", "full moon"]),
        ("Remind me, what is your name?", []),
    ];

    private static readonly string[] SmallTalk =
    [
        "What do you think of this weather?", "Have you eaten today?", "Who was that person who just walked past?", "Tell me about the worst night of your life.",
        "What would you do with a hundred gold coins?", "Do you trust anyone in this town?", "I heard a strange noise outside just now.", "What are you drinking?",
        "Have you ever been in love?", "Teach me a trick of your trade.", "What scares you the most?", "Is there a good place to sleep around here?",
        "Tell me a rumour I have not heard.", "Do you ever think about leaving this place?", "What was your childhood like?", "Who taught you what you know?",
        "I do not like the look of those guards.", "Do you have a knife I could borrow?", "What is the best lie you ever told?", "Would you help a stranger for free?",
        "Tell me about the sea.", "What do people here say about me?", "Are you always this careful?", "What will you do tomorrow?",
        "Have you ever been caught?", "I am tired. Say something to cheer me up.", "What is the most valuable thing you own?",
    ];

    public static Command Create()
    {
        var character = new Argument<string?>("character") { Description = "Character to talk to. Leave out when there is only one.", Arity = ArgumentArity.ZeroOrOne };
        var turns = new Option<int>("--turns") { Description = "How many times the user speaks.", DefaultValueFactory = _ => 200 };
        var model = new Option<string?>("--model") { Description = "Id of the chat model; see: models list" };
        var context = new Option<int?>("--context") { Description = "Context size, instead of the model's own setting. A smaller one is summarised more often." };
        var data = Commands.CreateDataOption();
        var soak = new Command("soak", "Hold a long scripted conversation and check that nothing overflows or is forgotten.") { character, turns, model, context, data };
        soak.SetSafeAction((result, ct) => RunAsync(Path.GetFullPath(result.GetValue(data)!), result.GetValue(character), result.GetValue(turns),
            result.GetValue(model), result.GetValue(context), ct));
        return soak;
    }

    private static async Task<int> RunAsync(string dataFolder, string? characterId, int turns, string? modelId, int? context, CancellationToken ct)
    {
        const string userName = "Traveler";
        Console.OutputEncoding = Encoding.UTF8;
        var character = await ChatCommand.LoadCharacterAsync(new CharacterStore(dataFolder), characterId, ct);
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var entry = await ChatCommand.ChooseModelAsync(await ModelLibrary.LoadAsync(dataFolder, backends, ct), backends, modelId ?? character.ModelOverrides.Chat, ct);
        entry = context is null ? entry : entry with { Settings = entry.Settings with { ContextSize = context } };
        await using var models = await Commands.CreateManagerAsync(backends, ct);
        var loaded = await models.LoadChatAsync(entry, ct);
        var size = loaded.Fit.ContextSize ?? FitEstimator.DefaultContextSize;
        var sampler = entry.Sampler ?? new SamplerSettings();
        Console.WriteLine($"{character.Name} with {entry.Id}, context {Number(size)}, {turns} turns");

        var memory = new ConversationMemory(character, userName, loaded.Engine, sampler, size, loaded.ThinkingTokens);
        if (PromptBuilder.Greeting(character, userName) is { } greeting)
        {
            await memory.AddAsync(greeting, ct);
        }

        var waits = new List<double>();
        var (largest, summaries, missed) = (0, 0, 0);
        for (var turn = 1; turn <= turns; turn++)
        {
            // Halfway and at the end; the last turns are the questions.
            var question = turn > turns - Questions.Length ? turn - (turns - Questions.Length) - 1 : turn >= turns / 2 && turn < (turns / 2) + Questions.Length ? turn - (turns / 2) : -1;
            var line = question >= 0 ? Questions[question].Question : Facts.FirstOrDefault(f => f.Turn == turn).Text ?? SmallTalk[turn % SmallTalk.Length];
            await memory.AddAsync(new ChatMessage(ChatRole.User, line), ct);
            var clock = Stopwatch.StartNew();
            var prompt = await memory.BuildPromptAsync(ct);
            largest = Math.Max(largest, memory.PromptTokens);
            var reply = new StringBuilder();
            await foreach (var piece in loaded.Engine.StreamReplyAsync(prompt, KnownNames.Protect(sampler, prompt, memory.Names), ct))
            {
                if (reply.Length == 0)
                {
                    waits.Add(clock.Elapsed.TotalSeconds);
                }

                reply.Append(piece);
            }

            var text = reply.ToString().Trim();
            if (text.Length > 0)
            {
                await memory.AddAsync(new ChatMessage(ChatRole.Assistant, text), ct);
            }

            if (question >= 0 || turn % 25 == 0)
            {
                Console.WriteLine($"\n[{turn}, prompt {Number(memory.PromptTokens)} tokens]\n  {userName}: {line}\n  {character.Name}: {text}");
            }

            if (question >= 0 && Questions[question].Expected is { Length: > 0 } expected && !expected.Any(e => text.Contains(e, StringComparison.OrdinalIgnoreCase)))
            {
                missed++;
                WriteError("  The answer lacks what was said before.");
            }

            var before = memory.SummarizedCount;
            memory.Tidy();
            clock.Restart();
            await memory.WaitForTidyingAsync(ct);
            if (memory.SummarizedCount > before)
            {
                summaries++;
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"\n[{turn}, summarised {memory.SummarizedCount - before} messages in {clock.Elapsed.TotalSeconds:F1} s]\n  {memory.Notes.ToString().Replace("\n", "\n  ")}"));
            }
        }

        waits.Sort();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"\n{turns} turns, largest prompt {largest:N0} of {size:N0} tokens, {summaries} summaries, {missed} facts forgotten, first word after {waits.ElementAtOrDefault(waits.Count / 2):F2} s (slowest {waits.LastOrDefault():F2} s)"));
        return missed == 0 ? 0 : 1;
    }
}
