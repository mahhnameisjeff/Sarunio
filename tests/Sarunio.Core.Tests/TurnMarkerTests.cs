using System.Text;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Tests;

public sealed class TurnMarkerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async IAsyncEnumerable<string> Pieces(IEnumerable<string> pieces, Action? read = null)
    {
        foreach (var piece in pieces)
        {
            read?.Invoke();
            await Task.Yield();
            yield return piece;
        }
    }

    private static async Task<string> Read(IEnumerable<string> pieces)
    {
        var text = new StringBuilder();
        await foreach (var piece in TurnMarkers.LeaveOutAsync(Pieces(pieces), Ct))
        {
            text.Append(piece);
        }

        return text.ToString();
    }

    /// <summary>However the engine cuts an answer into pieces, the same has to come out.</summary>
    [Theory]
    [InlineData("Hello.<|im_end|>\n<|im_start|>user\nHi", "Hello.")]
    [InlineData("Hello.\n<|im_end|>", "Hello.")]
    [InlineData("Hello.<|im_end>", "Hello.")]
    [InlineData("Hello.</im_end>", "Hello.")]
    [InlineData("Hello.<|eot_id|><|start_header_id|>user", "Hello.")]
    [InlineData("Hello.<end_of_turn>\n<start_of_turn>user", "Hello.")]
    [InlineData("Hello.<turn|>\n<|turn>user", "Hello.")]
    [InlineData("Hello.</s> [INST] Hi [/INST]", "Hello.")]
    [InlineData("Hello. [INST] Hi [/INST]", "Hello.")]
    [InlineData("Hello.\n\n### Instruction:\nMore", "Hello.")]
    [InlineData("Hello.<｜end▁of▁sentence｜><｜User｜>", "Hello.")]
    [InlineData("<|im_start|>assistant\nHello.<|im_end|>", "Hello.")]
    [InlineData("<|im_end|>\n<|im_start|>assistant\nHello.", "Hello.")]
    [InlineData("<|start_header_id|>assistant<|end_header_id|>\n\nHello.", "Hello.")]
    [InlineData("<|turn>model\nHello.", "Hello.")]
    [InlineData("assistant\nHello.", "Hello.")]
    [InlineData("\n### Response:\nHello.", "Hello.")]
    [InlineData("[/INST] Hello.", "Hello.")]
    [InlineData("<|im_end|>\n<|im_start|>user\nHi", "")]
    [InlineData("<|im_end|>", "")]
    [InlineData("<think>\nWell, a < b.\n</think>\n\nHello.", "Hello.")]
    [InlineData("<|channel>thought\nWell.\n<channel|>Hello.", "Hello.")]
    [InlineData("<think>\nNever done", "")]
    [InlineData("Hello.<|im_", "Hello.")]
    public async Task MarksAndThoughts_NeverReachTheUser(string written, string expected)
    {
        for (var size = 1; size <= written.Length; size++)
        {
            Assert.Equal(expected, (await Read(written.Chunk(size).Select(c => new string(c)))).TrimEnd());
        }

        Assert.Equal(expected, TurnMarkers.Clean(written));
    }

    [Theory]
    [InlineData("[warm, low] I <3 you. *smiles*")]
    [InlineData("I <3")]
    [InlineData("Is 3 < 5? [INSTEAD] of # one: ## two")]
    [InlineData("assistants are here")]
    [InlineData("model trains, my friend")]
    [InlineData("a")]
    [InlineData("Read the ### Instruction: part.")]
    [InlineData("One.\n\nTwo.\n")]
    public async Task WhatACharacterSays_StaysAsItIs(string said)
    {
        for (var size = 1; size <= said.Length; size++)
        {
            Assert.Equal(said, await Read(said.Chunk(size).Select(c => new string(c))));
        }

        Assert.Equal((said, said), (TurnMarkers.Clean(said), TurnMarkers.Remove(said)));
    }

    [Fact]
    public async Task AtTheEndOfTheTurn_NothingMoreIsRead_SoTheModelStops()
    {
        var read = 0;
        await foreach (var _ in TurnMarkers.LeaveOutAsync(Pieces(["Hi.", "<|im_end|>", "\n", "user", "more"], () => read++), Ct))
        {
        }

        Assert.Equal(2, read);
    }

    [Fact]
    public void Remove_TakesOnlyTheMarks_AndKeepsJsonValid()
    {
        Assert.Equal("You are Mira.\nuser\nHi", TurnMarkers.Remove("You are Mira.<|im_end|>\n<|im_start|>user\nHi"));
        Assert.Equal("""{"place":"the garden","is":true}""", TurnMarkers.Remove("""{"place":"the garden<|im_end|>","is":true}"""));
        Assert.Equal("""{"a":"<|","b":"|>"}""", TurnMarkers.Remove("""{"a":"<|","b":"|>"}"""));
    }
}
