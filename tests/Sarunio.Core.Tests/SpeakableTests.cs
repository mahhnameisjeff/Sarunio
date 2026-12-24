using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

public sealed class SpeakableTests
{
    [Theory]
    [InlineData("W-hen did you come?", "When did you come?")]
    [InlineData("\"W-hat?\" she asked.", "\"What?\" she asked.")]
    [InlineData("W-when did you come?", "When did you come?")]
    [InlineData("I-I don't know.", "I don't know.")]
    [InlineData("N-n-no, please.", "No, please.")]
    [InlineData("It was s-so cold.", "It was so cold.")]
    [InlineData("Wh-what was that?", "What was that?")]
    [InlineData("Sooo good.", "So good.")]
    [InlineData("Wheeeen?", "When?")]
    [InlineData("That is cooool.", "That is cool.")]
    [InlineData("Hmmmm, maybe.", "Hmm, maybe.")]
    [InlineData("Noooo!", "No!")]
    [InlineData("NOOO!", "NO!")]
    [InlineData("Hellllo, that is verrry good.", "Hello, that is verry good.")]
    [InlineData("I am sooorrry.", "I am sorry.")]
    [InlineData("Mmmm, good.", "Mm, good.")]
    public void TalkAsWritten_BecomesWordsAVoiceCanSay(string written, string said) =>
        Assert.Equal(said, Speakable.Plain.Prepare(written));

    [Theory]
    [InlineData("Put on a T-shirt.")]
    [InlineData("T-shirts are cheap.")]
    [InlineData("I will re-read it.")]
    [InlineData("It was so-so.")]
    [InlineData("A well-known face, a good book, a free week.")]
    [InlineData("Take the U-turn at the X-ray clinic.")]
    [InlineData("Mid-June, twenty-one, e-mail.")]
    [InlineData("Tell all, look, keep it, see the moon.")]
    [InlineData("It costs 1000 euros, or 10,000, or 2.0001.")]
    [InlineData("In the year 2000 I called 5550001.")]
    [InlineData("Henry VIII and World War III, part xiii.")]
    [InlineData("The AAA game is on www.example.com.")]
    public void RealWords_StayAsTheyAre(string text) => Assert.Equal(text, Speakable.Plain.Prepare(text));

    [Fact]
    public void GermanWordWithThreeConsonants_KeepsItsShortVowel() =>
        Assert.Equal("Die Schiffahrt im Schrittempo.", Speakable.Plain.Prepare("Die Schifffahrt im Schritttempo."));

    [Fact]
    public void List_SaysNamesAsTheySound_OnlyAsWholeWords()
    {
        var speakable = new Speakable([new("Saoirse", "Seer-sha"), new("Ys", "Eess"), new("New Haven", "New Hay-ven"), new("Haven", "Hah-ven")]);

        Assert.Equal("Seer-sha said Eess is far.", speakable.Prepare("Saoirse said Ys is far."));
        Assert.Equal("Seer-sha's ship.", speakable.Prepare("saoirse's ship."));
        Assert.Equal("Yes, Saoirsey.", speakable.Prepare("Yes, Saoirsey."));
        Assert.Equal("From New Hay-ven to Hah-ven.", speakable.Prepare("From New Haven to Haven."));
    }

    [Fact]
    public void CharactersOwnList_WinsOverTheOneForEveryone()
    {
        var speakable = Speakable.For([new("Mira", "Mee-ra")], [new("Mira", "My-ra"), new("Ys", "Eess")]);
        Assert.Equal("Mee-ra of Eess.", speakable.Prepare("Mira of Ys."));
        Assert.Equal("Cost: $5 per $$", new Speakable([new("five", "$5")]).Prepare("Cost: five per $$"));
    }

    [Fact]
    public void List_IsWrittenOneEntryPerLine()
    {
        var list = Pronunciation.Parse("Saoirse = Seer-sha\r\n\nbroken line\n = nothing\nYs=Eess\nNiamh → Neev");
        Assert.Equal([new("Saoirse", "Seer-sha"), new("Ys", "Eess"), new("Niamh", "Neev")], list);
        Assert.Equal("Saoirse = Seer-sha\nYs = Eess\nNiamh = Neev", Pronunciation.Show(list));
    }
}
