using System.Text.RegularExpressions;

namespace Sarunio.Core.Models.Files;

/// <summary>
/// Finds out from a chat model's template whether it thinks before it answers. A template turns a conversation into the
/// text the model reads, and what it writes where the answer begins tells most: an opened thought makes the model think,
/// a closed one keeps it from it. Checked against the 86 templates that llama.cpp b13368 tests with.
/// </summary>
internal static partial class ThinkingReader
{
    /// <param name="template">Null when the file has none; llama.cpp then uses a plain one.</param>
    /// <param name="names">What the file calls itself. Models that only differ in whether they think often share a template.</param>
    public static ThinkingHabit Recognize(string? template, params string?[] names)
    {
        var text = template is null ? "" : Comments().Replace(template, "");

        // Some have no word for it. There the answer begins after the last message.
        var start = text.LastIndexOf("add_generation_prompt", StringComparison.Ordinal);
        start = start < 0 ? text.LastIndexOf("endfor", StringComparison.Ordinal) : start;
        var answer = start < 0 ? text : text[start..];

        if (ClosedThought().IsMatch(answer))
        {
            return ThinkingHabit.Optional;
        }

        if (OpenThought().IsMatch(answer))
        {
            return Switches().IsMatch(answer) ? ThinkingHabit.Optional : ThinkingHabit.Always;
        }

        // Here the model decides, from what it was told further up.
        return EnableSwitch().IsMatch(text) ? ThinkingHabit.Optional
            : Effort().IsMatch(text) ? NoEffort().IsMatch(text) ? ThinkingHabit.Optional : ThinkingHabit.Always
            : names.Any(n => n is not null && ThinkingName().IsMatch(n)) ? ThinkingHabit.Always
            : ThinkingHabit.None;
    }

    [GeneratedRegex(@"\{#.*?#\}", RegexOptions.Singleline)]
    private static partial Regex Comments();

    /// <summary>Such as "&lt;/think&gt;", "[/THINK]", "&lt;|END_THINKING|&gt;", a variable "think_end_token", or a channel that is closed at once.</summary>
    [GeneratedRegex(@"</[\w:|]*think|\[/think\]|end_thinking|thin\w*_end|end_of_thought|<channel\|>|<\|channel_end\|>|<\|think\|><\|end\|>", RegexOptions.IgnoreCase)]
    private static partial Regex ClosedThought();

    [GeneratedRegex(@"<[\w:|]*think[\w:|]*>|\[think\]|start_thinking|thin\w*_(begin|start)|begin_of_thought|<\|?channel(_start)?\|?>\s*(analysis|thought)|'think'|reasoning steps", RegexOptions.IgnoreCase)]
    private static partial Regex OpenThought();

    /// <summary>Variables the engine sets to false when a model shall not think.</summary>
    [GeneratedRegex(@"\b(enable_thinking|thinking|thinking_mode)\b")]
    private static partial Regex Switches();

    [GeneratedRegex(@"\benable_thinking\b")]
    private static partial Regex EnableSwitch();

    [GeneratedRegex(@"\breasoning_(effort|strength)\b")]
    private static partial Regex Effort();

    [GeneratedRegex(@"[""'](none|off|no_think)[""']")]
    private static partial Regex NoEffort();

    [GeneratedRegex(@"think|reason|\bR1\b|\bQwQ\b", RegexOptions.IgnoreCase)]
    private static partial Regex ThinkingName();
}
