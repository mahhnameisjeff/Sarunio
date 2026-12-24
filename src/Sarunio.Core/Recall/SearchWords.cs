using System.Text.RegularExpressions;

namespace Sarunio.Core.Recall;

/// <summary>
/// What an embedding model was taught to read before a text, to tell something that is looked for from something that is
/// found. Without these words it still works, but finds less.
/// </summary>
/// <param name="Question">Before the latest words, for which something is looked for.</param>
/// <param name="Memory">Before everything that can be found.</param>
public sealed partial record SearchWords(string Question, string Memory)
{
    public static SearchWords None { get; } = new("", "");

    private const string Task = "Instruct: Given a web search query, retrieve relevant passages that answer the query\n";

    private const string Represent = "Represent this sentence for searching relevant passages: ";

    /// <summary>
    /// From the makers' model cards and settings (2026-12-23). Files do not say it, but nearly always name the model. The
    /// first that fits counts.
    /// </summary>
    private static readonly (Regex Name, SearchWords Words)[] Known =
    [
        (Qwen(), new(Task + "Query:", "")),
        (Instructed(), new(Task + "Query: ", "")),
        (EmbeddingGemma(), new("task: search result | query: ", "title: none | text: ")),
        (Nomic(), new("search_query: ", "search_document: ")),
        (E5(), new("query: ", "passage: ")),
        (Arctic2(), new("query: ", "")),
        (Represented(), new(Represent, "")),
        (Jina5(), new("Query: ", "Document: ")),
        (Jina3(), new("Represent the query for retrieving evidence documents: ", "Represent the document for retrieval: ")),
        (Lfm(), new("query: ", "document: ")),
    ];

    /// <param name="names">What the file calls itself, and its own name, because older files say little.</param>
    public static SearchWords For(params string?[] names) =>
        names.OfType<string>().Select(n => Separators().Replace(n, "-").ToLowerInvariant())
            .Select(name => Known.FirstOrDefault(k => k.Name.IsMatch(name)).Words).FirstOrDefault(w => w is not null) ?? None;

    [GeneratedRegex(@"[\s_.-]+")]
    private static partial Regex Separators();

    [GeneratedRegex("qwen3-embedding")]
    private static partial Regex Qwen();

    [GeneratedRegex(@"\be5\b.*instruct|\bgte-qwen2.*instruct")]
    private static partial Regex Instructed();

    [GeneratedRegex("embedding-?gemma|gemma-embedding")]
    private static partial Regex EmbeddingGemma();

    [GeneratedRegex("nomic-embed-text|nomic-bert")]
    private static partial Regex Nomic();

    [GeneratedRegex(@"\be5\b")]
    private static partial Regex E5();

    [GeneratedRegex("arctic-embed-[ml]-v2")]
    private static partial Regex Arctic2();

    [GeneratedRegex("arctic-embed|bge-(small|base|large)-en|mxbai-embed-large")]
    private static partial Regex Represented();

    [GeneratedRegex("jina-embeddings-v5")]
    private static partial Regex Jina5();

    [GeneratedRegex("jina-(embeddings|bert)-v3")]
    private static partial Regex Jina3();

    [GeneratedRegex("lfm2-5-embedding")]
    private static partial Regex Lfm();
}
