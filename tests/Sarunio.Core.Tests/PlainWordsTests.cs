using System.Text.RegularExpressions;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;

namespace Sarunio.Core.Tests;

public sealed partial class PlainWordsTests
{
    /// <summary>Nobody who leaves the models to the app gets to read one of these.</summary>
    [GeneratedRegex(@"\b(context|layers?|I?Q\d\w*|profiles?|tokens?|quanti\w+|VRAM|GGUF|ONNX|models?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WordsOfTheTrade();

    [Theory]
    [InlineData("Adds a profile")]
    [InlineData("Qwen3.5 9B (Q5)")]
    [InlineData("a 4 bit file (iq4_xs)")]
    public void TheseWords_AreFound(string text) => Assert.Matches(WordsOfTheTrade(), text);

    [Fact]
    public void EveryProblem_IsToldWithoutThem()
    {
        foreach (var role in Enum.GetValues<ModelRole>())
        {
            string[] texts = [PlainWords.TitleOf(role), PlainWords.NoMemoryFor(role), PlainWords.NoFileFor(role), PlainWords.NoEngineFor(role), PlainWords.NoPartFor(role)];
            Assert.All(texts, t => Assert.DoesNotMatch(WordsOfTheTrade(), t));
        }
    }

    [Fact]
    public void Message_SuitsTheUser()
    {
        var known = new EngineException("Lower its context size.") { Plain = "Close other programs." };
        Assert.Equal(("Lower its context size.", "Close other programs."), (PlainWords.Describe(known, true), PlainWords.Describe(known, false)));

        // Most problems have nothing to do with models, and one message for everybody.
        Assert.Equal("The microphone is gone.", PlainWords.Describe(new EngineException("The microphone is gone."), false));
        Assert.Equal("The disk is full.", PlainWords.Describe(new IOException("The disk is full."), false));
    }

    [Fact]
    public async Task EveryModelOfTheCatalog_SaysWhatItIsLike()
    {
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, TestContext.Current.CancellationToken);
        Assert.All(catalog.Models, m =>
        {
            Assert.InRange(m.Plain.Length, 5, 70);
            Assert.DoesNotMatch(WordsOfTheTrade(), m.Plain);
            Assert.False(m.Plain.EndsWith('.'));
        });
    }

    [Theory]
    [InlineData("Satyr-V0.1-4B.Q8_0.gguf", "Satyr-V0.1-4B")]
    [InlineData("writer-7b-IQ3_XS.gguf", "writer-7b")]
    [InlineData("writer.i1-Q4_K_M.gguf", "writer")]
    [InlineData("voices-fp16.onnx", "voices")]
    [InlineData("Quiet-Q-7B.gguf", "Quiet-Q-7B")]
    [InlineData("Q4_K_M.gguf", "Q4_K_M")]
    public async Task ModelOfTheUser_HasTheNameOfItsFile_WithoutItsFormat(string file, string name)
    {
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, TestContext.Current.CancellationToken);
        var entry = new ModelEntry { Id = "x", Role = ModelRole.Chat, Backend = "b", Source = new ModelSource { Kind = ModelSourceKind.File, Path = $@"C:\models\{file}" } };
        Assert.Equal($"Added by you: {name}", ModelsInUse.NameOf(entry, catalog));
    }
}
