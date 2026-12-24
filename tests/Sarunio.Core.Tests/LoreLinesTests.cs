using Sarunio.Core.Characters;

namespace Sarunio.Core.Tests;

public class LoreLinesTests
{
    private static LoreEntry Fact(string text, params string[] keys) => new() { Text = text, Keys = keys };

    [Fact]
    public void Lines_ShowTheWordsAFactWaitsFor()
    {
        LoreEntry[] lore = [Fact("The harbor\r\nfreezes.", "harbor", "ship"), Fact("It rains.")];

        Assert.Equal("[harbor, ship] The harbor freezes.\nIt rains.", LoreLines.Show(lore));
    }

    [Fact]
    public void LinesThatWereNotChanged_StayTheEntriesTheyWere()
    {
        LoreEntry[] lore = [Fact("Line one.\nLine two.", "a, b", "c]"), Fact("It rains."), Fact("It rains.")];

        Assert.Equal(lore, LoreLines.Parse(LoreLines.Show(lore).Replace("\n", "\r\n\r\n"), lore));

        // Moved, and another one in between.
        var parsed = LoreLines.Parse("New.\n" + string.Join('\n', LoreLines.Show(lore).Split('\n').Reverse()), lore);
        Assert.Equal("New.", parsed[0].Text);
        Assert.Same(lore[0], parsed[3]);
    }

    [Fact]
    public void ChangedText_KeepsItsWords_EvenThoseThatCannotBeWrittenHere()
    {
        LoreEntry[] lore = [Fact("Old.", "a, b", "c]")];

        var changed = Assert.Single(LoreLines.Parse("[a, b, c]] New.", lore));

        Assert.Equal(["a, b", "c]"], changed.Keys);
        Assert.Equal("New.", changed.Text);
    }

    [Theory]
    [InlineData("[ Rome , sister,] Her name is Lucia.", "Rome|sister", "Her name is Lucia.")]
    [InlineData("[Rome]Big.", "Rome", "Big.")]
    [InlineData("Big [city].", "", "Big [city].")]
    [InlineData("[no text]", "", "[no text]")]
    [InlineData("[] Empty.", "", "[] Empty.")]
    [InlineData("[open", "", "[open")]
    public void WrittenLines_AreRead(string line, string keys, string text)
    {
        var fact = Assert.Single(LoreLines.Parse(line, []));

        Assert.Equal((keys, text), (string.Join('|', fact.Keys), fact.Text));
    }
}
