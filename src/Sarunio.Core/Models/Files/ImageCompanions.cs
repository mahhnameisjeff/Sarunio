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

    /// <summary>Not a model, but the list of all words that the text encoder knows.</summary>
    public bool IsTokenizer => Setting == "tokenizer";

    internal bool IsEncoder => Setting is "clipL" or "clipG" or "t5xxl" or "llm";
}

/// <summary>
/// Many image models are shared in several files: one that draws, one or more text encoders that read the words, and a VAE
/// that makes the picture. Which text encoders depends on the family.
/// </summary>
public static class ImageCompanions
{
    private const int SmallestTokenizer = 200_000;

    private static readonly ImageCompanion Vae = new("vae", "VAE");
    private static readonly ImageCompanion ClipL = new("clipL", "Text encoder CLIP-L");
    private static readonly ImageCompanion ClipG = new("clipG", "Text encoder CLIP-G");
    private static readonly ImageCompanion T5 = new("t5xxl", "Text encoder T5-XXL");
    private static readonly ImageCompanion Llm = new("llm", "Text encoder that is a language model");

    private static readonly ImageCompanion LlmVision = new("llmVision", "Vision file of the text encoder (mmproj)");
    private static readonly ImageCompanion Tokenizer = new("tokenizer", "Word list of the text encoder (tokenizer.json)");
    private static readonly ImageCompanion Connectors = new("connectors", "Connector between text encoder and model");
    private static readonly ImageCompanion SecondHalf = new("uncondModel", "Second half of the model (unconditional)");

    private static readonly ImageCompanion[] All = [SecondHalf, Vae, ClipL, ClipG, T5, Llm, LlmVision, Tokenizer, Connectors];

    /// <summary>For a model that is not known. Nobody would know what to choose for the rest.</summary>
    private static readonly ImageCompanion[] Common = [Vae, ClipL, ClipG, T5, Llm, LlmVision];

    /// <summary>What a file of this kind can take beside it, and whatever was chosen already.</summary>
    public static IReadOnlyList<ImageCompanion> ListFor(ImageModelShape shape, ModelSettings settings)
    {
        var usual = UsualFor(shape.Family);
        return [.. All.Where(c => usual.Contains(c) || PathOf(c, settings) is not null).Select(c => c with { Name = NameFor(c, shape) })];
    }

    /// <summary>Says which one it has to be, where all models of a family take the same.</summary>
    private static string NameFor(ImageCompanion companion, ImageModelShape shape) =>
        companion.IsVae && VaeOf(shape.Family) is { } maker ? $"VAE of {maker}"
        : companion.Setting == ReaderOf(shape.Family).Setting && KindOfEncoder(shape) is { } kind ? $"Text encoder {kind.Name}"
        : companion.Name;

    /// <summary>The one among its text encoders that this app can check.</summary>
    private static ImageCompanion ReaderOf(ImageModelFamily family) => family == ImageModelFamily.MiniT2I ? T5 : Llm;

    /// <summary>
    /// Whether the model cannot draw without a file of this kind, because its own does not hold that part. Such a file is asked for
    /// openly. All others only take the place of something the model has, and are for those who look for them.
    /// </summary>
    /// <param name="path">Of the model, when it is known.</param>
    public static bool IsRequired(ImageCompanion companion, ImageModelShape shape, ModelSettings settings, string? path) =>
        companion.IsVae ? NeedsVae(shape)
        : companion.IsVision ? NeedsVision(shape, settings, path)
        : companion.IsEncoder ? !shape.HasTextEncoder && Takes(shape.Family, companion)
        : companion.IsTokenizer || companion.Setting == SecondHalf.Setting ? Takes(shape.Family, companion)

        // MiniMax-H3 needs one only for a small text encoder, and that may have it inside.
        : shape.Family == ImageModelFamily.LladaImage && Takes(shape.Family, companion);

    private static bool Takes(ImageModelFamily family, ImageCompanion companion) => UsualFor(family).Any(c => c.Setting == companion.Setting);

    private static ImageCompanion[] UsualFor(ImageModelFamily family) => family switch
    {
        ImageModelFamily.StableDiffusion1 or ImageModelFamily.StableDiffusion2 => [Vae, ClipL],
        ImageModelFamily.StableDiffusionXl => [Vae, ClipL, ClipG],
        ImageModelFamily.StableDiffusion3 => [Vae, ClipL, ClipG, T5],
        ImageModelFamily.Flux => [Vae, ClipL, T5],
        ImageModelFamily.Flux2 or ImageModelFamily.Flux3 or ImageModelFamily.ZImage => [Vae, Llm],
        ImageModelFamily.QwenImage or ImageModelFamily.QwenImage21 or ImageModelFamily.LongCat or ImageModelFamily.BooguImage or ImageModelFamily.Krea2
            or ImageModelFamily.Fibo2 or ImageModelFamily.MageFlow => [Vae, Llm, LlmVision],
        ImageModelFamily.ErnieImage or ImageModelFamily.Anima or ImageModelFamily.OvisImage or ImageModelFamily.Ideogram46 or ImageModelFamily.Nucleus or ImageModelFamily.SefiImage => [Vae, Llm],
        ImageModelFamily.MossImage => [Vae, Llm, Tokenizer, LlmVision],
        ImageModelFamily.Lens or ImageModelFamily.MingImage => [Vae, Llm, Tokenizer],
        ImageModelFamily.LladaImage => [Vae, Llm, Tokenizer, Connectors],
        ImageModelFamily.MiniMaxH3Image or ImageModelFamily.PH3Image => [Vae, Llm, Connectors, LlmVision],
        ImageModelFamily.Ideogram4 => [SecondHalf, Vae, Llm],
        ImageModelFamily.ZImageL2P or ImageModelFamily.Iris => [Llm],
        ImageModelFamily.MiniT2I => [T5],
        ImageModelFamily.Chroma or ImageModelFamily.PixArt => [Vae, T5],
        ImageModelFamily.ChromaRadiance => [T5],
        ImageModelFamily.HiDreamO1 or ImageModelFamily.SenseNovaU1 => [],
        _ => Common,
    };

    /// <summary>Whose VAE it takes, if that has a name of its own; many others look the same and do not fit.</summary>
    private static string? VaeOf(ImageModelFamily family) => family switch
    {
        ImageModelFamily.Flux2 or ImageModelFamily.Flux3 or ImageModelFamily.MossImage or ImageModelFamily.Lens or ImageModelFamily.LladaImage or ImageModelFamily.Fibo2
            or ImageModelFamily.SefiImage or ImageModelFamily.Ideogram4 or ImageModelFamily.Ideogram46 => "FLUX.2",
        ImageModelFamily.MingImage => "Ming-Image",
        ImageModelFamily.MageFlow => "Mage-Flow",
        ImageModelFamily.MiniMaxH3Image => "MiniMax-H3-Image",
        ImageModelFamily.PH3Image => "P-H3-Image",
        _ => null,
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
        _ => shape.Family switch
        {
            // Its connector comes with and without the part that sees, which only the name of the file tells.
            ImageModelFamily.LladaImage => PathOf(Connectors, settings) is { } file && IsForEditing(file),
            var family when EditsWithAddOn(family) => (settings.AddOns ?? []).Any(a => a.Strength > 0 && IsForEditing(a.Path)),
            _ => ImageVersions.Find(shape, settings, path).Edits,
        },
    };

    private static bool IsForEditing(string path) => Path.GetFileNameWithoutExtension(path).Contains("edit", StringComparison.OrdinalIgnoreCase);

    /// <summary>These draw from words only, until an add-on that was made for it lets them change pictures.</summary>
    private static bool EditsWithAddOn(ImageModelFamily family) => family is ImageModelFamily.MossImage or ImageModelFamily.Krea2 or ImageModelFamily.Anima;

    /// <summary>
    /// The user said that the model changes pictures, but nothing that would let it is there. It then repeats the portrait instead
    /// of drawing the scene. Only a file that has such an add-on merged into it does without, and that mostly says so in its name.
    /// </summary>
    /// <param name="path">Of the model; null when it is not known.</param>
    public static bool LacksAddOnForEditing(string? path, ImageModelShape shape, ModelSettings settings) =>
        EditsWithAddOn(shape.Family) && Edits(path, shape, settings) && !(settings.AddOns ?? []).Any(a => a.Strength > 0) && !(path is not null && IsForEditing(path));

    /// <summary>The same settings, saying whether the model edits; null leaves it to its version.</summary>
    public static ModelSettings WithEdits(ModelSettings settings, bool? edits) =>
        settings.WithEngineSetting("edits", edits is { } said ? JsonSerializer.SerializeToElement(said) : null);

    /// <summary>There is a version of this family that changes pictures, or an add-on may let it.</summary>
    public static bool CanEdit(ImageModelShape shape) => EditsWithAddOn(shape.Family) || ImageVersions.ListFor(shape).Any(v => v.Edits);

    /// <summary>What is still missing before the model can draw; null when nothing is. Looks at the disk.</summary>
    /// <param name="path">Of the model, when it is known.</param>
    public static string? FindProblem(ImageModelShape shape, ModelSettings settings, string? path = null)
    {
        var chosen = ListFor(shape, settings).Where(c => PathOf(c, settings) is not null).ToList();
        if (chosen.Find(c => !File.Exists(PathOf(c, settings))) is { } lost)
        {
            return $"The file for “{lost.Name}” is not there any more: {PathOf(lost, settings)}. Choose it again on the Models screen{(IsRequired(lost, shape, settings, path) ? "" : ", under Advanced")}.";
        }

        if (settings.AddOns?.FirstOrDefault(a => !File.Exists(a.Path)) is { } gone)
        {
            return $"The add-on “{Path.GetFileNameWithoutExtension(gone.Path)}” is not there any more: {gone.Path}. Remove it on the Models screen, under Advanced, or add it again.";
        }

        if (chosen.Select(c => FindMissingPart(PathOf(c, settings)!)).FirstOrDefault(p => p is not null) is { } incomplete)
        {
            return incomplete;
        }

        var missing = ListMissing(shape, settings, chosen);
        if (missing.Count == 0)
        {
            return FindWrongFile(shape, settings) ?? FindMissingVision(shape, settings, path);
        }

        var what = missing.Count == 1 ? missing[0] : $"{string.Join(", ", missing.SkipLast(1))} and {missing[^1]}";
        var isOne = missing.Count == 1 && !what.StartsWith("the text encoders", StringComparison.Ordinal);
        return $"This file holds only a part of an image model. It also needs {what}: choose {(isOne ? "that file" : "those files")} on the Models screen.";
    }

    /// <summary>A large text encoder may be split into parts, of which the engine finds the rest beside the first.</summary>
    private static string? FindMissingPart(string path) =>
        SafetensorsReader.IsLaterPart(path) ? $"“{Path.GetFileName(path)}” is a later part of a file that is split. Choose the first part (…-00001-of-…) on the Models screen."
        : SafetensorsReader.FindIndex(path) is { } index && SafetensorsReader.ListOtherParts(path).Append(index).FirstOrDefault(p => !File.Exists(p)) is { } gone
            ? $"“{Path.GetFileName(path)}” is only one part of a file that is split, and “{Path.GetFileName(gone)}” is missing beside it. It is on the same page."
        : null;

    /// <summary>What the model cannot draw without and nobody has chosen, in words.</summary>
    private static List<string> ListMissing(ImageModelShape shape, ModelSettings settings, List<ImageCompanion> chosen)
    {
        List<string> missing = [];
        bool Lacks(ImageCompanion companion) => IsRequired(companion, shape, settings, null) && !chosen.Exists(c => c.Setting == companion.Setting);
        if (Lacks(SecondHalf))
        {
            missing.Add("its second half, for drawing without words");
        }

        if (NeedsVae(shape) && !chosen.Exists(c => c.IsVae))
        {
            missing.Add(NameOfVae(shape));
        }

        // One of several may be enough, so whoever chose one is believed.
        if (!shape.HasTextEncoder && !chosen.Exists(c => c.IsEncoder))
        {
            var encoders = ListFor(shape, new ModelSettings()).Where(c => c.IsEncoder).ToList();
            missing.Add(KindOfEncoder(shape) is { } kind ? $"the text encoder {kind.Name}"
                : encoders.Exists(c => c.Setting == Llm.Setting) ? "a text encoder"
                : encoders.Count == 1 ? $"the text encoder {ShortName(encoders[0])}"
                : $"the text encoders {string.Join(", ", encoders.SkipLast(1).Select(ShortName))} and {ShortName(encoders[^1])}");
        }

        if (Lacks(Tokenizer))
        {
            missing.Add("the word list of the text encoder, called “tokenizer.json”");
        }

        if (Lacks(Connectors))
        {
            missing.Add("its connector file");
        }

        return missing;
    }

    /// <summary>
    /// The image engine does not check whether the files fit: it stops at the first picture.
    /// </summary>
    private static string? FindWrongFile(ImageModelShape shape, ModelSettings settings) =>
        FindWrongVae(shape, settings) ?? ListFor(shape, settings).Select(c => PathOf(c, settings)).OfType<string>().Select(FindUnreadable).FirstOrDefault(p => p is not null)
            ?? FindWrongEncoder(shape, settings) ?? FindWrongTokenizer(shape, settings) ?? FindBlindConnector(shape, settings);

    private static string? FindWrongVae(ImageModelShape shape, ModelSettings settings)
    {
        // SDXS is the one model that was made with a tiny VAE.
        if (PathOf(Vae, settings) is not { } path || VaeFile.FindOther(path, canBeTiny: shape.Contents == "sdxs") is not { } other)
        {
            return null;
        }

        return $"“{Path.GetFileName(path)}” is {other}. " + (NeedsVae(shape)
            ? $"This image model needs {NameOfVae(shape)}, which makes the finished picture. Choose that file on the Models screen."
            : "Choose a VAE on the Models screen, under Advanced, or take the file away there: the model draws without one.");
    }

    private static string NameOfVae(ImageModelShape shape) => VaeOf(shape.Family) is { } maker ? $"the VAE of {maker}" : "a VAE";

    private static string? FindUnreadable(string path)
    {
        try
        {
            return path.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase) && SafetensorsReader.Read(path, CancellationToken.None).UnreadableForm is { } form
                ? $"“{Path.GetFileName(path)}” is compressed as “{form}”, which the image engine cannot read. Take the file in another form, such as GGUF, int8 or bf16, and choose it on the Models screen." : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static string? FindWrongEncoder(ImageModelShape shape, ModelSettings settings)
    {
        var right = KindOfEncoder(shape);
        if ((shape.EncoderWidth is null && right is null) || PathOf(ReaderOf(shape.Family), settings) is not { } path || TextEncoderFile.Read(path) is not { } encoder)
        {
            return null;
        }

        var name = $"“{Path.GetFileName(path)}”";
        if ((right?.Architecture is { } expected && encoder.Kinds?.Contains(expected) == false) || (shape.Family == ImageModelFamily.MingImage && !encoder.HasConnector))
        {
            return $"{name} is not the text encoder of this image model, which needs {right!.Value.Name}. Choose it on the Models screen.";
        }

        if (encoder.Width is not { } width || shape.EncoderWidth is not { } needed || width == needed)
        {
            return null;
        }

        if (Takes(shape.Family, Connectors) && width is 2560 or 4096)
        {
            return encoder.HasConnector || PathOf(Connectors, settings) is not null ? null
                : $"{name} is a small text encoder, and this image model can only use one with a connector file. Choose that on the Models screen, under Advanced. The page of P-H3-Image has one, and also a text encoder that needs none.";
        }

        return string.Create(CultureInfo.InvariantCulture, $"{name} is not the text encoder of this image model: its words are {width} numbers long, and the model reads {needed}. ")
            + (right is { } known ? $"The right one is the text encoder {known.Name}. " : "The page you got the image model from names the right one. ") + "Choose it on the Models screen.";
    }

    private static string? FindWrongTokenizer(ImageModelShape shape, ModelSettings settings)
    {
        if (!Takes(shape.Family, Tokenizer) || PathOf(Tokenizer, settings) is not { } path)
        {
            return null;
        }

        try
        {
            using var file = File.OpenRead(path);

            // Beside it lies a small one with a similar name, which only says how to use it.
            return file.Length >= SmallestTokenizer && file.ReadByte() is '{' ? null
                : $"“{Path.GetFileName(path)}” is not a list of words. The right file is called “tokenizer.json” and has several megabytes. Choose it on the Models screen.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>LLaDA-Image sees a picture through its connector file, if that can.</summary>
    private static string? FindBlindConnector(ImageModelShape shape, ModelSettings settings)
    {
        if (shape.Family != ImageModelFamily.LladaImage || PathOf(Connectors, settings) is not { } path || !Edits(null, shape, settings))
        {
            return null;
        }

        try
        {
            return SafetensorsReader.Read(path, CancellationToken.None).Names.Any(n => n.StartsWith("sigvq.", StringComparison.Ordinal)) ? null
                : $"“{Path.GetFileName(path)}” cannot see pictures, so this model cannot change any. Choose the connector file whose name ends with “connectors-edit”, or switch “Changes pictures” off. Both are on the Models screen.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The language model of families that all read with the same one.</summary>
    /// <returns>The architecture tells it from relatives of the same width that do not fit; null leaves it to the width.</returns>
    private static (string? Architecture, string Name)? KindOfEncoder(ImageModelShape shape) => shape.Family switch
    {
        ImageModelFamily.Flux3 or ImageModelFamily.Krea2 or ImageModelFamily.Iris or ImageModelFamily.Fibo2 or ImageModelFamily.MageFlow => ("qwen3vl", "Qwen3-VL 4B"),
        ImageModelFamily.QwenImage or ImageModelFamily.LongCat => ("qwen2vl", "Qwen2.5-VL 7B"),
        ImageModelFamily.QwenImage21 or ImageModelFamily.BooguImage or ImageModelFamily.Ideogram46 or ImageModelFamily.Ideogram4 or ImageModelFamily.Nucleus => ("qwen3vl", "Qwen3-VL 8B"),
        ImageModelFamily.SefiImage => ("qwen3vl", shape.EncoderWidth == 2048 ? "Qwen3-VL 2B" : "Qwen3-VL 4B"),
        ImageModelFamily.MiniMaxH3Image or ImageModelFamily.PH3Image => ("qwen3vl", "Qwen3-VL 32B of MiniMax-H3, or 4B of P-H3-Image"),
        ImageModelFamily.MossImage => ("qwen35", "Qwen3.5 9B"),
        ImageModelFamily.Anima => (null, "Qwen3 0.6B Base"),
        ImageModelFamily.ErnieImage => (null, "Ministral 3 3B"),
        ImageModelFamily.OvisImage => (null, "Ovis 2.5"),
        ImageModelFamily.ZImageL2P => (null, "Qwen3 4B"),
        ImageModelFamily.Lens => (null, "GPT-OSS 20B"),
        ImageModelFamily.LladaImage => (null, "of LLaDA-Image"),
        ImageModelFamily.MingImage => (null, "Ling-mini 2.0 of Ming-Image"),
        ImageModelFamily.MiniT2I => (null, "FLAN-T5 Large"),
        _ => null,
    };

    /// <summary>
    /// Editing with Qwen-Image and some others takes an encoder that sees the picture. As GGUF, that is in a file of its own. Nearly all are, so it
    /// counts as one until another kind is chosen.
    /// </summary>
    private static bool NeedsVision(ImageModelShape shape, ModelSettings settings, string? path) =>
        Takes(shape.Family, LlmVision) && shape.Family is not (ImageModelFamily.Other or ImageModelFamily.MossImage or ImageModelFamily.MiniMaxH3Image or ImageModelFamily.PH3Image)
            && Edits(path, shape, settings) && PathOf(Llm, settings)?.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) != false;

    private static string? FindMissingVision(ImageModelShape shape, ModelSettings settings, string? path)
    {
        if (PathOf(LlmVision, settings) is not null || PathOf(Llm, settings) is not { } encoder)
        {
            return null;
        }

        // Most files for MiniMax-H3 can see by themselves. MOSS-Image also manages without, but then it only gets the portrait for drawing.
        return NeedsVision(shape, settings, path)
            || (shape.Family is ImageModelFamily.MiniMaxH3Image or ImageModelFamily.PH3Image && Edits(path, shape, settings) && TextEncoderFile.Read(encoder) is { SeesPictures: false })
            ? $"This model changes pictures, so its text encoder has to see them. That takes one more file, whose name starts with “mmproj”, from the page you got “{Path.GetFileName(encoder)}” from. Choose it on the Models screen."
            : null;
    }

    private static string ShortName(ImageCompanion encoder) => encoder.Name.Replace("Text encoder ", "", StringComparison.Ordinal);
}
