using Sarunio.Core.Input;

namespace Sarunio.Core.Tests;

public sealed class TalkKeyTests
{
    [Theory]
    [InlineData("Ctrl+Shift+F9", "Ctrl+Shift+F9")]
    [InlineData("F13", "F13")]
    [InlineData("RightCtrl", "Right Ctrl")]
    [InlineData("Mouse4", "Mouse side button (back)")]
    [InlineData("Mouse5", "Mouse side button (forward)")]
    [InlineData("Alt+Num7", "Alt+Num 7")]
    [InlineData("0xB3", "Key 179")]
    [InlineData("shift+ctrl+f9", "Ctrl+Shift+F9")]
    public void Key_IsStoredAndShownInWords(string id, string name)
    {
        var key = TalkKey.Parse(id);

        Assert.NotNull(key);
        Assert.Equal(name, key.Name);
        Assert.Equal(key, TalkKey.Parse(key.Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Hyper+F9")]
    [InlineData("Ctrl+")]
    [InlineData("0x1FF")]
    [InlineData("Banana")]
    public void UnreadableKey_IsNone(string? id) => Assert.Null(TalkKey.Parse(id));

    [Fact]
    public void ModifiersAlone_AndMouseButtons_TakeNoOtherModifiers()
    {
        Assert.Equal("RightCtrl", TalkKey.Of(0xA3, KeyModifiers.Ctrl).Id);
        Assert.Equal("Mouse5", TalkKey.Of(2, KeyModifiers.Shift, isMouseButton: true).Id);
        Assert.Equal("Ctrl+Alt+F24", TalkKey.Of(0x87, KeyModifiers.Alt | KeyModifiers.Ctrl).Id);
    }

    /// <summary>The key events as the hook sees them, without pressing real keys on the PC that runs the tests.</summary>
    [Fact]
    public void Watching_CountsTheKeyOnce_WithExactlyItsModifiers()
    {
        var events = new List<string>();
        using (var watching = Watch(TalkKey.Parse("Ctrl+F9")!, events))
        {
            watching.OnKey(0x78, isDown: true);
            watching.OnKey(0x78, isDown: false);
            Assert.Empty(events);

            watching.OnKey(0xA2, isDown: true);
            watching.OnKey(0xA0, isDown: true);
            watching.OnKey(0x78, isDown: true);
            watching.OnKey(0x78, isDown: false);
            Assert.Empty(events);

            watching.OnKey(0xA0, isDown: false);
            watching.OnKey(0x78, isDown: true);
            watching.OnKey(0x78, isDown: true);
            watching.OnKey(0xA2, isDown: false);
            watching.OnKey(0x78, isDown: true);
            Assert.Equal(["down"], events);
            watching.OnKey(0x78, isDown: false);
            Assert.Equal(["down", "up"], events);

            // Held when the watching ends: counts as let go, so the app does not listen forever.
            watching.OnKey(0xA3, isDown: true);
            watching.OnKey(0x78, isDown: true);
        }

        Assert.Equal(["down", "up", "down", "up"], events);
    }

    [Fact]
    public void Watching_AModifierAlone_OrAMouseButton()
    {
        var events = new List<string>();
        using (var watching = Watch(TalkKey.Parse("RightCtrl")!, events))
        {
            watching.OnKey(0xA3, isDown: true);
            watching.OnKey(0xA3, isDown: true);
            watching.OnKey(0xA3, isDown: false);
            watching.OnMouseButton(1, isDown: true);
        }

        using (var watching = Watch(TalkKey.Parse("Mouse4")!, events))
        {
            watching.OnKey(0xA3, isDown: true);
            watching.OnMouseButton(2, isDown: true);
            watching.OnMouseButton(1, isDown: true);
            watching.OnMouseButton(1, isDown: false);
        }

        Assert.Equal(["down", "up", "down", "up"], events);
    }

    private static GlobalTalkKey Watch(TalkKey key, List<string> events)
    {
        var watching = new GlobalTalkKey(key);
        watching.Pressed += () => events.Add("down");
        watching.Released += () => events.Add("up");
        return watching;
    }
}
