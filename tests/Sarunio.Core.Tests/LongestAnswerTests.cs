using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Tests;

/// <summary>What is kept of an answer that the engine stopped at the longest length, within a word.</summary>
public sealed class LongestAnswerTests
{
    private static readonly Character Mira = new() { Id = "mira", Name = "Mira", Persona = "{{char}} is a smuggler.", Changes = ["{{char}} has short hair."] };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A text of exactly this length, which ends in the middle of something.</summary>
    private static string Cut(string start, int length, string end) => start.PadRight(length - end.Length, 'x') + end;

    [Fact]
    public void OnlyWhatIsFinished_IsTaken()
    {
        Assert.Equal("red braid, leather", LongestAnswer.TakePhrases("red braid, leather, t", 21));
        Assert.Equal("red braid, leather, t", LongestAnswer.TakePhrases("red braid, leather, t", 40));
        Assert.Equal("They met. They drank!", LongestAnswer.TakeSentences("They met. They drank! Then th", 29));
        Assert.Equal("They met. They drank!", LongestAnswer.TakeSentences("They met. They drank!", 21));

        // One sentence without an end keeps its whole words, and one word stays.
        Assert.Equal("They went to the…", LongestAnswer.TakeSentences("They went to the har", 20));
        Assert.Equal("xxxxx", LongestAnswer.TakeSentences("xxxxx", 5));
        Assert.Equal("xxxxx", LongestAnswer.TakePhrases("xxxxx", 5));
        Assert.Equal("", LongestAnswer.TakeSentences("", 5));
    }

    [Fact]
    public async Task Portrait_HasNoHalfWords_AndKnowsWhatWasChanged()
    {
        var engine = new PictureTests.FakeWriter($$"""{"person":"{{Cut("smuggler, tall", 160, ", t")}}","face":"scar","clothes":"","background":"","style":""}""");
        Assert.Equal($"portrait, head and shoulders, {Cut("smuggler, tall", 157, "")}, scar", await PortraitPrompter.WriteAsync(engine, new SamplerSettings(), Mira, Ct));
        Assert.Contains("Mira is a smuggler.\nChanged since", engine.Asked[0].Request);
        Assert.Contains("Mira has short hair.", engine.Asked[0].Request);
    }

    [Fact]
    public async Task RulesAndNewCharacters_EndWithAWholeSentence()
    {
        var rule = new PictureTests.FakeWriter($$"""{"change":"{{Cut("Mira is kind. She ", 200, " al")}}","answer":"Fine."}""");
        Assert.Equal(("{{char}} is kind.", "Fine."), await OutOfCharacter.AskAsync(rule, new(), Mira, "be kind", Ct));

        var written = new PictureTests.FakeWriter($$"""{"name":"Bram","gender":"male","persona":"{{Cut("Bram forges swords. He ", 2000, " nev")}}","scenario":"A forge.","greeting":"Hello.","speech":"Slow.","lore":["{{Cut("The forge is old. It ", 300, " wa")}}"]}""");
        var bram = await CharacterGenerator.GenerateAsync(written, new(), new CharacterNotes("a smith"), [], null, null, Ct);
        Assert.Equal(("{{char}} forges swords.", "The forge is old."), (bram.Persona, bram.Lore[0].Text));
    }
}
