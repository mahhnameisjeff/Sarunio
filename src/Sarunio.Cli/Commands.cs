using System.CommandLine;
using Sarunio.Core;
using Sarunio.Core.Content;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using static Sarunio.Cli.Output;

namespace Sarunio.Cli;

/// <summary>What the commands have in common.</summary>
internal static class Commands
{
    public static Option<string> CreateDataOption() => new("--data")
    {
        Description = "Folder that holds the library and the characters.",
        DefaultValueFactory = _ => AppFolders.Data,
        Recursive = true,
    };

    /// <summary>The hardware, with every engine told to use the same graphics card: the one the app would choose by itself.</summary>
    public static async Task<HardwareInfo> DetectAsync(CancellationToken ct) => GraphicsCard.Use(await HardwareInfo.DetectAsync(ct), null);

    /// <summary>Asks for the hardware first, because an engine only learns which graphics card to use when it is loaded.</summary>
    /// <summary>The app keeps the limits of explicit talk while it speaks. Nothing here does, so the command line never uses an uncensored model.</summary>
    /// <exception cref="ModelLibraryException">It is one.</exception>
    public static ModelEntry Allow(ModelEntry entry) =>
        UncensoredModels.FindProblem(entry, isAllowed: false) is null ? entry : throw new ModelLibraryException($"'{entry.Id}' is an uncensored model. Only the app can use it.");

    public static async Task<ModelManager> CreateManagerAsync(BackendRegistry backends, CancellationToken ct)
    {
        var hardware = await DetectAsync(ct);
        return new ModelManager(backends, hardware.RefreshAsync);
    }

    /// <summary>Shows expected problems as plain messages instead of stack traces.</summary>
    public static void SetSafeAction(this Command command, Func<ParseResult, CancellationToken, Task<int>> action) =>
        command.SetAction(async (result, ct) =>
        {
            try
            {
                return await action(result, ct);
            }
            catch (Exception e) when (IsExpected(e))
            {
                WriteError(e.Message);
                return 1;
            }
        });

    public static bool IsExpected(Exception e) =>
        e is ModelLibraryException or EngineException or InvalidDataException or IOException or UnauthorizedAccessException;

    /// <summary>Reads the model's file again, because it may have been replaced or moved since it was added.</summary>
    public static async Task<(ModelLoad? Load, string? Problem)> InspectAsync(
        ModelEntry entry, BackendRegistry backends, int? context, CancellationToken ct)
    {
        if (!backends.TryGet(entry.Role, entry.Backend, out var backend))
        {
            return (null, $"the engine '{entry.Backend}' is not part of this version");
        }

        if (entry.Source.Path is not { } path || !File.Exists(path))
        {
            return (null, $"file not found: {entry.Source.Path}");
        }

        try
        {
            var file = await ModelFileInspector.InspectAsync(path, ct);
            if (file.Chat is { } chat && context > chat.MaxContext)
            {
                return (null, $"this model supports a context of up to {Number(chat.MaxContext)} tokens");
            }

            var settings = context is not null && file.Chat is not null ? entry.Settings with { ContextSize = context } : entry.Settings;
            return (new ModelLoad(file, settings, backend.UsesGpu), null);
        }
        catch (Exception e) when (IsExpected(e))
        {
            return (null, e.Message);
        }
    }
}
