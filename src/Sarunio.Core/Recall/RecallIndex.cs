using System.Globalization;
using System.Numerics;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Recall;

public enum RecallKind
{
    /// <summary>Some messages of an earlier conversation, or of an earlier part of this one.</summary>
    Passage,

    /// <summary>A lasting fact about the user that did not fit into the prompt.</summary>
    Fact,

    /// <summary>Lore with keys, of which none was said.</summary>
    Lore,
}

/// <summary>Something found because it is about what is being talked about.</summary>
/// <param name="Score">How close it is, from -1 to 1.</param>
/// <param name="Origin">Where it comes from, in words for the debug log.</param>
public sealed record RecallHit(RecallKind Kind, string Text, double Score, string Origin)
{
    /// <summary>When a passage was said; null for facts and lore, and where it is not known.</summary>
    public DateTimeOffset? SaidAt { get; init; }

    public long ConversationId { get; init; }

    public int FirstMessage { get; init; }
}

/// <summary>
/// Finds what a character said or knows about the same thing as the latest words, whatever words were used then. Vectors
/// are made in the background, and again only when a text changes; finding uses the ones that are there. Not safe for
/// <see cref="IndexAsync"/> and <see cref="FindAsync"/> at the same time; <see cref="Prepare"/> may come at any time.
/// </summary>
/// <param name="model">Names the embedding model, because vectors of different models cannot be compared.</param>
/// <param name="conversationId">The conversation that goes on.</param>
/// <param name="store">Where vectors are kept; null keeps them in memory only.</param>
public sealed class RecallIndex(IEmbeddingEngine engine, string model, Character character, string userName, long conversationId, ChatHistoryStore? store)
{
    /// <summary>At most so many of each kind are recalled at once.</summary>
    private const int MostPassages = 4;
    private const int MostFacts = 3;
    private const int MostLore = 2;

    /// <summary>Vectors of short texts that may be asked for again, such as the last reply.</summary>
    private const int KeptQueries = 8;

    /// <summary>Characters of one text at most. Embedding engines take a limited number of tokens, and the start says what a text is about.</summary>
    private const int LongestText = 2000;

    /// <summary>
    /// The user's words count more than the reply they answer. The reply only helps: short words such as "yes, that one"
    /// say what they are about through it, but a reply about something else must not hide what the words are about.
    /// </summary>
    private const double UserWeight = 0.7;

    private readonly Lock _lock = new();
    private readonly List<StoredPassage> _passages = [];
    private readonly Dictionary<int, (Passage Passage, float[] Vector)> _current = [];
    private readonly Dictionary<string, float[]> _facts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float[]> _lore = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<float[]>> _queries = new(StringComparer.Ordinal);
    private readonly Queue<string> _queryOrder = new();
    private Character _character = character;
    private int _currentForgotten;
    private Task? _loading;

    /// <summary>How close something has to be to be recalled, which is different for each model.</summary>
    public RecallLimits Limits { get; init; } = RecallLimits.Usual;

    /// <summary>What the model wants to read before a text.</summary>
    public SearchWords Words { get; init; } = SearchWords.None;

    /// <summary>With fewer candidates their middle score says little.</summary>
    private const int FewestToCompare = 8;

    /// <summary>Returns every candidate with its score, also those that are not close enough. For finding out why.</summary>
    public bool KeepsAll { get; set; }

    /// <summary>What a text needed to score at the last <see cref="FindAsync"/>, for the debug log.</summary>
    public double LastThreshold { get; private set; }

    /// <summary>Names the model the vectors come from.</summary>
    public string Model => model;

    /// <summary>What vectors of a model are stored under: its file name, which stays when the library entry is renamed.</summary>
    public static string NameOf(Models.ModelEntry entry) => Path.GetFileName(entry.Source.Path) is { Length: > 0 } name ? name : entry.Id;

    /// <summary>True once what was stored has been read.</summary>
    public bool IsLoaded => _loading is { IsCompletedSuccessfully: true };

    /// <summary>How many passages, facts and lore have vectors now, and how many still wait for one.</summary>
    public (int Ready, int Waiting) Count
    {
        get
        {
            lock (_lock)
            {
                var ready = _passages.Count(p => p.Vector is not null) + _current.Count + _facts.Count + _lore.Count;
                return (ready, _passages.Count(p => p.Vector is null));
            }
        }
    }

    /// <summary>Reads what was stored. Does it once; later calls wait for the first.</summary>
    public Task LoadAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            return (_loading is null or { IsFaulted: true } or { IsCanceled: true } ? _loading = LoadStoredAsync(ct) : _loading).WaitAsync(ct);
        }
    }

    /// <summary>The same character with other lore or settings.</summary>
    public void ChangeCharacter(Character changed)
    {
        lock (_lock)
        {
            _character = changed;
        }
    }

    /// <summary>
    /// Makes the vectors that are missing, one text at a time so it can stop soon when the user speaks. Call it when the
    /// app has nothing else to do; cancel it before <see cref="FindAsync"/>.
    /// </summary>
    /// <param name="messages">Everything said in the conversation that goes on.</param>
    /// <param name="facts">The lasting facts there are now.</param>
    /// <returns>How many vectors were made.</returns>
    public async Task<int> IndexAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<string> facts, CancellationToken ct)
    {
        await LoadAsync(ct).ConfigureAwait(false);
        Character current;
        lock (_lock)
        {
            current = _character;
        }

        var made = 0;
        made += await IndexMeaningAsync(ChatHistoryStore.LoreKind, KeyedLore(current), _lore, ct).ConfigureAwait(false);
        if (!current.RemembersUser)
        {
            return made;
        }

        made += await IndexMeaningAsync(ChatHistoryStore.FactKind, facts, _facts, ct).ConfigureAwait(false);

        // This conversation's earlier part first: it is the most likely to come up again.
        var forgotten = Math.Min(_currentForgotten, messages.Count);
        foreach (var passage in Passages.Cut([.. messages.Skip(forgotten)], userName, current.Name, includeOpen: false, offset: forgotten))
        {
            lock (_lock)
            {
                if (_current.TryGetValue(passage.FirstMessage, out var known) && known.Passage == passage)
                {
                    continue;
                }
            }

            var vector = await EmbedOneAsync(Words.Memory, passage.Text, ct).ConfigureAwait(false);
            lock (_lock)
            {
                _current[passage.FirstMessage] = (passage, vector);
            }

            made++;
            if (store is not null)
            {
                await store.SavePassageVectorsAsync(conversationId, [(passage, vector)], model, ct).ConfigureAwait(false);
            }
        }

        // Then the newest conversations.
        while (true)
        {
            StoredPassage? next;
            lock (_lock)
            {
                next = _passages.Where(p => p.Vector is null).MaxBy(p => (p.ConversationId, p.Passage.FirstMessage));
            }

            if (next is null)
            {
                return made;
            }

            var vector = await EmbedOneAsync(Words.Memory, next.Passage.Text, ct).ConfigureAwait(false);
            lock (_lock)
            {
                var index = _passages.IndexOf(next);
                if (index >= 0)
                {
                    _passages[index] = next with { Vector = vector };
                }
            }

            made++;
            if (store is not null)
            {
                await store.SavePassageVectorsAsync(next.ConversationId, [(next.Passage, vector)], model, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Starts making the vector of a text that will be looked for soon, such as the reply the user is answering.</summary>
    public void Prepare(string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            _ = QueryAsync(text);
        }
    }

    /// <summary>Finds what is closest to the latest words. Uses only vectors that are already there.</summary>
    /// <param name="userWords">What the user just said.</param>
    /// <param name="lastReply">The reply the user answers; null when there is none.</param>
    /// <param name="sentFrom">Messages of this conversation from here on are in the prompt word for word, so recalling them adds nothing.</param>
    /// <param name="facts">The lasting facts there are now.</param>
    /// <param name="shownFacts">Facts that are in the prompt already.</param>
    /// <param name="activeLore">Lore that is in the prompt already.</param>
    /// <returns>The best first; empty when nothing is close enough, or what was stored has not been read yet.</returns>
    public async Task<IReadOnlyList<RecallHit>> FindAsync(string userWords, string? lastReply, int sentFrom, IReadOnlyList<string> facts,
        IReadOnlyCollection<string> shownFacts, IReadOnlyCollection<string> activeLore, DateTimeOffset now, CancellationToken ct)
    {
        if (!IsLoaded || string.IsNullOrWhiteSpace(userWords))
        {
            return [];
        }

        var user = await QueryAsync(userWords).WaitAsync(ct).ConfigureAwait(false);
        var reply = string.IsNullOrWhiteSpace(lastReply) ? null : await QueryAsync(lastReply).WaitAsync(ct).ConfigureAwait(false);
        double Score(float[] vector)
        {
            var byWords = Dot(user, vector);
            return reply is null ? byWords : Math.Max(byWords, (UserWeight * byWords) + ((1 - UserWeight) * Dot(reply, vector)));
        }

        List<RecallHit> passages = [], others = [], lore = [];
        lock (_lock)
        {
            if (_character.RemembersUser)
            {
                passages = [.. _passages.Where(p => p.Vector is not null)
                    .Select(p => new RecallHit(RecallKind.Passage, p.Passage.Text, Score(p.Vector!), $"conversation {p.ConversationId}, messages {p.Passage.FirstMessage + 1} to {p.Passage.End}")
                    {
                        SaidAt = p.SaidAt,
                        ConversationId = p.ConversationId,
                        FirstMessage = p.Passage.FirstMessage,
                    })
                    .Concat(_current.Values.Where(c => c.Passage.End <= sentFrom)
                        .Select(c => new RecallHit(RecallKind.Passage, c.Passage.Text, Score(c.Vector), $"this conversation, messages {c.Passage.FirstMessage + 1} to {c.Passage.End}")
                        {
                            ConversationId = conversationId,
                            FirstMessage = c.Passage.FirstMessage,
                        }))];
                others = [.. facts.Where(f => !shownFacts.Contains(f) && _facts.ContainsKey(f))
                    .Select(f => new RecallHit(RecallKind.Fact, f, Score(_facts[f]), "a lasting fact that did not fit"))];
            }

            lore = [.. KeyedLore(_character).Where(l => !activeLore.Contains(l) && _lore.ContainsKey(l))
                .Select(l => new RecallHit(RecallKind.Lore, l, Score(_lore[l]), "lore whose keys were not said"))];
        }

        var scores = passages.Concat(others).Concat(lore).Select(h => h.Score).Where(s => !double.IsNaN(s)).Order().ToList();
        var threshold = LastThreshold = Limits.ThresholdFor(scores.Count >= FewestToCompare ? scores[scores.Count / 2] : null);
        IEnumerable<RecallHit> Best(List<RecallHit> all, int most) => KeepsAll ? all : all.Where(h => h.Score >= threshold).OrderByDescending(h => h.Score).Take(most);
        return [.. Best(passages, MostPassages).Concat(Best(others, MostFacts)).Concat(Best(lore, MostLore)).OrderByDescending(h => h.Score)];
    }

    /// <summary>Says how long ago something was said, as the character would.</summary>
    public static string DescribeAge(DateTimeOffset? saidAt, DateTimeOffset now)
    {
        if (saidAt is not { } said)
        {
            return "some time ago";
        }

        var days = (now.ToLocalTime().Date - said.ToLocalTime().Date).Days;
        return days switch
        {
            <= 0 => "earlier today",
            1 => "yesterday",
            < 14 => string.Create(CultureInfo.InvariantCulture, $"{days} days ago"),
            < 60 => string.Create(CultureInfo.InvariantCulture, $"{days / 7} weeks ago"),
            < 730 => string.Create(CultureInfo.InvariantCulture, $"{days / 30} months ago"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{days / 365} years ago"),
        };
    }

    /// <summary>Lore without keys is always in the prompt, so only lore with keys can be found.</summary>
    private static string[] KeyedLore(Character character) =>
        [.. character.Lore.Where(l => !string.IsNullOrWhiteSpace(l.Text) && l.Keys.Any(k => !string.IsNullOrWhiteSpace(k))).Select(l => l.Text.Trim()).Distinct()];

    private async Task LoadStoredAsync(CancellationToken ct)
    {
        if (store is null)
        {
            return;
        }

        string name;
        lock (_lock)
        {
            name = _character.Name;
        }

        var stored = await store.LoadRecallAsync(_character.Id, conversationId, model, userName, name, ct).ConfigureAwait(false);
        lock (_lock)
        {
            var size = stored.Passages.Select(p => p.Vector?.Length).Concat(stored.Facts.Values.Select(v => (int?)v.Length)).FirstOrDefault(l => l is not null);

            // Another file under the same name makes vectors of another size, which must be made again.
            _passages.AddRange(stored.Passages.Select(p => p.Vector is { } v && v.Length != size ? p with { Vector = null } : p));
            foreach (var (text, vector) in stored.Facts.Where(f => f.Value.Length == size || size is null))
            {
                _facts[text] = vector;
            }

            foreach (var (text, vector) in stored.Lore.Where(f => f.Value.Length == size || size is null))
            {
                _lore[text] = vector;
            }

            _currentForgotten = stored.CurrentForgottenCount;
        }
    }

    private async Task<int> IndexMeaningAsync(string kind, IReadOnlyList<string> texts, Dictionary<string, float[]> known, CancellationToken ct)
    {
        List<string> missing;
        bool hasStale;
        lock (_lock)
        {
            missing = [.. texts.Where(t => !known.ContainsKey(t)).Distinct()];
            hasStale = known.Keys.Any(k => !texts.Contains(k));
            foreach (var stale in known.Keys.Where(k => !texts.Contains(k)).ToList())
            {
                known.Remove(stale);
            }
        }

        var made = new List<(string, float[])>();
        try
        {
            foreach (var text in missing)
            {
                var vector = await EmbedOneAsync(Words.Memory, text, ct).ConfigureAwait(false);
                made.Add((text, vector));
                lock (_lock)
                {
                    known[text] = vector;
                }
            }
        }
        finally
        {
            if (store is not null && (made.Count > 0 || hasStale))
            {
                await store.SaveMeaningVectorsAsync(_character.Id, kind, made, texts.ToHashSet(StringComparer.Ordinal), model, CancellationToken.None).ConfigureAwait(false);
            }
        }

        return made.Count;
    }

    private Task<float[]> QueryAsync(string text)
    {
        lock (_lock)
        {
            if (_queries.TryGetValue(text, out var known) && !known.IsFaulted && !known.IsCanceled)
            {
                return known;
            }

            var query = EmbedOneAsync(Words.Question, text, CancellationToken.None);
            _queries[text] = query;
            _queryOrder.Enqueue(text);
            while (_queryOrder.Count > KeptQueries)
            {
                _queries.Remove(_queryOrder.Dequeue());
            }

            return query;
        }
    }

    private async Task<float[]> EmbedOneAsync(string words, string text, CancellationToken ct)
    {
        var vectors = await engine.EmbedAsync([words + (text.Length <= LongestText ? text : text[..LongestText])], ct).ConfigureAwait(false);
        return vectors.Count == 1 ? Normalize(vectors[0]) : throw new EngineException("The embedding model gave no answer.");
    }

    /// <summary>To length 1, so comparing two is one product.</summary>
    internal static float[] Normalize(float[] vector)
    {
        var length = Math.Sqrt(Dot(vector, vector));
        return length is 0 or double.NaN ? vector : [.. vector.Select(v => (float)(v / length))];
    }

    internal static double Dot(float[] a, float[] b)
    {
        if (a.Length != b.Length)
        {
            return double.NaN;
        }

        var sum = Vector<float>.Zero;
        var i = 0;
        for (; i <= a.Length - Vector<float>.Count; i += Vector<float>.Count)
        {
            sum += new Vector<float>(a, i) * new Vector<float>(b, i);
        }

        double total = Vector.Sum(sum);
        for (; i < a.Length; i++)
        {
            total += a[i] * b[i];
        }

        return total;
    }
}
