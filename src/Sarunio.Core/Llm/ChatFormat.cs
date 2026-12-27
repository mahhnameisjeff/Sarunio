using System.Text.RegularExpressions;

namespace Sarunio.Core.Llm;

/// <summary>
/// How a conversation is written for a chat model. A file normally says it itself, in its chat template. Many older models
/// and merges say nothing, and the engine then writes for them as for ChatML. A model that has never seen
/// "&lt;|im_end|&gt;" reads it letter by letter, copies it into its answers, and does not know when to stop.
/// </summary>
/// <param name="Name">What people call it, for example "Alpaca".</param>
/// <param name="Template">As a Jinja template, which is what the engine takes.</param>
public sealed partial record ChatFormat(string Name, string Template)
{
    private const string Loop = "{% for m in messages %}";
    private const string Answer = "{% endfor %}{% if add_generation_prompt %}";

    /// <summary>For formats without a place for instructions: they go before the user's first words.</summary>
    private const string LoopWithoutSystem = "{% set ns = namespace(before='') %}{% for m in messages %}{% if m['role'] == 'system' %}{% set ns.before = m['content'] | trim + '\\n\\n' %}{% else %}";

    private static readonly ChatFormat Alpaca = new("Alpaca",
        Loop + "{% if m['role'] == 'system' %}{{ m['content'] | trim + '\\n\\n' }}{% elif m['role'] == 'user' %}{{ '### Instruction:\\n' + m['content'] | trim + '\\n\\n' }}"
        + "{% else %}{{ '### Response:\\n' + m['content'] | trim + eos_token + '\\n\\n' }}{% endif %}" + Answer + "{{ '### Response:\\n' }}{% endif %}");

    private static readonly ChatFormat Vicuna = new("Vicuna",
        Loop + "{% if m['role'] == 'system' %}{{ m['content'] | trim + '\\n\\n' }}{% elif m['role'] == 'user' %}{{ 'USER: ' + m['content'] | trim + '\\n' }}"
        + "{% else %}{{ 'ASSISTANT: ' + m['content'] | trim + eos_token + '\\n' }}{% endif %}" + Answer + "{{ 'ASSISTANT:' }}{% endif %}");

    private static readonly ChatFormat Llama2 = new("Llama 2",
        "{% set ns = namespace(before='') %}" + Loop + "{% if m['role'] == 'system' %}{% set ns.before = '<<SYS>>\\n' + m['content'] | trim + '\\n<</SYS>>\\n\\n' %}"
        + "{% elif m['role'] == 'user' %}{{ '[INST] ' + ns.before + m['content'] | trim + ' [/INST]' }}{% set ns.before = '' %}{% else %}{{ ' ' + m['content'] | trim + ' ' + eos_token }}{% endif %}{% endfor %}");

    private static readonly ChatFormat Mistral = new("Mistral",
        LoopWithoutSystem + "{% if m['role'] == 'user' %}{{ '[INST] ' + ns.before + m['content'] | trim + ' [/INST]' }}{% set ns.before = '' %}{% else %}{{ ' ' + m['content'] | trim + eos_token }}{% endif %}{% endif %}{% endfor %}");

    /// <summary>Formats with words of their own in the vocabulary, which is a better sign than any name. The first that fits counts.</summary>
    private static readonly (string[] Words, ChatFormat Format)[] Marked =
    [
        (["<|turn>", "<turn|>"], new("Gemma 4",
            Loop + "{{ '<|turn>' + ('model' if m['role'] == 'assistant' else m['role']) + '\\n' + m['content'] | trim + '<turn|>\\n' }}" + Answer + "{{ '<|turn>model\\n' }}{% endif %}")),
        (["<start_of_turn>", "<end_of_turn>"], new("Gemma",
            LoopWithoutSystem + "{{ '<start_of_turn>' + ('model' if m['role'] == 'assistant' else 'user') + '\\n' + ns.before + m['content'] | trim + '<end_of_turn>\\n' }}{% set ns.before = '' %}{% endif %}"
            + Answer + "{{ '<start_of_turn>model\\n' }}{% endif %}")),
        (["<|start_header_id|>", "<|end_header_id|>", "<|eot_id|>"], new("Llama 3",
            Loop + "{{ '<|start_header_id|>' + m['role'] + '<|end_header_id|>\\n\\n' + m['content'] | trim + '<|eot_id|>' }}" + Answer + "{{ '<|start_header_id|>assistant<|end_header_id|>\\n\\n' }}{% endif %}")),
        (["<|START_OF_TURN_TOKEN|>", "<|END_OF_TURN_TOKEN|>", "<|USER_TOKEN|>"], new("Command R",
            Loop + "{{ '<|START_OF_TURN_TOKEN|>' + ('<|CHATBOT_TOKEN|>' if m['role'] == 'assistant' else '<|USER_TOKEN|>' if m['role'] == 'user' else '<|SYSTEM_TOKEN|>') + m['content'] | trim + '<|END_OF_TURN_TOKEN|>' }}"
            + Answer + "{{ '<|START_OF_TURN_TOKEN|><|CHATBOT_TOKEN|>' }}{% endif %}")),
        (["<|im_start|>", "<|im_end|>"], new("ChatML",
            Loop + "{{ '<|im_start|>' + m['role'] + '\\n' + m['content'] | trim + '<|im_end|>\\n' }}" + Answer + "{{ '<|im_start|>assistant\\n' }}{% endif %}")),
        (["<|user|>", "<|assistant|>", "<|end|>"], new("Phi",
            Loop + "{{ '<|' + m['role'] + '|>\\n' + m['content'] | trim + '<|end|>\\n' }}" + Answer + "{{ '<|assistant|>\\n' }}{% endif %}")),
        (["[INST]", "[/INST]"], Mistral),
    ];

    /// <summary>The words to look for in a model's vocabulary, see <see cref="Find"/>.</summary>
    public static IReadOnlySet<string> Words { get; } = Marked.SelectMany(m => m.Words).ToHashSet(StringComparer.Ordinal);

    /// <summary>Finds the format that suits a model best when its file does not say it.</summary>
    /// <param name="known">Those of <see cref="Words"/> that the model knows as one word.</param>
    /// <param name="names">What the file calls itself, and its file name.</param>
    /// <returns>Without any sign it is Alpaca: nothing but words every model can read, and what most merges of that time ask for.</returns>
    public static ChatFormat Find(IReadOnlySet<string> known, params string?[] names)
    {
        if (Marked.FirstOrDefault(m => m.Words.All(known.Contains)).Format is { } marked)
        {
            return marked;
        }

        bool IsNamed(Regex pattern) => names.Any(n => n is not null && pattern.IsMatch(n));
        return IsNamed(VicunaName()) ? Vicuna : IsNamed(Llama2Name()) ? Llama2 : IsNamed(MistralName()) ? Mistral : Alpaca;
    }

    [GeneratedRegex("vicuna|wizard-?lm|xwin|airoboros", RegexOptions.IgnoreCase)]
    private static partial Regex VicunaName();

    [GeneratedRegex(@"llama[-_ ]?v?2.*\bchat\b", RegexOptions.IgnoreCase)]
    private static partial Regex Llama2Name();

    [GeneratedRegex("mi[sx]tral.*instruct", RegexOptions.IgnoreCase)]
    private static partial Regex MistralName();
}
