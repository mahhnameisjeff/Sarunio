namespace Sarunio.Core.Models;

public enum ModelFileFormat
{
    Unknown,
    Gguf,
    WhisperGgml,
    Safetensors,
    Onnx,
}

/// <summary>What a model file says about itself, read from its header without loading the model.</summary>
public sealed record ModelFileInfo(string Path, long SizeBytes, ModelFileFormat Format)
{
    /// <summary>Null when the file does not say what it is for; the user then has to choose.</summary>
    public ModelRole? Role { get; init; }

    /// <summary>Model family for display, for example "qwen35" or "SDXL".</summary>
    public string? Family { get; init; }

    public string? Quantization { get; init; }

    /// <summary>Why the file cannot be used as a model on its own, in plain language. Null when it can.</summary>
    public string? Problem { get; init; }

    /// <summary>Names of an ONNX model's inputs, which tell the kinds of voice model apart.</summary>
    public IReadOnlyList<string> OnnxInputs { get; init; } = [];

    public ChatModelShape? Chat { get; init; }

    /// <summary>How the maker of a chat model wants it to pick words. Null where the file does not say.</summary>
    public (double? Temperature, double? RepeatPenalty) Advice { get; init; }

    public WhisperModelShape? Whisper { get; init; }

    public EmbeddingModelShape? Embedding { get; init; }

    public ImageModelShape? Image { get; init; }

    /// <summary>For a voice or speech recognition model made for audio.cpp.</summary>
    public AudioModelShape? Audio { get; init; }

    /// <summary>For a LoRA of an image model, which is no model by itself.</summary>
    public Files.ImageAddOnShape? AddOn { get; init; }
}

/// <summary>Whether a chat model thinks before it answers. Its thoughts are never shown or spoken, only waited for.</summary>
public enum ThinkingHabit
{
    /// <summary>It answers at once, as far as its file tells.</summary>
    None,

    /// <summary>It can, and does not when it is told so.</summary>
    Optional,

    /// <summary>It was made to think first and cannot be told not to. Its thoughts can only be cut short.</summary>
    Always,
}

/// <summary>The parts of a chat model that decide its memory use.</summary>
/// <param name="InputBytes">Token embeddings, which llama.cpp always keeps in RAM.</param>
/// <param name="OutputBytes">Final norm and output matrix; they count as one more GPU layer.</param>
public sealed record ChatModelShape(
    IReadOnlyList<ChatModelLayer> Layers,
    long InputBytes,
    long OutputBytes,
    int EmbeddingLength,
    int FeedForwardLength,
    int HeadCount,
    int MaxContext)
{
    public ThinkingHabit Thinking { get; init; }

    /// <summary>How a conversation is written for it if its file does not say it, or not in a way the engine can read.</summary>
    public Llm.ChatFormat? Format { get; init; }

    /// <summary>The file has a chat template, which says how a conversation is written for the model.</summary>
    public bool HasTemplate { get; init; }

    /// <summary>What a model is usually named after, such as 9 billion; 0 when it is not known.</summary>
    public long ParameterCount { get; init; }

    /// <summary>The largest block of experts, which the engine moves as one; 0 when there are none.</summary>
    public long LargestExpertBytes { get; init; }

    /// <summary>It is made of many experts, of which only a few work on each word.</summary>
    public bool HasExperts => Layers.Any(l => l.ExpertBytes > 0);
}

/// <param name="CacheElementsPerToken">Key and value numbers stored per token of context.</param>
/// <param name="SlidingWindow">Tokens this layer remembers when it does not attend to the whole context.</param>
/// <param name="RecurrentStateBytes">Fixed-size memory of a recurrent (Mamba-like) layer.</param>
/// <param name="ExpertBytes">The part of the weights that are experts; 0 in a layer without any.</param>
public sealed record ChatModelLayer(
    long WeightBytes,
    long CacheElementsPerToken,
    int? SlidingWindow = null,
    long RecurrentStateBytes = 0,
    long ExpertBytes = 0);

/// <param name="MaxContext">Tokens it can read at once.</param>
/// <param name="HasPooling">The file says how to make one vector of a whole text.</param>
/// <param name="Words">What it wants to read before a text.</param>
public sealed record EmbeddingModelShape(int MaxContext, bool HasPooling, Recall.SearchWords Words)
{
    /// <summary>More than any text of the app takes.</summary>
    private const int MostTokens = 2048;

    /// <summary>What to load it with. Many older ones cannot read more than 512 tokens.</summary>
    public int ContextSize => Math.Min(MaxContext, MostTokens);
}

public sealed record WhisperModelShape(int AudioContext, int AudioState, int AudioLayers, int TextContext, int TextLayers, bool EnglishOnly);

/// <summary>Some image files hold only the diffusion part and need a separate text encoder and VAE.</summary>
public sealed record ImageModelShape(ImageModelFamily Family, bool HasTextEncoder, bool HasVae)
{
    /// <summary>
    /// The embedding length its language model has to have, for families that read words with one. Models of one family
    /// differ in it: FLUX.2 klein 4B and 9B need different ones. Null when the file does not tell.
    /// </summary>
    public long? EncoderWidth { get; init; }

    /// <summary>What sets this version of the family apart from others, see <see cref="Images.ImageVersion"/>. Null when the file does not tell.</summary>
    public string? Contents { get; init; }

    /// <summary>What the file calls itself, for one that was given another name. Null when it does not say.</summary>
    public string? Title { get; init; }
}

public enum ImageModelFamily
{
    Other,
    StableDiffusion1,
    StableDiffusion2,
    StableDiffusionXl,
    StableDiffusion3,
    Flux,
    ZImage,

    /// <summary>FLUX.2, such as klein: draws from words, and edits pictures it is given while keeping the people in them.</summary>
    Flux2,

    /// <summary>FLUX.3 Image, such as klein: like FLUX.2, and better at drawing all that was asked for.</summary>
    Flux3,

    /// <summary>Qwen-Image. Its Edit versions edit pictures; see <see cref="Files.ImageCompanions.Edits"/>.</summary>
    QwenImage,

    /// <summary>Another model than Qwen-Image, which edits pictures in every version.</summary>
    QwenImage21,

    /// <summary>Made of FLUX.1 schnell, but reads words with T5 alone, and with real guidance.</summary>
    Chroma,

    /// <summary>Chroma that draws pixels, so it takes no VAE.</summary>
    ChromaRadiance,
    PixArt,
    Anima,
    Krea2,
    ErnieImage,
    OvisImage,
    LongCat,
    BooguImage,

    /// <summary>Holds everything it needs in one file, and draws pixels.</summary>
    HiDreamO1,

    /// <summary>Ideogram 4.6. The one before is <see cref="Ideogram4"/>.</summary>
    Ideogram46,
    Nucleus,

    /// <summary>MOSS-Image. It changes pictures only with an add-on that was made for that.</summary>
    MossImage,
    Lens,

    /// <summary>LLaDA-Image. It changes pictures when its connectors can see.</summary>
    LladaImage,

    /// <summary>Ming-Image. Its pictures can have parts that nothing is drawn on.</summary>
    MingImage,

    /// <summary>Z-Image that draws pixels, so it takes no VAE.</summary>
    ZImageL2P,
    MiniT2I,
    Iris,
    Fibo2,
    MageFlow,
    SefiImage,

    /// <summary>MiniMax-H3 as made for pictures. The one for films is not supported.</summary>
    MiniMaxH3Image,

    /// <summary>MiniMax-H3 as others made it for pictures.</summary>
    PH3Image,

    /// <summary>Ideogram 4, which comes in two halves: one draws with the words, and one without them.</summary>
    Ideogram4,

    /// <summary>Holds everything it needs, in a folder of its own, and draws pixels.</summary>
    SenseNovaU1,
}
