using System.CommandLine;
using System.Globalization;
using System.Text;
using Sarunio.Core;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;
using Sarunio.Core.Speech;

namespace Sarunio.Cli;

/// <summary>The "plan" command: what Setup would download for some answers, on this PC or another one. It downloads nothing.</summary>
internal static class PlanCommand
{
    public static Command Create()
    {
        var language = new Option<string>("--language") { Description = "What is spoken, as a two-letter code.", DefaultValueFactory = _ => "en" };
        language.Validators.Add(result =>
        {
            if (Languages.All.All(l => l.Code != result.GetValueOrDefault<string>()))
            {
                result.AddError("This language is not known. Use a two-letter code such as lv.");
            }
        });
        var pictures = new Option<bool>("--pictures") { Description = "Characters have faces, and scenes can be drawn." };
        var moods = new Option<bool>("--moods") { Description = "Voices with moods." };
        var gpu = new Option<double?>("--gpu-gb") { Description = "Plan for a graphics card with this much memory instead of this PC's; 0 for none." };
        var disk = new Option<double?>("--disk-gb") { Description = "Plan for this much free disk space." };
        var fresh = new Option<bool>("--fresh") { Description = "As if nothing was installed yet." };
        var data = Commands.CreateDataOption();
        var command = new Command("plan", "Show what Setup would download for some answers, and which of the models here it would use. Downloads nothing.") { language, pictures, moods, gpu, disk, fresh, data };
        command.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, ct);
            var hardware = await Commands.DetectAsync(ct);
            if (result.GetValue(gpu) is { } gb)
            {
                hardware = hardware with { Gpus = gb <= 0 ? [] : [new GpuInfo($"A graphics card with {gb:0.#} GB", 1, new Version(1, 3), null, (ulong)(gb * (1L << 30)), null)] };
            }

            var dataFolder = Path.GetFullPath(result.GetValue(data)!);
            var folder = await ModelsFolder.LoadAsync(dataFolder, ct);
            var state = SetupState.Fresh;
            IReadOnlyList<ModelEntry> usable = [];
            if (!result.GetValue(fresh))
            {
                var library = await ModelLibrary.LoadAsync(dataFolder, BackendRegistry.Discover(AppContext.BaseDirectory), ct);
                state = SetupState.Look(catalog, library, new PartInstaller(AppFolders.Root), folder.FullPath);
                usable = [.. library.Entries.Where(library.IsUsable)];
            }

            var planner = new SetupPlanner(catalog, hardware, state);
            var answers = new SetupAnswers(result.GetValue(language)!, result.GetValue(pictures), result.GetValue(moods));
            var problem = folder.FindProblem();
            var space = result.GetValue(disk) is { } diskGb ? FreeSpace.OnOneDrive((long)(diskGb * (1L << 30))) : problem is null ? FreeSpace.Look(folder.FullPath, AppFolders.Root) : null;
            var plan = planner.Plan(answers, space);
            Console.WriteLine($"{MemoryBudget.ChooseGpu(hardware)?.Name ?? "No graphics card that can help"}, {Languages.NameOf(answers.Language)}");
            Console.WriteLine($"  {"Folder for models",-26}{folder.FullPath}{(space?.Models.FreeBytes is { } free ? $", {Gb(free)} free" : "")}");
            foreach (var remark in new[]
            {
                problem,
                answers.WantsPictures && planner.ExplainNoPictures() is { } noPictures ? $"No pictures: {noPictures}" : null,
                answers.WantsMoods && planner.ExplainNoMoods(answers.Language) is { } noMoods ? $"No moods: {noMoods}" : null,
                plan.VoiceProblem,
            }.OfType<string>())
            {
                Console.WriteLine($"  ! {remark}");
            }

            foreach (var item in plan.Items)
            {
                Console.WriteLine($"  {item.Title,-26}{(item.SizeBytes == 0 ? "is here" : Gb(item.SizeBytes)),8}  {item.Text}");
            }

            Console.WriteLine(plan.Items.Count == 0 ? "  Nothing has to be downloaded." : $"  {"Download",-26}{Gb(StarterSetup.SizeOf(plan.Models, plan.Parts, state.Files)),8}  {string.Join(", ", plan.Models.Select(m => m.Name).Concat(plan.Parts.Where(p => !p.IsOnlyModels).Select(p => p.Name)))}");
            if (state.MissingRoles.Count == 0)
            {
                // What Setup's own profile gets at the next start; a profile of the user stays as it is.
                var chosen = planner.Choose(answers, usable, []);
                Console.WriteLine($"  {"Best of what is here",-26}{string.Join(", ", chosen.Select(e => e.Id))}");
                var better = planner.Plan(answers, space, [.. chosen.Select(e => e.Role)]).Items.Where(i => i.Role is ModelRole.Chat or ModelRole.Stt).ToList();
                Console.WriteLine(better.Count == 0 ? "  Nothing suits this PC better."
                    : $"  {"Suits this PC better",-26}{string.Join(", ", better.Select(i => $"{string.Join(", ", i.Ids)} ({(i.SizeBytes == 0 ? "is here" : Gb(i.SizeBytes))})"))}");
            }

            return 0;
        });
        return command;
    }

    private static string Gb(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):F2} GB");
}
