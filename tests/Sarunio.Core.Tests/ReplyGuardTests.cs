using Sarunio.Core.Conversation;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Tests;

public class ReplyGuardTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <returns>What gets through, in every size of piece, which must all agree; and whether the reply was cut.</returns>
    private static async Task<(string Text, bool WasCut)> GuardAsync(string reply, int? sentences)
    {
        var results = new List<(string, bool)>();
        foreach (var size in new[] { 1, 2, 5, 13, Math.Max(1, reply.Length) })
        {
            var guard = new ReplyGuard("Mira", "Peter", sentences);
            var text = string.Concat(await guard.LimitAsync(reply.Chunk(size).Select(c => new string(c)).ToAsyncEnumerable(), Ct).ToListAsync(Ct));
            results.Add((text, guard.WasCut));
        }

        Assert.All(results, r => Assert.Equal(results[^1], r));
        return results[^1];
    }

    [Fact]
    public async Task LongReplies_EndAfterAWholeSentence()
    {
        Assert.Equal(("One. Two! *She waits.*", true), await GuardAsync("One. Two! *She waits.* Three? Four.", 3));
        Assert.Equal(("Well... I see?!", true), await GuardAsync("Well... I see?! And then more.", 2));
        Assert.Equal(("Short. Reply.", false), await GuardAsync("Short. Reply.", 3));
        Assert.Equal(("No limit. At all. Here.", false), await GuardAsync("No limit. At all. Here.", null));
        Assert.Equal(("Pi is 3.14 and that is that.", false), await GuardAsync("Pi is 3.14 and that is that.", 1));
    }

    /// <summary>The limit counted only ". " and the like, so it did nothing in these languages.</summary>
    [Theory]
    [InlineData("请坐。谁派你来的？说吧！好的。", "请坐。谁派你来的？")]
    [InlineData("「座って。」誰に頼まれた？話して！", "「座って。」誰に頼まれた？")]
    [InlineData("बैठ जाओ। तुम्हें किसने भेजा? बोलो।", "बैठ जाओ। तुम्हें किसने भेजा?")]
    [InlineData("اجلس. من أرسلك؟ تكلم.", "اجلس. من أرسلك؟")]
    public async Task LongReplies_EndInEveryScript(string reply, string expected) => Assert.Equal((expected, true), await GuardAsync(reply, 2));

    [Theory]
    [InlineData("I saw Mr. Smith today. He was well.", "I saw Mr. Smith today.")]
    [InlineData("Ich komme am 3. Mai zu dir. Gut?", "Ich komme am 3. Mai zu dir.")]
    [InlineData("Tas bija 2024. gadā. Atceries?", "Tas bija 2024. gadā.")]
    [InlineData("That was in 2024. Remember?", "That was in 2024.")]
    [InlineData("Well... maybe not. Or yes.", "Well... maybe not.")]
    [InlineData("I asked Dr.\nThen I left.", "I asked Dr.")]
    public async Task AFullStopInsideASentence_DoesNotEndIt(string reply, string expected) => Assert.Equal((expected, true), await GuardAsync(reply, 1));

    [Theory]
    [InlineData("Sit down.\nPeter: Thanks, I will.", "Sit down.\n")]
    [InlineData("请坐。\nPeter：谢谢。", "请坐。\n")]
    [InlineData("Sit down.\n**User:** Thanks.", "Sit down.\n")]
    [InlineData("Sit down.\n  you: thanks", "Sit down.\n")]
    public async Task WritingTheUsersLines_EndsTheReply(string reply, string expected) => Assert.Equal((expected, true), await GuardAsync(reply, null));

    [Theory]
    [InlineData("Mira: Sit down.", "Sit down.")]
    [InlineData("*Mira*: Sit down.\nMira: Now.", "Sit down.\nNow.")]
    [InlineData("Peterborough is far.", "Peterborough is far.")]
    [InlineData("Note: the door is open.", "Note: the door is open.")]
    [InlineData("Pet", "Pet")]
    [InlineData("Mira：你好。", "你好。")]
    [InlineData("You are late. Your coat, please.", "You are late. Your coat, please.")]
    public async Task OtherLines_StayAsTheyAre_ButTheCharactersLabelGoes(string reply, string expected) =>
        Assert.Equal((expected, false), await GuardAsync(reply, null));

    [Theory]
    [InlineData("Dr. House", "Dr. House: Sit down.")]
    [InlineData("Luna 2", "**Luna 2**: Sit down.")]
    [InlineData("मीरा", "मीरा: Sit down.")]
    [InlineData("O'Neil", "O'Neil: Sit down.")]
    public async Task AnyName_IsTakenOffAsALabel(string name, string reply)
    {
        var guard = new ReplyGuard(name, "", null);
        Assert.Equal("Sit down.", string.Concat(await guard.LimitAsync(reply.Select(c => c.ToString()).ToAsyncEnumerable(), Ct).ToListAsync(Ct)));
    }

    /// <summary>Words that cannot become a name anymore are shown at once.</summary>
    [Fact]
    public void Words_AreNotHeldBackLongerThanNeeded()
    {
        var guard = new ReplyGuard("Mira", "Peter", null);
        Assert.Equal(("", false), guard.Add("Y"));
        Assert.Equal(("Yes ", false), guard.Add("es "));
        Assert.Equal(("I do", false), guard.Add("I do"));
    }

    [Fact]
    public void Limit_LeavesSomeRoom() => Assert.Equal((4, 6, 12), (ReplyGuard.Limit(2), ReplyGuard.Limit(4), ReplyGuard.Limit(8)));

    [Fact]
    public void Prompt_AsksForTheLength()
    {
        var mira = new Character { Id = "mira", Name = "Mira", Style = "Dry humour." };
        Assert.Contains("Dry humour.\nKeep every answer to at most 4 sentences", PromptBuilder.BuildInstructions(mira, "Peter", [], "", answerSentences: 4));
        Assert.Contains("ends with a question.\nKeep every answer to at most 2", PromptBuilder.BuildInstructions(mira with { Style = "" }, "Peter", [], "", answerSentences: 2));
        Assert.DoesNotContain("at most", PromptBuilder.BuildInstructions(mira, "Peter", [], ""));
    }
}
