using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Sarunio.Core.Models;

/// <summary>
/// A model that was loaded since the app was started, and how fast it was. Says what kind of model it is, not what its file
/// is called.
/// </summary>
/// <param name="model">For example "qwen35 Q5_K_M, 6.1 GB".</param>
/// <param name="place">Where it runs, for example "on the processor".</param>
public sealed class ModelRun(ModelRole role, string model, string place)
{
    /// <summary>Enough for a fair middle value, and what is slow only at the beginning drops out.</summary>
    private const int MostMeasurements = 50;

    /// <summary>Of an answer with fewer pieces, chance decides how fast it was.</summary>
    private const int FewestPieces = 10;

    private readonly Lock _writing = new();
    private readonly Queue<double> _loads = new();
    private readonly Queue<double> _waits = new();
    private readonly Queue<double> _rates = new();
    private string? _problem;

    public ModelRole Role => role;

    public string Model => model;

    public string Place => place;

    internal void Loaded(TimeSpan time) => Add(_loads, time.TotalSeconds);

    internal void Failed(string problem)
    {
        lock (_writing)
        {
            _problem = PrivateWords.Remove(problem);
        }
    }

    /// <summary>The chat model answered.</summary>
    /// <param name="wait">Until the first piece.</param>
    /// <param name="writing">From the first piece to the last.</param>
    internal void Answered(TimeSpan wait, int pieces, TimeSpan writing)
    {
        Add(_waits, wait.TotalSeconds);
        if (pieces >= FewestPieces && writing > TimeSpan.Zero)
        {
            Add(_rates, (pieces - 1) / writing.TotalSeconds);
        }
    }

    /// <summary>Speech was understood, or made.</summary>
    internal void Handled(TimeSpan sound, TimeSpan time)
    {
        if (time > TimeSpan.Zero)
        {
            Add(_rates, sound / time);
        }
    }

    internal void Drew(TimeSpan time) => Add(_waits, time.TotalSeconds);

    /// <summary>What was measured, in one line; the middle value of each.</summary>
    public string Describe()
    {
        lock (_writing)
        {
            var parts = new List<string>();
            void Say(Queue<double> values, Func<double, FormattableString> text)
            {
                if (values.Count > 0)
                {
                    parts.Add(FormattableString.Invariant(text(values.Order().ElementAt(values.Count / 2))));
                }
            }

            Say(_loads, s => $"loaded in {s:F1} s");
            Say(_waits, s => Role == ModelRole.Image ? (FormattableString)$"a picture in {s:F0} s" : $"first word after {s:F2} s");
            Say(_rates, r => Role == ModelRole.Chat ? (FormattableString)$"writes {r:F0} tokens per second" : $"{r:F1} s of speech per second");
            if (Math.Max(_waits.Count, _rates.Count) is > 0 and var times)
            {
                parts.Add($"measured {times} {(times == 1 ? "time" : "times")}");
            }

            if (_problem is not null)
            {
                parts.Add($"did not load: {_problem}");
            }

            return parts.Count > 0 ? string.Join("; ", parts) : "nothing measured";
        }
    }

    private void Add(Queue<double> values, double value)
    {
        lock (_writing)
        {
            values.Enqueue(value);
            if (values.Count > MostMeasurements)
            {
                values.Dequeue();
            }
        }
    }
}

/// <param name="What">For example "The chat engine (cuda) did not start".</param>
public sealed record EngineProblem(DateTimeOffset Time, string What, IReadOnlyList<string> Log);

/// <summary>Something the user had to wait for.</summary>
/// <param name="What">For example "The microphone delivered nothing for 3.1 s". Holds only times.</param>
public sealed record LongWait(DateTimeOffset Time, string What);

/// <summary>
/// How the models ran since the app was started, for <see cref="Setup.PcReport"/>. Always on, because it holds only times and
/// kinds of models: nothing that was said, no names and no folders. Stays in memory.
/// </summary>
public static partial class RunNotes
{
    private const int MostRuns = 20;
    private const int MostProblems = 5;
    private const int MostWaits = 20;
    private const int MostLines = 12;
    private const int LongestLine = 300;

    private static readonly Lock Writing = new();
    private static readonly List<ModelRun> Runs = [];
    private static readonly List<EngineProblem> Problems = [];
    private static readonly List<LongWait> Waits = [];

    /// <summary>The notes about a model that is about to be loaded. The same model in the same place goes on with those it has.</summary>
    internal static ModelRun Start(ModelRole role, string model, string place)
    {
        lock (Writing)
        {
            var run = Runs.Find(r => (r.Role, r.Model, r.Place) == (role, model, place)) ?? new ModelRun(role, model, place);
            Runs.Remove(run);
            Runs.Add(run);
            if (Runs.Count > MostRuns)
            {
                Runs.RemoveAt(0);
            }

            return run;
        }
    }

    /// <summary>An engine did not start. Nothing was said to it yet, so its log is about itself and the model.</summary>
    public static void AddFailedStart(string engine, IReadOnlyList<string> log)
    {
        var lines = log.Where(l => Serious().IsMatch(l)).ToList();
        Add($"{engine} did not start", lines.Count > 0 ? lines : log);
    }

    /// <summary>
    /// An engine ended by itself, maybe in the middle of a conversation. Its log may repeat what a model wrote, so only the
    /// lines that come from the driver and the calculation are taken.
    /// </summary>
    public static void AddBreakdown(string engine, IReadOnlyList<string> log) => Add($"{engine} ended by itself", log.Where(l => FromDriver().IsMatch(Clean(l))));

    /// <summary>The user had to wait. Kept without the debug log too, because nobody turns that on before something goes wrong.</summary>
    /// <param name="what">Only times and steps: nothing that was said and no names, not even of a headset.</param>
    public static void AddWait(string what)
    {
        lock (Writing)
        {
            Waits.Add(new LongWait(DateTimeOffset.Now, what));
            if (Waits.Count > MostWaits)
            {
                Waits.RemoveAt(0);
            }
        }
    }

    /// <returns>Oldest first.</returns>
    public static (IReadOnlyList<ModelRun> Runs, IReadOnlyList<EngineProblem> Problems, IReadOnlyList<LongWait> Waits) Read()
    {
        lock (Writing)
        {
            return ([.. Runs], [.. Problems], [.. Waits]);
        }
    }

    /// <summary>The kind and size of a model, without its name.</summary>
    internal static string Describe(ModelFileInfo file) =>
        $"{string.Join(' ', new[] { file.Family, file.Quantization }.OfType<string>().DefaultIfEmpty(file.Format.ToString()))}, {Size(file.SizeBytes)}";

    internal static string Size(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):F1} GB");

    private static void Add(string what, IEnumerable<string> log)
    {
        var problem = new EngineProblem(DateTimeOffset.Now, what, [.. log.Select(Clean).Where(l => l.Length > 0).Distinct().TakeLast(MostLines)]);
        lock (Writing)
        {
            Problems.Add(problem);
            if (Problems.Count > MostProblems)
            {
                Problems.RemoveAt(0);
            }
        }
    }

    private static string Clean(string line)
    {
        line = PrivateWords.Remove(Time().Replace(line, "").Trim());
        return line.Length > LongestLine ? $"{line[..LongestLine]}…" : line;
    }

    /// <summary>What llama-server puts before each line, such as "0.00.094.710 ".</summary>
    [GeneratedRegex(@"^\d+(?:\.\d+)+\s+")]
    private static partial Regex Time();

    [GeneratedRegex(@"^\d+(?:\.\d+)+\s+[WE]\s|error|fail|unable|could ?n.t|cannot|exception|assert|not found|missing", RegexOptions.IgnoreCase)]
    private static partial Regex Serious();

    [GeneratedRegex(@"^(?:[IWE] \s*)?(?:ggml_\w+:|[\w.-]+\.(?:cpp|cuh?|cc?|hpp|h):\d+: |vk::|CUDA error)")]
    private static partial Regex FromDriver();
}
