using System.Globalization;

namespace Sarunio.Core.Recall;

/// <summary>
/// How close two texts have to be to count as being about the same thing. Scores mean something else with each embedding
/// model: with some, texts that have nothing to do with each other score 0.3, with others 0.85. So a model is measured when
/// it is loaded, with a few texts of which it is known what belongs together.
/// </summary>
/// <param name="Typical">What unrelated texts of everyday talk score, for when there are too few to tell.</param>
/// <param name="Minimum">Below this nothing counts as being about the same thing.</param>
/// <param name="Margin">
/// What is recalled must also score this much above the middle of all that could be: that it stands out says more than its
/// score.
/// </param>
/// <param name="Highest">
/// The margin never asks for more than this. Otherwise a user who talks about their cat in every conversation would never
/// hear about it again, because nothing stands out.
/// </param>
public sealed record RecallLimits(double Typical, double Minimum, double Margin, double Highest)
{
    /// <summary>For a model that was not measured: about what most of them need.</summary>
    public static RecallLimits Usual { get; } = new(0.35, 0.4, 0.1, 0.5);

    /// <summary>A model that tells the texts apart by less than this does not know what they are about.</summary>
    private const double SmallestDifference = 0.01;

    /// <summary>Exchanges as they are remembered, each with something the user may say about it later.</summary>
    private static readonly (string Memory, string Question)[] Pairs =
    [
        ("Peter: I planted tomatoes on the balcony.\nMira: Are they growing well?\nPeter: The first ones are turning red.", "How are the vegetables I am growing?"),
        ("Peter: My brother moved to Canada.\nMira: Do you miss him?\nPeter: We talk every weekend.", "I had a long call with my brother."),
        ("Peter: I ran my first marathon.\nMira: How long did it take you?\nPeter: Almost five hours.", "I want to get faster at long races."),
        ("Peter: The heating in our house is broken.\nMira: Is someone coming to fix it?\nPeter: On Thursday, they said.", "It is freezing at home."),
        ("Peter: I am reading a book about pirates.\nMira: Is it exciting?\nPeter: I cannot put it down.", "I finished that novel yesterday."),
        ("Peter: Our dog ran away in the park.\nMira: Did you find him?\nPeter: A neighbour brought him back.", "The dog was naughty again on our walk."),
        ("Peter: I burned the soup last night.\nMira: Were you not watching it?\nPeter: I fell asleep on the sofa.", "I tried to cook dinner again."),
        ("Peter: I have to give a speech at the office.\nMira: What about?\nPeter: Our plans for next year.", "I am nervous about talking in front of my colleagues."),
    ];

    /// <summary>Takes less than a second with a small model on the processor.</summary>
    /// <returns>Null when the model cannot tell what belongs together, so nothing it finds would be of use.</returns>
    public static async Task<RecallLimits?> MeasureAsync(IEmbeddingEngine engine, SearchWords words, CancellationToken ct)
    {
        var vectors = await engine.EmbedAsync([.. Pairs.Select(p => words.Memory + p.Memory), .. Pairs.Select(p => words.Question + p.Question)], ct).ConfigureAwait(false);
        var all = vectors.Select(RecallIndex.Normalize).ToList();
        double Score(int question, int memory) => RecallIndex.Dot(all[Pairs.Length + question], all[memory]);

        var places = Enumerable.Range(0, Pairs.Length).ToList();
        var same = places.Average(i => Score(i, i));
        var other = places.Average(q => places.Where(m => m != q).Average(m => Score(q, m)));
        return same - other >= SmallestDifference ? Between(other, same) : null;
    }

    /// <summary>
    /// The shares were tried with 29 questions about 18 memories, and 15 remarks about nothing in particular: 21 questions
    /// found theirs, and one remark in 15 recalled something. The usual limits found 19, and one in four recalled something.
    /// </summary>
    /// <param name="other">What texts score that have nothing to do with each other.</param>
    /// <param name="same">What texts score that are about the same thing.</param>
    internal static RecallLimits Between(double other, double same)
    {
        var difference = same - other;
        return new(other, other + (0.55 * difference), 0.5 * difference, other + (0.95 * difference));
    }

    /// <param name="middle">The middle score of all that could be recalled; null when there are too few to tell.</param>
    public double ThresholdFor(double? middle) => Math.Max(Minimum, Math.Min((middle ?? Typical) + Margin, Highest));

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"at least {Minimum:F2}, and {Margin:F2} above the middle, but never more than {Highest:F2}");
}
