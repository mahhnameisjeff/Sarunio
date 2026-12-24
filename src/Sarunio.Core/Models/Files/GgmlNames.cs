namespace Sarunio.Core.Models.Files;

/// <summary>Display names for ggml's numbered formats. Unknown numbers only cost a label, never a feature.</summary>
internal static class GgmlNames
{
    /// <summary>ggml_type: the format of one tensor.</summary>
    private static readonly Dictionary<uint, string> TensorTypes = new()
    {
        [0] = "F32", [1] = "F16", [2] = "Q4_0", [3] = "Q4_1", [6] = "Q5_0", [7] = "Q5_1", [8] = "Q8_0",
        [10] = "Q2_K", [11] = "Q3_K", [12] = "Q4_K", [13] = "Q5_K", [14] = "Q6_K", [16] = "IQ2_XXS", [17] = "IQ2_XS",
        [18] = "IQ3_XXS", [19] = "IQ1_S", [20] = "IQ4_NL", [21] = "IQ3_S", [22] = "IQ2_S", [23] = "IQ4_XS", [29] = "IQ1_M",
        [30] = "BF16",
    };

    /// <summary>general.file_type in GGUF and ftype in whisper files: the mix a whole file was made with.</summary>
    private static readonly Dictionary<long, string> FileTypes = new()
    {
        [1] = "F16", [2] = "Q4_0", [3] = "Q4_1", [7] = "Q8_0", [8] = "Q5_0", [9] = "Q5_1", [10] = "Q2_K",
        [11] = "Q3_K_S", [12] = "Q3_K_M", [13] = "Q3_K_L", [14] = "Q4_K_S", [15] = "Q4_K_M", [16] = "Q5_K_S", [17] = "Q5_K_M",
        [18] = "Q6_K", [19] = "IQ2_XXS", [20] = "IQ2_XS", [21] = "Q2_K_S", [22] = "IQ3_XS", [23] = "IQ3_XXS", [24] = "IQ1_S",
        [25] = "IQ4_NL", [26] = "IQ3_S", [27] = "IQ3_M", [28] = "IQ2_S", [29] = "IQ2_M", [30] = "IQ4_XS", [31] = "IQ1_M",
        [32] = "BF16",
    };

    public static string? ForFileType(long? fileType) => fileType is { } type ? FileTypes.GetValueOrDefault(type) : null;

    /// <summary>The format that holds most of the file's bytes.</summary>
    public static string? ForTensors(IEnumerable<GgufTensor> tensors)
    {
        var largest = tensors.GroupBy(t => t.Type).MaxBy(g => g.Sum(t => t.SizeBytes));
        return largest is null ? null : TensorTypes.GetValueOrDefault(largest.Key);
    }
}
