using System.CommandLine;
using System.Globalization;
using Sarunio.Core;
using Sarunio.Core.Images;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Core.Setup;
using static Sarunio.Cli.Output;

namespace Sarunio.Cli;

/// <summary>The "models" commands: add, list, check, move and remove.</summary>
internal static class ModelsCommand
{
    private static readonly Option<string> DataOption = Commands.CreateDataOption();

    public static Command Create()
    {
        var files = new Argument<string[]>("files") { Description = "Model files, or folders to search.", Arity = ArgumentArity.OneOrMore };
        var role = new Option<ModelRole?>("--role") { Description = "What the model is for, when the file does not say." };
        var backend = new Option<string?>("--backend") { Description = "Id of the engine that should run it; see the backends command." };
        var add = new Command("add", "Add model files to the library. The files stay where they are.") { files, role, backend };
        add.SetSafeAction((result, ct) => AddAsync(Open(result), result.GetValue(files)!, result.GetValue(role), result.GetValue(backend), ct));

        var list = new Command("list", "List the models and whether each one fits right now.");
        list.SetSafeAction((result, ct) => ListAsync(Open(result), ct));

        var ids = new Argument<string[]>("ids") { Description = "Models to check as loaded together. Leave out to check each one alone.", Arity = ArgumentArity.ZeroOrMore };
        var context = new Option<int?>("--context") { Description = "Try this context size for chat models." };
        context.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int?>() is < 1)
            {
                result.AddError("The context size must be at least 1.");
            }
        });
        var check = new Command("check", "Show in detail how models fit into memory.") { ids, context };
        check.SetSafeAction((result, ct) => CheckAsync(Open(result), result.GetValue(ids)!, result.GetValue(context), ct));

        var id = new Argument<string>("id") { Description = "Model to remove." };
        var remove = new Command("remove", "Remove a model from the library. The file is not deleted.") { id };
        remove.SetSafeAction((result, ct) => RemoveAsync(Open(result), result.GetValue(id)!, ct));

        var isDryRun = new Option<bool>("--dry-run") { Description = "Only show what would be moved." };
        var move = new Command("move", "Bring the models the app has put elsewhere to the folder for models. Can be stopped at any time and started again.") { isDryRun };
        move.SetSafeAction((result, ct) => MoveAsync(Open(result), result.GetValue(isDryRun), ct));

        var used = new Command("used", "Say in plain words what the characters use, as the Models screen does for those who do not choose models.");
        used.SetSafeAction((result, ct) => ShowUsedAsync(Open(result), ct));

        var offered = new Command("offered", "List the models the app offers to talk, listen and speak, and how each would run on this PC. Downloads nothing.");
        offered.SetSafeAction((result, ct) => ShowOfferedAsync(Open(result), ct));

        var drawer = new Argument<string>("id") { Description = "Image model that should draw with it." };
        var addOn = new Argument<string>("file") { Description = "The LoRA file. It stays where it is." };
        var strength = new Option<double>("--strength") { Description = "1 is as its maker meant it, 0 is off.", DefaultValueFactory = _ => 1 };
        var words = new Option<string?>("--words") { Description = "Words that wake it up, as its maker says." };
        var isGone = new Option<bool>("--remove") { Description = "Draw without it again." };
        var lora = new Command("lora", "Draw with a LoRA, an add-on for an image model.") { drawer, addOn, strength, words, isGone };
        lora.SetSafeAction((result, ct) => ChangeAddOnAsync(Open(result), result.GetValue(drawer)!, Path.GetFullPath(result.GetValue(addOn)!), result.GetValue(strength), result.GetValue(words), result.GetValue(isGone), ct));

        return new Command("models", "Manage the Model Library.") { DataOption, add, list, used, offered, check, lora, move, remove };
    }

    private static string Open(ParseResult result) => Path.GetFullPath(result.GetValue(DataOption)!);

    private static async Task<int> ChangeAddOnAsync(string dataFolder, string id, string path, double strength, string? words, bool isGone, CancellationToken ct)
    {
        var library = await ModelLibrary.LoadAsync(dataFolder, BackendRegistry.Discover(AppContext.BaseDirectory), ct);
        var entry = library.Entries.FirstOrDefault(e => e.Id == id && e.Role == ModelRole.Image) ?? throw new ModelLibraryException($"There is no image model '{id}'. See: models list");
        var others = (entry.Settings.AddOns ?? []).Where(a => !string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!isGone)
        {
            var model = await ModelFileInspector.InspectAsync(entry.Source.Path!, ct);
            var file = await ModelFileInspector.InspectAsync(path, ct);
            if (ImageAddOns.FindProblem(model.Image?.Family ?? ImageModelFamily.Other, file) is { } problem)
            {
                throw new InvalidDataException(problem);
            }

            others.Add(new ImageAddOn(path) { Strength = strength, Words = words ?? file.AddOn?.Words });
        }

        await library.UpdateAsync(entry with { Settings = ImageAddOns.With(entry.Settings, others) }, ct);
        Console.WriteLine(isGone ? $"{entry.Id} draws without {Path.GetFileName(path)}." : $"{entry.Id} draws with {Path.GetFileName(path)}.");
        return 0;
    }

    private static async Task<int> AddAsync(string dataFolder, string[] paths, ModelRole? role, string? backendId, CancellationToken ct)
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(dataFolder, backends, ct);
        var budget = MemoryBudget.From(await Commands.DetectAsync(ct));
        var failed = 0;
        foreach (var path in paths.SelectMany(FindFiles))
        {
            try
            {
                var entry = await AddOneAsync(library, path, role, backendId, ct);
                var (load, problem) = await Commands.InspectAsync(entry, backends, null, ct);
                if (load is null)
                {
                    throw new InvalidDataException(problem);
                }

                var fit = FitEstimator.Estimate(load, budget);
                Console.Write($"Added {entry.Id}: {Name(entry.Role)}, {Gb(load.File.SizeBytes)}, ");
                WriteLevel(fit.Level);
                Console.WriteLine($" - {Explain(fit, load)}");
            }
            catch (Exception e) when (Commands.IsExpected(e))
            {
                failed++;
                WriteError($"Not added: {Path.GetFileName(path)}. {e.Message}");
                if (e is ModelChoiceNeededException needed)
                {
                    foreach (var choice in needed.Choices)
                    {
                        Console.Error.WriteLine($"  --backend {choice.Id,-17} {choice.DisplayName} ({Name(choice.Role)})");
                    }
                }
            }
        }

        return failed == 0 ? 0 : 1;
    }

    private static async Task<ModelEntry> AddOneAsync(ModelLibrary library, string path, ModelRole? role, string? backendId, CancellationToken ct)
    {
        try
        {
            return await library.AddAsync(path, role, backendId, ct);
        }
        catch (ModelChoiceNeededException e) when (!Console.IsInputRedirected)
        {
            Console.WriteLine($"{Path.GetFileName(path)}: {e.Message}");
            for (var i = 0; i < e.Choices.Count; i++)
            {
                Console.WriteLine($"  {i + 1}. {e.Choices[i].DisplayName} ({Name(e.Choices[i].Role)})");
            }

            Console.Write("Number: ");
            if (int.TryParse(Console.ReadLine(), out var number) && number >= 1 && number <= e.Choices.Count)
            {
                var choice = e.Choices[number - 1];
                return await library.AddAsync(path, choice.Role, choice.Id, ct);
            }

            throw;
        }
    }

    private static IEnumerable<string> FindFiles(string path) => !Directory.Exists(path)
        ? [path]
        : Directory.EnumerateFiles(path)
            .Where(f => ModelFileInspector.Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase);

    private static async Task<int> ShowUsedAsync(string dataFolder, CancellationToken ct)
    {
        var library = await ModelLibrary.LoadAsync(dataFolder, BackendRegistry.Discover(AppContext.BaseDirectory), ct);
        var used = ModelsInUse.List(library, await Profiles.LoadAsync(dataFolder, ct), await StarterCatalog.LoadAsync(AppFolders.Starter, ct));
        foreach (var model in used)
        {
            Console.WriteLine($"{model.Title,-14}{(model.SizeBytes > 0 ? Gb(model.SizeBytes) : "-"),-10}{model.Text}");
        }

        var settings = await AppSettings.LoadAsync(dataFolder, ct);
        Console.WriteLine();
        Console.WriteLine(settings.ChoosesModels ? "The app shows the full list, because \"I choose models myself\" is on." : "The app shows this list, because \"I choose models myself\" is off.");
        return used.All(m => m.Works) ? 0 : 1;
    }

    private static async Task<int> ShowOfferedAsync(string dataFolder, CancellationToken ct)
    {
        var library = await ModelLibrary.LoadAsync(dataFolder, BackendRegistry.Discover(AppContext.BaseDirectory), ct);
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, ct);
        var budget = MemoryBudget.ForSetup(await Commands.DetectAsync(ct));
        var language = (await AppSettings.LoadAsync(dataFolder, ct)).Language;
        foreach (var (title, model) in catalog.Groups.SelectMany(g => g.Models.Select((m, i) => (i == 0 ? g.Title : null, m))))
        {
            if (title is not null)
            {
                Console.WriteLine($"{title}:");
            }

            var part = StarterSetup.AsPart(model, catalog, budget, language);
            Console.WriteLine($"  {model.Name,-48}{Gb(model.SizeBytes),-10}{(StarterSetup.IsCovered(model, library) ? "Already there. " : "")}{part.What} {part.Why}");
        }

        return 0;
    }

    private static async Task<int> ListAsync(string dataFolder, CancellationToken ct)
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(dataFolder, backends, ct);
        if (library.Entries.Count == 0)
        {
            Console.WriteLine("The library is empty. Add a model with: models add <file>");
            return 0;
        }

        var budget = MemoryBudget.From(await Commands.DetectAsync(ct));
        var width = library.Entries.Max(e => e.Id.Length) + 2;
        Console.WriteLine($"{"ID".PadRight(width)}{"ROLE",-10}{"SIZE",-10}{"FIT ALONE",-11}MODEL");
        foreach (var entry in library.Entries)
        {
            var (load, problem) = await Commands.InspectAsync(entry, backends, null, ct);
            Console.Write($"{entry.Id.PadRight(width)}{Name(entry.Role),-10}");
            if (load is null)
            {
                Console.WriteLine($"{"-",-10}{"-",-11}{problem}");
                continue;
            }

            Console.Write($"{Gb(load.File.SizeBytes),-10}");
            WriteLevel(FitEstimator.Estimate(load, budget).Level, width: 11);
            Console.WriteLine(Describe(load.File));
        }

        Console.WriteLine();
        Console.WriteLine("To see whether models fit at the same time: models check <id> <id> ...");
        return 0;
    }

    private static async Task<int> CheckAsync(string dataFolder, string[] ids, int? context, CancellationToken ct)
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(dataFolder, backends, ct);
        var entries = ids.Length == 0
            ? library.Entries
            : [.. ids.Select(id => library.Find(id) ?? throw new ModelLibraryException($"There is no model '{id}' in the library. See: models list"))];

        var hardware = await Commands.DetectAsync(ct);
        var budget = MemoryBudget.From(hardware);
        Console.WriteLine(MemoryBudget.ChooseGpu(hardware) is { } gpu
            ? $"{gpu.Name}: {Gb(budget.GpuBytes)} usable for models ({Gb(MemoryBudget.GpuReserve(gpu))} kept in reserve)"
            : "No GPU with Vulkan or CUDA: models run on the processor");

        var loads = new List<(ModelEntry Entry, ModelLoad Load)>();
        foreach (var entry in entries)
        {
            var (load, problem) = await Commands.InspectAsync(entry, backends, context, ct);
            if (load is null)
            {
                Console.WriteLine();
                WriteError($"{entry.Id}: {problem}");
                continue;
            }

            loads.Add((entry, load));
        }

        var together = ids.Length > 1;
        var estimates = together
            ? FitEstimator.EstimateTogether([.. loads.Select(l => l.Load)], budget)
            : [.. loads.Select(l => FitEstimator.Estimate(l.Load, budget))];
        for (var i = 0; i < loads.Count; i++)
        {
            WriteDetails(loads[i].Entry, loads[i].Load, estimates[i]);
        }

        if (together && loads.Count > 0)
        {
            Console.WriteLine();
            Console.Write("Together: ");
            WriteLevel(estimates.Max(e => e.Level));
            Console.WriteLine($" - {Gb(estimates.Sum(e => e.GpuBytes))} of {Gb(budget.GpuBytes)} GPU memory, {Gb(estimates.Sum(e => e.RamBytes))} RAM");
        }

        return loads.Count == entries.Count ? 0 : 1;
    }

    private static async Task<int> RemoveAsync(string dataFolder, string id, CancellationToken ct)
    {
        var library = await ModelLibrary.LoadAsync(dataFolder, BackendRegistry.Discover(AppContext.BaseDirectory), ct);
        var profiles = await Profiles.LoadAsync(dataFolder, ct);
        if (profiles.Using(id) is { Count: > 0 } users)
        {
            throw new ModelLibraryException($"'{id}' is used by the profile {string.Join(", ", users.Select(p => p.Name))}. Change the profile first.");
        }

        if (!await library.RemoveAsync(id, ct))
        {
            throw new ModelLibraryException($"There is no model '{id}' in the library. See: models list");
        }

        Console.WriteLine($"Removed {id}. The model file was not deleted.");
        return 0;
    }

    private static async Task<int> MoveAsync(string dataFolder, bool isDryRun, CancellationToken ct)
    {
        var library = await ModelLibrary.LoadAsync(dataFolder, BackendRegistry.Discover(AppContext.BaseDirectory), ct);
        var folder = await ModelsFolder.LoadAsync(dataFolder, ct);
        var mover = new ModelMover(library, await StarterCatalog.LoadAsync(AppFolders.Starter, ct));
        var move = await mover.PlanAsync(folder, ct);
        Console.WriteLine($"Folder for models: {folder.FullPath}");
        if (move.ModelCount == 0)
        {
            Console.WriteLine("There is nothing to move.");
            return 0;
        }

        Console.WriteLine($"To move: {move.ModelCount} {(move.ModelCount == 1 ? "model" : "models")}, {Gb(move.TotalBytes)}, from {string.Join(" and ", move.Folders)}");
        if (isDryRun)
        {
            return 0;
        }

        var result = await mover.MoveAsync(folder, new MoveProgress(), ct);
        Console.WriteLine("Done.");
        foreach (var name in result.NameTaken)
        {
            WriteError($"This folder already has another file called {name}, so that model stays where it is.");
        }

        foreach (var path in result.InUse)
        {
            WriteError($"{path} is in use, so this old copy is deleted later.");
        }

        return result.NameTaken.Count == 0 ? 0 : 1;
    }

    /// <summary>Writes a line for each file, and one for each tenth of all.</summary>
    private sealed class MoveProgress : IProgress<SetupProgress>
    {
        private (string Name, long Tenth) _last;

        public void Report(SetupProgress value)
        {
            var now = (value.Name, value.TotalBytes == 0 ? 0 : value.DoneBytes * 10 / value.TotalBytes);
            if (now != _last)
            {
                _last = now;
                Console.WriteLine($"  {now.Item2 * 10,3} %  {value.Name}");
            }
        }
    }

    private static void WriteDetails(ModelEntry entry, ModelLoad load, FitEstimate fit)
    {
        Console.WriteLine();
        Console.Write($"{entry.Id}  ");
        WriteLevel(fit.Level);
        Console.WriteLine($" - {Explain(fit, load)}");
        Console.WriteLine($"  Model    {Name(entry.Role)}, {Describe(load.File)}, {Gb(load.File.SizeBytes)}, runs with {entry.Backend}");
        Console.WriteLine($"  Memory   {Gb(fit.GpuBytes)} GPU + {Gb(fit.RamBytes)} RAM");
        var conversation = fit.ContextBytes > 0 ? $", {Gb(fit.ContextBytes)} conversation" : "";
        Console.WriteLine($"  Parts    {Gb(fit.WeightBytes)} model{conversation}, {Gb(fit.WorkingBytes)} working space");
        if (load.File.Chat is { } chat)
        {
            var largest = fit.LargestGpuContext is { } limit ? $"up to {Number(limit)} fits entirely on the GPU" : "no context size fits entirely on the GPU";
            Console.WriteLine($"  Context  {Number(fit.ContextSize ?? 0)} tokens; {largest} (model limit {Number(chat.MaxContext)})");
            Console.WriteLine($"  Format   {(chat.HasTemplate ? "its own, from the chat template in the file" : $"{chat.Format?.Name}, because the file has no chat template")}");
            var habit = chat.Thinking switch { ThinkingHabit.Always => "always first", ThinkingHabit.Optional => "only when it is told to", _ => "not that its file says" };
            Console.WriteLine($"  Thinks   {habit}; {(load.Settings.ThinkingTokensFor(chat) is > 0 and var tokens ? $"gets {Number(tokens)} tokens for it" : "does not now")}");
        }

        if (load.File.Image is { } drawing)
        {
            var version = ImageVersions.Find(drawing, load.Settings, load.File.Path);
            var how = version.ReadsGuidance ? "read by the model" : version.Guidance > 1 ? "draws each step twice" : "none";
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  Draws    as {version.Name}: {version.Size} x {version.Size}, {version.Steps} steps, guidance {version.Guidance} ({how}), {version.Sampler}{(version.Schedule is { } schedule ? $" with {schedule}" : "")}"));
        }

        foreach (var addOn in load.Settings.AddOns ?? [])
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  LoRA     {Path.GetFileName(addOn.Path)}, strength {addOn.Strength}{(addOn.Words is { } words ? $", \"{words}\"" : "")}"));
        }

        if (load.File.Image is { } image && ImageCompanions.FindProblem(image, load.Settings, load.File.Path) is { } problem)
        {
            Console.WriteLine($"  Problem  {problem}");
        }
    }

    private static string Explain(FitEstimate fit, ModelLoad load) => fit switch
    {
        { Level: FitLevel.Red } => "will not load: not enough memory",
        { Level: FitLevel.Green } when !load.UsesGpu => "runs on the processor, as intended",
        { Level: FitLevel.Green } => "fits entirely on the GPU",
        { ExpertLayersInRam: > 0 } when fit.GpuLayers == fit.TotalLayers => $"on the GPU, except the experts of {fit.ExpertLayersInRam} of {fit.TotalLayers - 1} layers, which stay in RAM (somewhat slower)",
        { GpuLayers: > 0 } => $"{fit.GpuLayers} of {fit.TotalLayers} layers on the GPU, the rest on the processor (slower)",
        _ when load.File.Image is not null => "draws on the GPU, with the model in RAM (slower)",
        _ => "runs on the processor (slower)",
    };

    private static string Describe(ModelFileInfo file) =>
        string.Join(" ", new[] { file.Family, file.Quantization }.Where(s => s is not null).DefaultIfEmpty(file.Format.ToString()));
}
