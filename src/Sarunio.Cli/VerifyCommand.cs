using System.CommandLine;
using System.Text;
using Sarunio.Core;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;

namespace Sarunio.Cli;

/// <summary>The "verify" command: checks a combination of models, and records it when it passes.</summary>
internal static class VerifyCommand
{
    public static Command Create()
    {
        var chat = new Option<string?>("--chat") { Description = "Id of the chat model; default: the one of the profile in use." };
        var stt = new Option<string?>("--stt") { Description = "Id of the speech recognition model; default: the profile's." };
        var voice = new Option<string?>("--voice") { Description = "Id of the voice model; default: the profile's." };
        var record = new Option<bool>("--record") { Description = "Add the result to starter/verified-sets.json: verified when it passes, known not to work well when it does not." };
        var data = Commands.CreateDataOption();
        var command = new Command("verify", "Check that a chat model, a speech recognition model and a voice work well together.") { chat, stt, voice, record, data };
        command.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var folder = Path.GetFullPath(result.GetValue(data)!);
            var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
            var library = await ModelLibrary.LoadAsync(folder, backends, ct);
            var chosen = TalkModels.Choose(new Character { Id = "check", Name = "Check" }, library, await Profiles.LoadAsync(folder, ct));
            ModelEntry Pick(string? id, ModelRole role, ModelEntry fallback) => id is null ? fallback
                : library.Find(id) is { } entry && entry.Role == role ? entry : throw new ModelLibraryException($"There is no {role} model '{id}' in the library. See: models list");
            var set = new TalkModels(Pick(result.GetValue(stt), ModelRole.Stt, chosen.SpeechToText), Pick(result.GetValue(chat), ModelRole.Chat, chosen.Chat), Pick(result.GetValue(voice), ModelRole.Tts, chosen.Voice));
            Console.WriteLine($"Checking {set.Chat.Id} + {set.SpeechToText.Id} + {set.Voice.Id}");

            await using var models = await Commands.CreateManagerAsync(backends, ct);
            var steps = await CombinationCheck.RunAsync(models, set, new Progress<string>(step => Console.WriteLine($"  {step}…")), ct);
            foreach (var step in steps)
            {
                Console.ForegroundColor = step.Passed ? ConsoleColor.Green : ConsoleColor.Red;
                Console.Write(step.Passed ? "  passed " : "  FAILED ");
                Console.ResetColor();
                Console.WriteLine($"{step.Name}: {step.Detail}");
            }

            var passed = steps.All(s => s.Passed);
            Console.WriteLine(passed ? "The combination works." : "The combination does not work well enough to be verified.");
            if (result.GetValue(record))
            {
                var hardware = await Commands.DetectAsync(ct);
                await VerifiedSets.RecordAsync(AppFolders.Starter, new VerifiedSet
                {
                    Name = $"{set.Chat.Id}, {set.SpeechToText.Id}, {set.Voice.Id}",
                    Chat = ModelFingerprint.Of(set.Chat)!,
                    SpeechToText = ModelFingerprint.Of(set.SpeechToText)!,
                    Voice = ModelFingerprint.Of(set.Voice)!,
                    VerifiedOn = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    Gpu = MemoryBudget.ChooseGpu(hardware)?.Maker ?? "processor only",
                    Results = CombinationCheck.Summarize(steps),
                    Passed = passed,
                    Problems = CombinationCheck.Summarize([.. steps.Where(s => !s.Passed)]),
                }, ct);
                Console.WriteLine($"Recorded in {Path.Combine(AppFolders.Starter, "verified-sets.json")}");
            }

            return passed ? 0 : 1;
        });
        return command;
    }
}
