using System.Buffers;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Threading;
using Sarunio.App.ViewModels;
using Sarunio.Core;

namespace Sarunio.App.Services;

/// <summary>
/// Shows <see cref="DetailLog"/>, which is everything, in the terminal the app was started from. Only a debug build has a
/// terminal. It shows whole conversations, so it is for whoever works on the app; the log in the settings stays as the user
/// left it.
/// </summary>
internal static partial class TerminalLog
{
    /// <summary>Clicking into a terminal holds up whoever writes to it, and that must not be the conversation.</summary>
    private static readonly Channel<DebugEntry> Entries = Channel.CreateUnbounded<DebugEntry>(new UnboundedChannelOptions { SingleReader = true });

    private static readonly JsonWriterOptions Readable = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static void Start(ChatViewModel chat, Dispatcher dispatcher)
    {
        DetailLog.Written += entry => Entries.Writer.TryWrite(entry);

        // What the user sees. It comes later than the step itself when the window is busy.
        chat.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChatViewModel.State))
            {
                DetailLog.Write("Screen", chat.State.ToString());
            }
        };

        // Closing the window saves the last changes and unloads the models; the terminal would just end the app.
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            dispatcher.InvokeAsync(() => (Application.Current?.MainWindow)?.Close());
        };
        Console.OutputEncoding = Encoding.UTF8;
        new Thread(Print) { IsBackground = true, Name = "Terminal log" }.Start();
    }

    /// <summary>
    /// One line, and below it the whole text, in pieces with a colour each; null is the terminal's own. JSON is laid out to be
    /// read, with nothing left out.
    /// </summary>
    internal static IEnumerable<(string Text, ConsoleColor? Colour)> Paint(DebugEntry entry)
    {
        var isProblem = entry.Area == "Problem";
        yield return (string.Create(CultureInfo.InvariantCulture, $"{entry.Time:HH:mm:ss.fff}  "), ConsoleColor.DarkGray);
        yield return ($"{entry.Area,-18} ", ColourOf(entry.Area));
        foreach (var piece in isProblem ? [(entry.Title, ConsoleColor.Red)] : PaintTitle(entry.Title))
        {
            yield return piece;
        }

        var text = entry.Text.Trim();
        if (text.Length == 0)
        {
            yield break;
        }

        yield return ("\n    ", null);
        var json = LayOut(text);
        text = (json ?? text).ReplaceLineEndings("\n    ");
        foreach (var piece in json is null ? [(text, isProblem ? ConsoleColor.Red : null)] : PaintJson(text))
        {
            yield return piece;
        }
    }

    /// <summary>Who it is about: the user, the chat model, the memory, the voice, or the conversation as a whole.</summary>
    private static ConsoleColor? ColourOf(string area) => area switch
    {
        "Talk button" or "Keyboard" or "Microphone" or "Hearing" or "Hands-free" or "Speech recognition" => ConsoleColor.Yellow,
        "Chat engine" or "Chat model" => ConsoleColor.Cyan,
        "Embedding engine" or "Embedding model" or "Memory" => ConsoleColor.Magenta,
        "Voice" or "Speakers" => ConsoleColor.Green,
        "Conversation" or "Screen" or "Reply" => ConsoleColor.White,
        "Problem" => ConsoleColor.Red,
        _ => null,
    };

    private static IEnumerable<(string Text, ConsoleColor? Colour)> PaintTitle(string title)
    {
        // What an engine writes itself: its own clock, then I for information, W for a warning, E for an error and D for debugging. Its own
        // colours stay off, because the same lines go into the report and the debug log.
        if (EngineLine().Match(title) is { Success: true } line)
        {
            ConsoleColor? colour = line.Groups["kind"].Value switch { "W" => ConsoleColor.Yellow, "E" => ConsoleColor.Red, "D" => ConsoleColor.DarkGray, _ => null };
            return [(line.Groups["clock"].Value, ConsoleColor.DarkGray), (title[line.Groups["clock"].Length..], colour)];
        }

        if (title.Contains(">> ", StringComparison.Ordinal))
        {
            return [(title, ConsoleColor.Cyan)];
        }

        if (!title.Contains("<< ", StringComparison.Ordinal))
        {
            return [(title, null)];
        }

        var json = title.IndexOf("data: {", StringComparison.Ordinal) is var data and >= 0 ? data + "data: ".Length : title.Length;
        return [(title[..json], ConsoleColor.Green), .. PaintJson(title[json..])];
    }

    /// <summary>What is said stands out, and vectors stay in the background.</summary>
    private static IEnumerable<(string Text, ConsoleColor? Colour)> PaintJson(string json)
    {
        var done = 0;
        foreach (Match part in JsonPart().Matches(json))
        {
            yield return (json[done..part.Index], null);
            yield return (part.Value,
                part.Groups["name"].Success ? ConsoleColor.DarkCyan
                : part.Groups["said"].Success ? ConsoleColor.Yellow
                : part.Groups["words"].Success ? ConsoleColor.DarkYellow
                : part.Groups["numbers"].Success ? ConsoleColor.DarkGray
                : ConsoleColor.Magenta);
            done = part.Index + part.Length;
        }

        yield return (json[done..], null);
    }

    [GeneratedRegex(@"^(?<clock>\d+\.\d+\.\d+\.\d+ )(?<kind>[IWED]) ")]
    private static partial Regex EngineLine();

    [GeneratedRegex("""
        (?<name>"(?>[^"\\]+|\\.)*")(?=:)
        |(?<=(?:"content"|"text"|"input"):\ ?)(?<said>"(?>[^"\\]+|\\.)*")
        |(?<words>"(?>[^"\\]+|\\.)*")
        |(?<numbers>\[-?\d[^\]"]*\])
        |-?\d[\d.eE+-]*|true|false|null
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex JsonPart();

    /// <returns>Null when the text is not JSON.</returns>
    private static string? LayOut(string text)
    {
        if (text is not ['{' or '[', ..])
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(text);
            var laidOut = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(laidOut, Readable))
            {
                Write(writer, json.RootElement);
            }

            return Encoding.UTF8.GetString(laidOut.WrittenSpan);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Vectors have a thousand numbers, so a list of numbers stays on one line.</summary>
    private static void Write(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array when value.GetArrayLength() == 0 || value.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.Number):
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    Write(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                // Written again, so that letters like "ā" are not shown as numbers.
                writer.WriteStringValue(value.GetString());
                break;
            default:
                writer.WriteRawValue(value.GetRawText());
                break;
        }
    }

    private static void Print()
    {
        var hasColours = !Console.IsOutputRedirected;
        while (Entries.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
        {
            while (Entries.Reader.TryRead(out var entry))
            {
                try
                {
                    foreach (var (text, colour) in Paint(entry).Where(piece => piece.Text.Length > 0))
                    {
                        if (hasColours && colour is { } wanted)
                        {
                            Console.ForegroundColor = wanted;
                        }
                        else if (hasColours)
                        {
                            Console.ResetColor();
                        }

                        Console.Write(text);
                    }

                    if (hasColours)
                    {
                        Console.ResetColor();
                    }

                    Console.WriteLine();
                }
                catch (IOException)
                {
                    // The terminal was closed. The app goes on without it, and nothing may pile up.
                    Entries.Writer.TryComplete();
                    return;
                }
            }
        }
    }
}
