using System.Text;
using System.Text.RegularExpressions;

namespace Sarunio.Backends.LlamaServer;

/// <summary>
/// The options a user adds to the command line of llama-server. Only those listed here are passed on: how a model is
/// loaded, and how it reads and writes. The server also has options that open it to the network, download files, run tools
/// or write conversations to the disk, and later versions may bring more of them. The app promises that none of that happens.
/// </summary>
internal static partial class EngineArguments
{
    private static readonly HashSet<string> Known =
    [
        // Where the parts of the model go.
        "-ot", "--override-tensor", "--moe-cache-mib", "--moe-cache-cpu-share", "-ncffn", "--n-cpu-ffn",
        "-dev", "--device", "-sm", "--split-mode", "-ts", "--tensor-split", "-mg", "--main-gpu",
        "-kvo", "--kv-offload", "-nkvo", "--no-kv-offload", "--op-offload", "--no-op-offload", "--repack", "-nr", "--no-repack", "--no-host",
        "-lm", "--load-mode", "-lzm", "--lazy-mode", "--numa", "--check-tensors",

        // How it computes.
        "-t", "--threads", "-tb", "--threads-batch", "-C", "--cpu-mask", "-Cr", "--cpu-range", "--cpu-strict", "--poll",
        "-Cb", "--cpu-mask-batch", "-Crb", "--cpu-range-batch", "--cpu-strict-batch", "--poll-batch",
        "-b", "--batch-size", "-ub", "--ubatch-size", "--warmup", "--no-warmup",

        // How it remembers what it has read.
        "--keep", "--swa-full", "-ctxcp", "--ctx-checkpoints", "--swa-checkpoints", "-cms", "--checkpoint-min-step", "-cram", "--cache-ram",
        "-kvu", "--kv-unified", "-no-kvu", "--no-kv-unified", "--context-shift", "--no-context-shift", "--cache-reuse",
        "--cache-prompt", "--no-cache-prompt", "--cache-idle-slots", "--no-cache-idle-slots",
        "--rope-scaling", "--rope-scale", "--rope-freq-base", "--rope-freq-scale",
        "--yarn-orig-ctx", "--yarn-ext-factor", "--yarn-attn-factor", "--yarn-beta-slow", "--yarn-beta-fast",

        // What is changed in it, from files on this PC.
        "--override-kv", "--lora", "--lora-scaled", "--control-vector", "--control-vector-scaled", "--control-vector-layer-range",

        // How a conversation is put to it.
        "--jinja", "--no-jinja", "--chat-template", "--chat-template-file", "--chat-template-kwargs", "--skip-chat-parsing", "--no-skip-chat-parsing",
        "--prefill-assistant", "--no-prefill-assistant", "-sp", "--special",
        "-rea", "--reasoning", "--reasoning-format", "--reasoning-effort", "--reasoning-budget-message", "--reasoning-preserve", "--no-reasoning-preserve",

        // How it picks words, beside the settings the app has itself.
        "--samplers", "--sampler-seq", "--sampling-seq", "-s", "--seed", "--top-nsigma", "--top-n-sigma", "--xtc-probability", "--xtc-threshold",
        "--typical", "--typical-p", "--repeat-last-n", "--presence-penalty", "--frequency-penalty",
        "--dry-base", "--dry-allowed-length", "--dry-penalty-last-n", "--dry-sequence-breaker", "--adaptive-target", "--adaptive-decay",
        "--dynatemp-range", "--dynatemp-exp", "--mirostat", "--mirostat-lr", "--mirostat-ent", "-l", "--logit-bias", "-bs", "--backend-sampling",

        // A second, small model that guesses ahead.
        "--spec-type", "--spec-draft-model", "-md", "--model-draft", "--spec-draft-ngl", "-ngld", "--gpu-layers-draft", "--n-gpu-layers-draft",
        "--spec-draft-device", "-devd", "--device-draft", "--spec-draft-n-max", "--spec-draft-n-min", "--spec-draft-p-min", "--draft-p-min",
        "--spec-draft-p-split", "--draft-p-split", "--spec-draft-type-k", "-ctkd", "--cache-type-k-draft", "--spec-draft-type-v", "-ctvd", "--cache-type-v-draft",
        "--spec-draft-threads", "-td", "--threads-draft", "--spec-draft-threads-batch", "-tbd", "--threads-batch-draft",
        "--spec-draft-override-tensor", "-otd", "--override-tensor-draft", "--spec-draft-cpu-moe", "-cmoed", "--cpu-moe-draft",
        "--spec-draft-n-cpu-moe", "--spec-draft-ncmoe", "-ncmoed", "--n-cpu-moe-draft",
        "--spec-ngram-mod-n-min", "--spec-ngram-mod-n-max", "--spec-ngram-mod-n-match",
        "--spec-ngram-simple-size-n", "--spec-ngram-simple-size-m", "--spec-ngram-simple-min-hits",
    ];

    /// <summary>What the app sets itself. A second value on the command line would do nothing, or make its memory estimate wrong.</summary>
    private static readonly Dictionary<string, string> OwnSettings = new()
    {
        ["-c"] = "Context size", ["--ctx-size"] = "Context size",
        ["-ngl"] = "Layers on the GPU", ["--gpu-layers"] = "Layers on the GPU", ["--n-gpu-layers"] = "Layers on the GPU",
        ["-ncmoe"] = "Layers with experts in RAM", ["--n-cpu-moe"] = "Layers with experts in RAM",
        ["-cmoe"] = "Layers with experts in RAM", ["--cpu-moe"] = "Layers with experts in RAM",
        ["-fa"] = "Flash attention", ["--flash-attn"] = "Flash attention",
        ["-ctk"] = "Conversation memory format", ["--cache-type-k"] = "Conversation memory format",
        ["-ctv"] = "Conversation memory format", ["--cache-type-v"] = "Conversation memory format",
        ["--reasoning-budget"] = "Thinking before an answer",
        ["-n"] = "Longest answer", ["--predict"] = "Longest answer", ["--n-predict"] = "Longest answer",
        ["--temp"] = "Temperature", ["--temperature"] = "Temperature",
        ["--repeat-penalty"] = "Repeat penalty",
        ["--dry-multiplier"] = "DRY",
        ["--min-p"] = "Min-p", ["--top-p"] = "Top-p", ["--top-k"] = "Top-k",
    };

    /// <summary>Takes the line apart as a command prompt would: spaces separate, and quotation marks keep a text with spaces together.</summary>
    /// <returns>The parts, and why they cannot be used; null when they can.</returns>
    public static (IReadOnlyList<string> Arguments, string? Problem) Read(string? line)
    {
        var parts = new List<string>();
        var part = new StringBuilder();
        var (isOpen, quote) = (false, '\0');
        foreach (var c in line ?? "")
        {
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                else
                {
                    part.Append(c);
                }
            }
            else if (c == '"' || (c == '\'' && !isOpen))
            {
                // An apostrophe inside a file name is no quotation mark.
                (quote, isOpen) = (c, true);
            }
            else if (!char.IsWhiteSpace(c))
            {
                part.Append(c);
                isOpen = true;
            }
            else if (isOpen)
            {
                parts.Add(part.ToString());
                part.Clear();
                isOpen = false;
            }
        }

        if (isOpen)
        {
            parts.Add(part.ToString());
        }

        return (parts, quote != '\0' ? "A quotation mark in the extra engine options is not closed." : parts.Select(Refuse).FirstOrDefault(p => p is not null)
            ?? (parts is [var first, ..] && !IsOption(first) ? $"The extra engine options have to begin with an option such as --chat-template-file, not with “{first}”." : null));
    }

    /// <summary>Whether the user set an option in the line, which then counts instead of what the app would choose.</summary>
    public static bool Sets(string? line, string name) => Read(line).Arguments.Any(a => a.Replace('_', '-') == name);

    private static bool IsOption(string part) => part.StartsWith('-') && !NegativeNumber().IsMatch(part);

    /// <summary>Wherever it stands: the server may read as an option what was meant as the value of another.</summary>
    private static string? Refuse(string part)
    {
        if (!IsOption(part))
        {
            return null;
        }

        // The server takes "--batch_size" for "--batch-size".
        var name = part.StartsWith("--", StringComparison.Ordinal) ? part.Replace('_', '-') : part;
        return Known.Contains(name) ? null
            : OwnSettings.TryGetValue(name, out var setting) ? $"The extra engine option “{part}” has a setting of its own here: {setting}."
            : $"The extra engine option “{part}” is not passed on. Sarunio takes those for loading the model and for how it writes, and none that could reach the network or save conversations.";
    }

    [GeneratedRegex(@"^-[\d.]")]
    private static partial Regex NegativeNumber();
}
