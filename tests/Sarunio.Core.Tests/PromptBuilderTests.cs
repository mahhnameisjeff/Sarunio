using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Tests;

public class PromptBuilderTests
{
    private static readonly Character Mira = new()
    {
        Id = "mira",
        Name = "Mira",
        Persona = "{{char}} is a smuggler.",
        Scenario = "{{user}} owes {{CHAR}} money.",
        Greeting = " You're late, {{user}}. ",
        Style = "Never speak for {{user}}.",
        Lore =
        [
            new() { Keys = ["harbor", "docks"], Text = "The Gull family runs the harbor." },
            new() { Keys = ["ale"], Text = "{{char}} hates ale." },
            new() { Keys = ["", " "], Text = "Always known." },
            new() { Keys = ["C++"], Text = "Punctuation is fine." },
        ],
    };

    private static ChatMessage User(string text) => new(ChatRole.User, text);

    private static ChatMessage Assistant(string text) => new(ChatRole.Assistant, text);

    private static string Instructions(params ChatMessage[] history) => PromptBuilder.Build(Mira, history, "Peter")[0].Text;

    [Fact]
    public void Instructions_HoldTheCharacterWithNamesFilledIn()
    {
        var messages = PromptBuilder.Build(Mira, [User("Hello")], "Peter");

        Assert.Equal(ChatRole.System, messages[0].Role);
        Assert.Contains("You are Mira, talking with Peter.", messages[0].Text);
        Assert.Contains("About Mira:\nMira is a smuggler.", messages[0].Text);
        Assert.Contains("Peter owes Mira money.", messages[0].Text);
        Assert.Contains("Never speak for Peter.", messages[0].Text);
        Assert.DoesNotContain("{{", messages[0].Text);
        Assert.Equal([User("Hello")], messages.Skip(1));
    }

    [Theory]
    [InlineData(false, "(Peter has just taken a picture of this moment, and you noticed.", "(Peter lets you see the picture")]
    [InlineData(true, "(Earlier Peter took a picture, and you noticed.", "(Earlier Peter took a picture and let you see it.")]
    public void Picture_IsKnown_AndWhatItShowsIsSaidWhenItIsSeen(bool isEarlier, string taken, string shown)
    {
        Assert.StartsWith(taken, PromptBuilder.PictureTaken(Mira, "Peter", isEarlier));
        Assert.Contains("You have not seen the picture", PromptBuilder.PictureTaken(Mira, "Peter", isEarlier));

        var text = PromptBuilder.PictureShown(Mira, "Peter", "{{char}}, counting coins", isEarlier);
        Assert.StartsWith(shown, text);
        Assert.EndsWith("It shows: Mira, counting coins)", text);
    }

    [Fact]
    public void AboutTheUser_IsKnownAsTheUsersOwnWords_UnlessTheCharacterIsNotToKnow()
    {
        string With(Character character, string? about) => PromptBuilder.BuildInstructions(character, "Peter", [], "", aboutUser: about);

        var known = With(Mira, " I am a nurse and have two cats.\n");
        Assert.Contains("What Peter has told you about themselves. In these words \"I\" is Peter, not you.", known);
        Assert.Contains("\n\"I am a nurse and have two cats.\"", known);

        // Whoever writes nothing, or plays somebody else, has the prompt from before.
        Assert.Equal(With(Mira, null), With(Mira, "  "));
        Assert.Equal(With(Mira, null), With(Mira with { KnowsAboutUser = false }, "I am a nurse."));
    }

    [Fact]
    public void Scene_IsWhereTheyAreNow_AndTheScenarioIsHowItBegan()
    {
        // With the scenario as the scene, models went on about a place they had left long ago.
        var emma = new Character { Id = "emma", Name = "Emma", Scenario = "{{char}} is on the couch." };
        var moved = PromptBuilder.BuildInstructions(emma, "Peter", [], "They drove to the sea.", place: "Emma and Peter are on the beach.");
        Assert.Contains("Scene:\nEmma and Peter are on the beach.\n\n", moved);
        Assert.EndsWith("so far:\nAt first: Emma is on the couch.\nThey drove to the sea.", moved);

        var before = PromptBuilder.BuildInstructions(emma, "Peter", [], "They talked.", place: "");
        Assert.Contains("Scene:\nEmma is on the couch.\n\n", before);
        Assert.EndsWith("so far:\nThey talked.", before);
        Assert.EndsWith("so far:\nThey talked.", PromptBuilder.BuildInstructions(emma with { Scenario = "" }, "Peter", [], "They talked.", place: "Emma and Peter are on the beach."));
    }

    [Fact]
    public void Instructions_LeaveOutEmptyParts()
    {
        var text = PromptBuilder.Build(new Character { Id = "x", Name = "X" }, [User("Hi")], "Peter")[0].Text;

        Assert.DoesNotContain("Scene:", text);
        Assert.DoesNotContain("Background", text);
        Assert.StartsWith("How you talk:\nTalk out loud", Assert.Single(text.Split("\n\n")[1..]));
    }

    [Theory]
    [InlineData("Meet me at the HARBOR.", true, false)]
    [InlineData("The docks, then.", true, false)]
    [InlineData("Harbored a tale?", false, false)]
    [InlineData("An ale at the docks!", true, true)]
    public void Lore_AppearsWhenAKeyIsMentionedAsAWord(string words, bool harbor, bool ale)
    {
        var text = Instructions(User(words));

        Assert.Equal((harbor, ale), (text.Contains("The Gull family"), text.Contains("Mira hates ale.")));
        Assert.Contains("Always known", text);
    }

    [Fact]
    public void Lore_StaysOnceMentionedByEitherSide_SoThePromptStartIsStable()
    {
        var before = Instructions(Assistant("The docks are watched."), User("Why?"));
        var later = Instructions(Assistant("The docks are watched."), User("Why?"), Assistant("Guards."), User("I see."));

        Assert.Contains("The Gull family", before);
        Assert.Equal(before, later);
    }

    [Fact]
    public void Lore_KeysMayContainPunctuation() => Assert.Contains("Punctuation is fine.", Instructions(User("Do you know C++?")));

    [Fact]
    public void Roles_AlwaysAlternateStartingWithTheUser()
    {
        var greeting = PromptBuilder.Greeting(Mira, "Peter")!;
        Assert.Equal(Assistant("You're late, Peter."), greeting);

        // The second reply was interrupted before its first word.
        var messages = PromptBuilder.Build(Mira, [greeting, User("Sorry."), Assistant("  "), User("Really.")], "Peter");

        Assert.Equal([ChatRole.System, ChatRole.User, ChatRole.Assistant, ChatRole.User], messages.Select(m => m.Role));
        Assert.Equal("Sorry.\nReally.", messages[^1].Text);
    }

    [Fact]
    public void FactsWithoutKeys_AreKnown_AndTheTopicOfTheMomentComesFirstWhenThereAreTooMany()
    {
        var lore = new ActiveLore(Mira with { Lore = [new() { Text = "Her sister Anna sails." }, new() { Text = "The tavern burned down." }, new() { Text = "She fears spiders." }] });
        Assert.Equal(3, lore.GetTexts().Count);

        lore.Add("Are there SPIDERS here?");

        Assert.Equal(3, lore.GetTexts().Count);
        Assert.Equal(["She fears spiders."], lore.GetTexts(maxLength: 25));
    }

    [Fact]
    public void Opening_AsksForOwnWords_AndMentionsMemoryOnlyWhenThereIsSome()
    {
        var opening = PromptBuilder.Opening(Mira, "Peter", remembers: true);
        Assert.Equal(ChatRole.User, opening.Role);
        Assert.Contains("You have met Peter before.", opening.Text);
        Assert.Contains("You're late, Peter.", opening.Text);
        var first = PromptBuilder.Opening(Mira with { Greeting = "" }, "Peter", remembers: false).Text;
        Assert.DoesNotContain("before", first);
        Assert.DoesNotContain("example", first);
    }

    [Fact]
    public void Narration_IsAskedForOnlyWhenWanted()
    {
        Assert.Contains("Do not describe actions", Instructions(User("Hi")));
        var narrated = PromptBuilder.Build(Mira with { Narrates = true }, [User("Hi")], "Peter")[0].Text;
        Assert.DoesNotContain("Do not describe actions", narrated);
        Assert.Contains("*Mira looks up from the book.*", narrated);
        Assert.Contains("Never describe what Peter does", narrated);
    }

    [Theory]
    [InlineData("*She looks up.* You are late.", "[She looks up.]| You are late.")]
    [InlineData("Sit. *Pours a drink. Slowly.* Drink!", "Sit. |[Pours a drink. Slowly.]| Drink!")]
    [InlineData("Sit. *Pours a dr", "Sit. |[Pours a dr]")]
    [InlineData("Sit. *", "Sit. ")]
    [InlineData("*Looks up\nHello.", "[Looks up]|\nHello.")]
    [InlineData("This is **very** bad.", "This is |very| bad.")]
    [InlineData("It is 5 * 3 coins.", "It is 5 * 3 coins.")]
    [InlineData("No stars.", "No stars.")]
    [InlineData("", "")]
    public void Narration_IsToldFromSpeech(string text, string expected) =>
        Assert.Equal(expected, string.Join('|', Conversation.Narration.Split(text).Select(p => p.IsNarration ? $"[{p.Text}]" : p.Text)));

    [Theory]
    [InlineData("*She looks up.* You are late. *Sighs.* Sit.", "[She looks up.]|You are late.|[Sighs.]|Sit.", "You are late. Sit.")]
    [InlineData("I *never* said that.", "I [never] said that.", "I never said that.")]
    [InlineData("*Never* say that. Come here *waves* , friend.", "[Never] say that. Come here [waves] , friend.", "Never say that. Come here waves , friend.")]
    [InlineData("This is **very** bad.", "This is very bad.", "This is very bad.")]
    [InlineData("*Only nods.*", "[Only nods.]", "*Only nods.*")]
    [InlineData("请坐。*她倒了一杯酒。*喝吧。", "请坐。|[她倒了一杯酒。]|喝吧。", "请坐。 喝吧。")]
    [InlineData("Sit. *Pours a", "Sit.|[Pours a]", "Sit.")]
    [InlineData("", "", "")]
    public void Narration_StandsOnItsOwnLines_AndCanBeTakenOut(string text, string blocks, string said)
    {
        Assert.Equal(blocks, string.Join('|', Conversation.Narration.SplitBlocks(text).Select(b => string.Concat(b.Select(p => p.IsNarration ? $"[{p.Text}]" : p.Text)))));
        Assert.Equal(said, Conversation.Narration.RemoveFrom(text));
    }

    [Fact]
    public void Greeting_IsOptional() => Assert.Null(PromptBuilder.Greeting(Mira with { Greeting = " " }, "Peter"));
}
