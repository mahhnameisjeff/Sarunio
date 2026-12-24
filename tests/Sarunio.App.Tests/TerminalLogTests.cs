using Sarunio.App.Services;
using Sarunio.Core;

namespace Sarunio.App.Tests;

public class TerminalLogTests
{
    private const string Line = "18:05:03.040  Microphone         Something happened";

    private static IEnumerable<(string Text, ConsoleColor? Colour)> Paint(string title, string text) =>
        TerminalLog.Paint(new DebugEntry(new DateTimeOffset(2026, 12, 24, 18, 5, 3, 40, TimeSpan.Zero), "Microphone", title, text));

    private static string Format(string text) => string.Concat(Paint("Something happened", text).Select(piece => piece.Text)).ReplaceLineEndings("\n");

    [Fact]
    public void Texts_AreShownWhole()
    {
        Assert.Equal(Line, Format(""));
        Assert.Equal($"{Line}\n    one\n    two", Format("one\r\ntwo\r\n"));
        Assert.EndsWith(new string('x', 50_000), Format(new string('x', 50_000)));
    }

    [Fact]
    public void Json_IsLaidOut_WithNothingLeftOut()
    {
        Assert.Equal(
            $$"""
            {{Line}}
                {
                  "text": "Labrīt, \"Mira\"\n",
                  "none": null,
                  "list": [
                    {
                      "vector": [0.10, -2e-05, 3]
                    }
                  ]
                }
            """.ReplaceLineEndings("\n"),
            Format("""{"text":"Labr\u012bt, \"Mira\"\n","none":null,"list":[{"vector":[0.10, -2e-05, 3]}]}"""));

        // Only looks like JSON, for example a reply that begins with its tone of voice.
        Assert.Equal($"{Line}\n    [warm] Hello.", Format("[warm] Hello."));
    }

    [Fact]
    public void Colours_ShowWhatIsSaid_WhatIsWrong_AndWhatIsOnlyNumbers()
    {
        static ConsoleColor? ColourOf(string part, string title, string text = "") => Paint(title, text).First(piece => piece.Text.Contains(part, StringComparison.Ordinal)).Colour;

        const string answer = """#6 << data: {"delta":{"content":"a \"b\": [1]"},"model":"x","index":0}""";
        Assert.Equal(answer, string.Concat(Paint(answer, "").Skip(2).Select(piece => piece.Text)));
        Assert.Equal(ConsoleColor.Green, ColourOf("#6 <<", answer));
        Assert.Equal(ConsoleColor.DarkCyan, ColourOf("\"content\"", answer));
        Assert.Equal(ConsoleColor.Yellow, ColourOf("[1]", answer));
        Assert.Equal(ConsoleColor.DarkYellow, ColourOf("\"x\"", answer));
        Assert.Equal(ConsoleColor.Yellow, ColourOf("Hi", "Sent", """{"content":"Hi"}"""));
        Assert.Equal(ConsoleColor.DarkGray, ColourOf("0.5", "Sent", """{"embedding":[0.5,-2e-05]}"""));

        const string warning = "0.00.103.288 W srv  init: disabled";
        Assert.Equal(ConsoleColor.DarkGray, ColourOf("0.00.103", warning));
        Assert.Equal(ConsoleColor.Yellow, ColourOf("disabled", warning));
        Assert.Equal(ConsoleColor.DarkGray, ColourOf("chunk", "0.01.441.407 D srv  streamed chunk: data: {\"content\":\"Hi\"}"));
        Assert.Null(ColourOf("loaded", "0.00.103.288 I srv  model loaded"));
    }
}
