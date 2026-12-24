using System.Globalization;
using System.Text.Json;
using Sarunio.Core.Images;

namespace Sarunio.Core.Models.Files;

/// <summary>A file an image model may need beside its own.</summary>
/// <param name="Setting">Its name among the engine settings in models.json.</param>
public sealed record ImageCompanion(string Setting, string Name)
{
    public bool IsVae => Setting == "vae";

    /// <summary>Lets a text encoder that is a language model see pictures. Of no use without one.</summary>
    public bool IsVision => Setting == "llmVision";
}

/// <summary>
/// Many image models are shared in several files: one that draws, one or more text encoders that read the words, and a VAE
/// that makes the picture. Which text encoders depends on the family.
/// </summary>
public static class ImageCompanions
{
    private static readonly ImageCompanion Vae = new("vae", "VAE");
    private static readonly ImageCompanion ClipL = new("clipL", "Text encoder CLIP-L");
    private static readonly ImageCompanion ClipG = new("clipG", "Text encoder CLIP-G");
    private static readonly ImageCompanion T5 = new("t5xxl", "Text encoder T5-XXL");
    private static readonly ImageCompanion Llm = new("llm", "Text encoder that is a language model");

    private static readonly ImageCompanion LlmVision = new("llmVision", "Vision file of the text encoder (mmproj)");

    private static readonly ImageCompanion[] All = [Vae, ClipL, ClipG, T5, Llm, LlmVision];

    /// <summary>What a file of this kind can take beside it, and whatever was chosen already.</summary>
    public static IReadOnlyList<ImageCompanion> ListFor(ImageModelShape shape, ModelSettings settings)
    {
        var usual = UsualFor(shape.Family);
        return [.. All.Where(c => usual.Contains(c) || PathOf(c, settings) is not null)];
    }

    /// <summary>
    /// Whether the model cannot draw without a file of this kind, because its own does not hold that part. Such a file is asked for
    /// openly. All others only take the place of something the model has, and are for those who look for them.
    /// </summary>
    /// <param name="path">Of the model, when it is known.</param>
    public static bool IsRequired(ImageCompanion companion, ImageModelShape shape, ModelSettings settings, string? path) =>
        companion.IsVae ? NeedsVae(shape)
        : companion.IsVision ? NeedsVision(shape, settings, path)
        : !shape.HasTextEncoder && UsualFor(shape.Family).Contains(companion);

    private static ImageCompanion[] UsualFor(ImageModelFamily family) => family switch
    {
        ImageModelFamily.StableDiffusion1 or ImageModelFamily.StableDiffusion2 => [Vae, ClipL],
        ImageModelFamily.StableDiffusionXl => [Vae, ClipL, ClipG],
        ImageModelFamily.StableDiffusion3 => [Vae, ClipL, ClipG, T5],
        ImageModelFamily.Flux => [Vae, ClipL, T5],
        ImageModelFamily.Flux2 or ImageModelFamily.Flux3 or ImageModelFamily.ZImage => [Vae, Llm],
        ImageModelFamily.QwenImage or ImageModelFamily.QwenImage21 or ImageModelFamily.LongCat or ImageModelFamily.BooguImage => [Vae, Llm, LlmVision],
        ImageModelFamily.Krea2 or ImageModelFamily.ErnieImage or ImageModelFamily.Anima or ImageModelFamily.OvisImage or ImageModelFamily.Ideogram46 or ImageModelFamily.Nucleus => [Vae, Llm],
        ImageModelFamily.Chroma or ImageModelFamily.PixArt => [Vae, T5],
        ImageModelFamily.ChromaRadiance => [T5],
        ImageModelFamily.HiDreamO1 => [],
        _ => All,
    };

    /// <summary>A few draw pixels, and have nothing a VAE could turn into a picture.</summary>
    private static bool NeedsVae(ImageModelShape shape) => !shape.HasVae && UsualFor(shape.Family).Contains(Vae);

    /// <summary>Null when none was chosen.</summary>
    public static string? PathOf(ImageCompanion companion, ModelSettings settings) =>
        settings.EngineSettings?.GetValueOrDefault(companion.Setting) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } path ? path : null;

    /// <summary>The same settings with another file for one of them; null takes it away.</summary>
    public static ModelSettings With(ModelSettings settings, ImageCompanion companion, string? path) =>
        settings.WithEngineSetting(companion.Setting, path is null ? null : JsonSerializer.SerializeToElement(Path.GetFullPath(path)));

    /// <summary>
    /// Whether the model changes pictures it is given, and so keeps the person of a portrait. Of some families only one version
    /// does; see <see cref="ImageVersion.Edits"/>. The setting "edits" says it for a file that is not recognised.
    /// </summary>
    /// <param name="path">Of the model; null when it is not known.</param>
    public static bool Edits(string? path, ImageModelShape shape, ModelSettings settings) => settings.EngineSettings?.GetValueOrDefault("edits").ValueKind switch
    {
        JsonValueKind.True => CanEdit(shape),
        JsonValueKind.False => false,
        _ => ImageVersions.Find(shape, settings, path).Edits,
    };

    /// <summary>The same settings, saying whether the model edits; null leaves it to its version.</summary>
    public static ModelSettings WithEdits(ModelSettings settings, bool? edits) =>
        settings.WithEngineSetting("edits", edits is { } said ? JsonSerializer.SerializeToElement(said) : null);

    /// <summary>There is a version of this family that changes pictures.</summary>
    public static bool CanEdit(ImageModelShape shape) => ImageVersions.ListFor(shape).Any(v => v.Edits);

    /// <summary>What is still missing before the model can draw; null when nothing is. Looks at the disk.</summary>
    /// <param name="path">Of the model, when it is known.</param>
    public static string? FindProblem(ImageModelShape shape, ModelSettings settings, string? path = null)
    {
        var chosen = All.Where(c => PathOf(c, settings) is not null).ToList();
        if (chosen.Find(c => !File.Exists(PathOf(c, settings))) is { } lost)
        {
            return $"The file for “{lost.Name}” is not there any more: {PathOf(lost, settings)}. Choose it again on the Models screen{(IsRequired(lost, shape, settings, path) ? "" : ", under Advanced")}.";
        }

        if (settings.AddOns?.FirstOrDefault(a => !File.Exists(a.Path)) is { } gone)
        {
            return $"The add-on “{Path.GetFileNameWithoutExtension(gone.Path)}” is not there any more: {gone.Path}. Remove it on the Models screen, under Advanced, or add it again.";
        }

        var needsVae = NeedsVae(shape) && !chosen.Exists(c => c.IsVae);
        var needsEncoder = !shape.HasTextEncoder && !chosen.Exists(c => !c.IsVae && !c.IsVision);
        if (!needsVae && !needsEncoder)
        {
            return FindWrongEncoder(shape, settings) ?? FindMissingVision(shape, settings, path);
        }

        var encoders = ListFor(shape, new ModelSettings()).Where(c => !c.IsVae && !c.IsVision).ToList();
        var encoder = encoders.Contains(Llm) ? KindOfEncoder(shape.Family) is { } kind ? $"the text encoder {kind.Name}" : "a text encoder"
            : encoders.Count == 1 ? $"the text encoder {ShortName(encoders[0])}"
            : $"the text encoders {string.Join(", ", encoders.SkipLast(1).Select(ShortName))} and {ShortName(encoders[^1])}";
        var what = needsVae && needsEncoder ? $"a VAE and {encoder}" : needsVae ? "a VAE" : encoder;
        var isOne = !(needsVae && needsEncoder) && !what.StartsWith("the text encoders", StringComparison.Ordinal);
        return $"This file holds only a part of an image model. It also needs {what}: choose {(isOne ? "that file" : "those files")} on the Models screen.";
    }

    /// <summary>
    /// The image engine does not check whether the language model fits: it stops the whole app at the first picture.
    /// </summary>
    private static string? FindWrongEncoder(ImageModelShape shape, ModelSettings settings)
    {
        if (shape.EncoderWidth is not { } needed || PathOf(Llm, settings) is not { } path)
        {
            return null;
        }

        try
        {
            var encoder = GgufMetadataReader.Read(path, CancellationToken.None);
            var kind = encoder.GetString("general.architecture");
            if (KindOfEncoder(shape.Family) is { Architecture: { } expected } right && kind is not null && kind != expected)
            {
                return $"“{Path.GetFileName(path)}” is not the text encoder of this image model, which needs {right.Name}. Choose it on the Models screen.";
            }

            return encoder.GetInteger($"{kind}.embedding_length") is { } width && width != needed
                ? string.Create(CultureInfo.InvariantCulture, $"“{Path.GetFileName(path)}” is not the text encoder of this image model: its words are {width} numbers long, and the model reads {needed}. ")
                    + "The page you got the image model from names the right one. Choose it on the Models screen."
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Not a GGUF, such as a safetensors file, or not readable: nothing is known about it.
            return null;
        }
    }

    /// <summary>The language model of families that all read with the same one.</summary>
    /// <returns>The architecture tells it from relatives of the same width that do not fit; null leaves it to the width.</returns>
    private static (string? Architecture, string Name)? KindOfEncoder(ImageModelFamily family) => family switch
    {
        ImageModelFamily.Flux3 or ImageModelFamily.Krea2 => ("qwen3vl", "Qwen3-VL 4B"),
        ImageModelFamily.QwenImage or ImageModelFamily.LongCat => ("qwen2vl", "Qwen2.5-VL 7B"),
        ImageModelFamily.QwenImage21 or ImageModelFamily.BooguImage or ImageModelFamily.Ideogram46 or ImageModelFamily.Nucleus => ("qwen3vl", "Qwen3-VL 8B"),
        ImageModelFamily.Anima => (null, "Qwen3 0.6B Base"),
        ImageModelFamily.ErnieImage => (null, "Ministral 3 3B"),
        ImageModelFamily.OvisImage => (null, "Ovis 2.5"),
        _ => null,
    };

    /// <summary>
    /// Editing with Qwen-Image and some others takes an encoder that sees the picture. As GGUF, that is in a file of its own. Nearly all are, so it
    /// counts as one until another kind is chosen.
    /// </summary>
    private static bool NeedsVision(ImageModelShape shape, ModelSettings settings, string? path) =>
        UsualFor(shape.Family).Contains(LlmVision) && shape.Family != ImageModelFamily.Other && Edits(path, shape, settings)
            && PathOf(Llm, settings)?.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) != false;

    private static string? FindMissingVision(ImageModelShape shape, ModelSettings settings, string? path) =>
        NeedsVision(shape, settings, path) && PathOf(LlmVision, settings) is null && PathOf(Llm, settings) is not null
            ? $"This model changes pictures, so its text encoder has to see them. That takes one more file, whose name starts with “mmproj”, from the page you got “{Path.GetFileName(PathOf(Llm, settings))}” from. Choose it on the Models screen."
            : null;

    private static string ShortName(ImageCompanion encoder) => encoder.Name.Split(' ')[^1];
}
