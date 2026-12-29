using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

public class SentenceSplitterTests
{
    /// <summary>Splits the text whole, letter by letter and in uneven pieces; all must agree.</summary>
    private static string[] Split(string text)
    {
        string[] InPieces(int size)
        {
            var splitter = new SentenceSplitter();
            return [.. text.Chunk(size).SelectMany(piece => splitter.Add(new string(piece))), .. splitter.Finish()];
        }

        var expected = InPieces(1);
        Assert.Equal(expected, InPieces(7));
        return expected;
    }

    [Theory]
    [InlineData("Sit down. Who sent you? Speak!", "Sit down.|Who sent you?|Speak!")]
    [InlineData("No. I said no.", "No.|I said no.")]
    [InlineData("Dr. Smith met Mrs. Jones. They left.", "Dr. Smith met Mrs. Jones.|They left.")]
    [InlineData("Ask J. R. Smith about it. Go.", "Ask J. R. Smith about it.|Go.")]
    [InlineData("Not you and I. Them.", "Not you and I.|Them.")]
    [InlineData("It costs 3.50 coins. Pay.", "It costs 3.50 coins.|Pay.")]
    [InlineData("Wait... what is that? Oh...", "Wait... what is that?|Oh...")]
    [InlineData("Well… You came.", "Well…|You came.")]
    [InlineData("What?! Never.", "What?!|Never.")]
    [InlineData("First line\nSecond line", "First line|Second line")]
    [InlineData("No end", "No end")]
    [InlineData("Ich komme am 3. Mai. Gut?", "Ich komme am 3. Mai.|Gut?")]
    [InlineData("Tas bija 2024. gadā. Atceries?", "Tas bija 2024. gadā.|Atceries?")]
    [InlineData("That was in 2024. Remember?", "That was in 2024.|Remember?")]
    [InlineData("请坐。谁派你来的？说吧！", "请坐。|谁派你来的？|说吧！")]
    [InlineData("बैठ जाओ। तुम्हें किसने भेजा? बोलो।", "बैठ जाओ।|तुम्हें किसने भेजा?|बोलो।")]
    [InlineData("هل أنت بخير؟ نعم، أنا بخير.", "هل أنت بخير؟|نعم، أنا بخير.")]
    [InlineData("   ", "")]
    public void Sentences_EndWhereASpeakerWouldStop(string text, string expected) => Assert.Equal(expected, string.Join('|', Split(text)));

    [Theory]
    [InlineData("*leans closer* Sit down.", "Sit down.")]
    [InlineData("Sit down. *She pours a drink. Slowly.* Drink.", "Sit down.|Drink.")]
    [InlineData("Come here *waves* , friend.", "Come here, friend.")]
    [InlineData("I *never* said that.", "I never said that.")]
    [InlineData("This is **very** bad.", "This is very bad.")]
    [InlineData("It is 5 * 3 coins.", "It is 5 3 coins.")]
    [InlineData("Go away. *turns to the", "Go away.")]
    [InlineData("Hello 😀👍🏽! Nice ☀️ day.", "Hello!|Nice day.")]
    [InlineData("That is *mine*. Fine *shrugs* Go.", "That is mine.|Fine Go.")]
    [InlineData("😀 🎉", "")]
    [InlineData("...", "")]
    public void ActionsAndEmoji_AreNotSpoken(string text, string expected) => Assert.Equal(expected, string.Join('|', Split(text)));

    [Theory]
    [InlineData("I lean against the wall, arms crossed. \"That so? You look fine.\"", "That so?|You look fine.")]
    [InlineData("\"The docks? The Gulls.\" I tap the table, waiting. \"Pay me.\"", "The docks?|The Gulls.|Pay me.")]
    [InlineData("“Sit,” she says, “or leave.”", "Sit, or leave.")]
    [InlineData("They call him \"the Gull\" here. He runs it.", "They call him the Gull here.|He runs it.")]
    [InlineData("\"Run\" is all he said. Then he left.", "Run is all he said.|Then he left.")]
    public void Narration_AroundQuotedSpeech_IsNotSpoken(string text, string expected) => Assert.Equal(expected, string.Join('|', Split(text)));

    /// <summary>Thai has no mark at the end of a sentence, so it was only spoken once all of it was written.</summary>
    [Fact]
    public void Thai_IsCutAtItsSpaces()
    {
        const string phrase = "วันนี้อากาศดีมากเลยนะครับผม";
        var parts = Split(string.Join(' ', Enumerable.Repeat(phrase, 8)));
        Assert.InRange(parts.Length, 3, 5);
        Assert.All(parts, p => Assert.InRange(p.Length, phrase.Length, 90));
        Assert.Equal(8 * phrase.Length, parts.Sum(p => p.Count(c => c != ' ')));
    }

    [Fact]
    public void LongChineseSentence_StartsAtAComma() =>
        Assert.Equal(["昨天晚上我在河边走了很久很久，", "看见了一只白色的猫。"], Split("昨天晚上我在河边走了很久很久，看见了一只白色的猫。"));

    [Theory]
    [InlineData("*彼女は優しく微笑む。*こんにちは。", "こんにちは。")]
    [InlineData("それは*絶対*だめ。", "それは絶対だめ。")]
    public void ActionsWithoutSpaces_AreNotSpoken_StressedWordsAre(string text, string expected) => Assert.Equal(expected, string.Join('|', Split(text)));

    [Fact]
    public void LongFirstSentence_StartsAtAComma_LaterOnesStayWhole()
    {
        const string sentence = "If you think I will wait forever, you are wrong, my friend.";

        Assert.Equal(["If you think I will wait forever,", "you are wrong, my friend.", sentence], Split($"{sentence} {sentence}"));
    }

    /// <summary>It is not spoken, so a first sentence with one is not cut any sooner, and never in the middle of it.</summary>
    [Fact]
    public void ToneOfVoice_DoesNotCountForTheFirstSentence()
    {
        Assert.Equal(["[quiet, concerned] Did you mean, that last part?"], Split("[quiet, concerned] Did you mean, that last part?"));
        Assert.Equal(["[warm] If you think I will wait forever,", "you are wrong, my friend."], Split("[warm] If you think I will wait forever, you are wrong, my friend."));
        Assert.Equal(["[sarcastic and very disappointed, but gentle] Well."], Split("[sarcastic and very disappointed, but gentle] Well."));
        Assert.Equal(["Look at [1] and [2024], you are never late here,", "are you?"], Split("Look at [1] and [2024], you are never late here, are you?"));
        Assert.Equal(["Fine.", "[sca"], Split("Fine. [sca"));
    }

    [Fact]
    public void LongFirstSentenceWithoutAComma_StartsBeforeAJoiningWord()
    {
        const string sentence = "You end up working all the docks until the Gulls send their collectors.";

        Assert.Equal(["You end up working all the docks,", "until the Gulls send their collectors.", sentence], Split($"{sentence} {sentence}"));
        Assert.Equal(["You will have to bring me something else."], Split("You will have to bring me something else."));
    }

    [Fact]
    public void Sentence_ComesOutAsSoonAsTheNextOneStarts()
    {
        var splitter = new SentenceSplitter();

        Assert.Empty(splitter.Add("Sit down."));
        Assert.Empty(splitter.Add(" "));
        Assert.Equal(["Sit down."], splitter.Add("B"));
    }

    [Fact]
    public void AnyText_IsHandledWithoutLosingItsEnd()
    {
        var random = new Random(1);
        const string letters = "ab. \"*\n…A,!?“”😀";
        for (var i = 0; i < 5000; i++)
        {
            Split(string.Concat(Enumerable.Range(0, random.Next(40)).Select(_ => letters[random.Next(letters.Length)])));
        }
    }
}
