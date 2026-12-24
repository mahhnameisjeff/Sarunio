namespace Sarunio.Core.Characters;

/// <summary>Several characters who talk with the user together. Kept in history.db, so it is as private as what is said.</summary>
public sealed record Scene
{
    public const int FewestCharacters = 2;
    public const int MostCharacters = 4;

    /// <summary>No folder can be called that, so a scene never has the id of a character.</summary>
    private const string IdStart = "scene:";

    /// <summary>Its conversations are stored under it, like those of a character under theirs.</summary>
    public required string Id { get; init; }

    /// <summary>Empty for the names of those who are there.</summary>
    public string Name { get; init; } = "";

    /// <summary>Who is there, in the order the user chose.</summary>
    public IReadOnlyList<string> CharacterIds { get; init; } = [];

    /// <summary>Where they are and what is happening. May contain {{user}}.</summary>
    public string Setting { get; init; } = "";

    /// <summary>They also describe what they do; see <see cref="Character.Narrates"/>. Theirs does not count here.</summary>
    public bool Narrates { get; init; }

    public DateTimeOffset MadeAt { get; init; }

    public static string CreateId() => IdStart + Guid.NewGuid().ToString("N")[..12];

    public static bool IsScene(string? id) => id?.StartsWith(IdStart, StringComparison.Ordinal) == true;
}

/// <summary>A scene cannot begin. The message is for the user.</summary>
public sealed class SceneException(string message) : Exception(message);

/// <summary>A scene with everybody who is in it.</summary>
public sealed record Cast
{
    /// <summary>Words in a name that say nothing about who is meant.</summary>
    private static readonly HashSet<string> EmptyWords = new(StringComparer.OrdinalIgnoreCase) { "the", "and", "old", "young", "little", "big", "von", "van", "der", "del" };

    private Cast(Scene scene, IReadOnlyList<Character> members) => (Scene, Members) = (scene, members);

    public Scene Scene { get; private init; }

    public IReadOnlyList<Character> Members { get; private init; }

    /// <param name="characters">Everyone there is; those who are not in the scene are left out.</param>
    /// <exception cref="SceneException">Too few of them are left, or two have the same name.</exception>
    public static Cast Of(Scene scene, IEnumerable<Character> characters)
    {
        var known = characters.DistinctBy(c => c.Id).ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var members = scene.CharacterIds.Distinct(StringComparer.OrdinalIgnoreCase).Select(known.GetValueOrDefault).OfType<Character>().Take(Scene.MostCharacters).ToList();
        if (members.Count < Scene.FewestCharacters)
        {
            throw new SceneException((members.Count == 0 ? "Nobody who was in this scene is there any more." : $"Only {members[0].Name} is left in this scene.")
                + " Choose who else is in it, or delete the scene.");
        }

        if (members.GroupBy(m => m.Name.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } same)
        {
            throw new SceneException($"Two characters in this scene are called {same.Key}. Give one of them another name on the Characters screen, so everyone knows who is meant.");
        }

        return new Cast(scene, members);
    }

    /// <summary>For example "Emma, Mira and Viktor".</summary>
    public string Names => Join([.. Members.Select(m => m.Name)]);

    public string Title => string.IsNullOrWhiteSpace(Scene.Name) ? Names : Scene.Name.Trim();

    /// <summary>The scene as if it were one character, for everything that is the same for both.</summary>
    public Character ToCharacter() => new()
    {
        Id = Scene.Id,
        Name = Names,
        Scenario = Scene.Setting,
        Narrates = Scene.Narrates,
        Lore = [.. Members.SelectMany(m => m.Lore.Select(l => l with { Text = l.Text.Replace("{{char}}", m.Name, StringComparison.OrdinalIgnoreCase) }))],
        RemembersUser = Members.Any(m => m.RemembersUser),

        // What the user is for some of them, they are for everybody in the scene.
        KnowsAboutUser = Members.All(m => m.KnowsAboutUser),
        Pronunciations = [.. Members.SelectMany(m => m.Pronunciations)],
    };

    /// <summary>What somebody may be called: the whole name, or one word of it when nobody else has it. Longest first.</summary>
    public IReadOnlyList<(string Name, Character Member)> CallNames
    {
        get
        {
            var words = Members.SelectMany(m => m.Name.Split([' ', '-', '"', '\''], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(w => w.Length >= 3 && !EmptyWords.Contains(w)).Select(w => (Name: w, Member: m)))
                .GroupBy(w => w.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Select(w => w.Member.Id).Distinct().Count() == 1).Select(g => g.First());
            return [.. Members.Select(m => (Name: m.Name.Trim(), Member: m)).Concat(words).DistinctBy(n => n.Name.ToUpperInvariant()).OrderByDescending(n => n.Name.Length)];
        }
    }

    /// <summary>Compares what would be stored, because records do not look into lists.</summary>
    public bool IsSameAs(Cast other) => JsonStore.Serialize(Scene) == JsonStore.Serialize(other.Scene)
        && Members.Count == other.Members.Count && Members.Zip(other.Members).All(p => p.First.IsSameAs(p.Second));

    internal static string Join(IReadOnlyList<string> names) => names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";
}
