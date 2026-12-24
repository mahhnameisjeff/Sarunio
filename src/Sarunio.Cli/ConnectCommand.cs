using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sarunio.Bridge;
using static Sarunio.Cli.Output;

namespace Sarunio.Cli;

/// <summary>The "connect" command: talks with a character the way a game does, through the program without a window.</summary>
internal static class ConnectCommand
{
    public static Command Create()
    {
        var character = new Argument<string>("character") { Description = "Character to talk to; see: characters list" };
        var pipe = new Option<string?>("--pipe") { Description = $"Connect to a {HostProcess.FileName} that runs already, by the name of its pipe, instead of starting one." };
        var can = new Option<string[]>("--can") { Description = "Something the character can do as in a game: a word for it and what it is, for example --can \"pond: go to the pond\". May be given several times.", DefaultValueFactory = _ => [] };
        var connect = new Command("connect", "Talk to a character through the connection for games. The app must be closed. What is said is stored like in the app. "
            + "Type to say something. /talk listens to the microphone until Enter is pressed, /stop interrupts, \"/to anna\" turns to another character, an empty line or /exit ends. "
            + "As a game would, \"/sees You stand at the pond.\" tells the character what is around it, and \"/happens It begins to rain.\" what happens. \"/at 0.5 -1\" moves the voice: how loud, from 0 to 1, and from which side, from -1 (left) to 1 (right).")
        {
            character, pipe, can,
        };
        connect.SetSafeAction((result, ct) => RunAsync(result.GetValue(character)!, result.GetValue(pipe), result.GetValue(can)!, ct));
        return connect;
    }

    private static async Task<int> RunAsync(string characterId, string? pipeName, string[] can, CancellationToken ct)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;
        if (pipeName is not null)
        {
            await using var connection = await FindAsync(pipeName, ct);
            return await TalkAsync(connection, characterId, can, ct);
        }

        await using var host = await HostProcess.StartAsync(Path.Combine(AppContext.BaseDirectory, HostProcess.FileName), ct);
        Console.WriteLine($"Started {HostProcess.FileName} (process {host.Id})");
        return await TalkAsync(host.Connection, characterId, can, ct);
    }

    private static async Task<BridgeConnection> FindAsync(string pipeName, CancellationToken ct)
    {
        try
        {
            return await BridgeConnection.ConnectAsync(pipeName, TimeSpan.FromSeconds(5), ct);
        }
        catch (TimeoutException e)
        {
            throw new IOException($"Nobody waits on the pipe {pipeName}. Start {HostProcess.FileName} first.", e);
        }
    }

    private static async Task<int> TalkAsync(BridgeConnection connection, string characterId, string[] can, CancellationToken ct)
    {
        var screen = new Screen();
        await TurnToAsync(connection, screen, characterId, can, ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reading = ShowAsync(connection, screen, stop.Token);
        var typing = TypeAsync(connection, screen, can, stop.Token);
        if (await Task.WhenAny(reading, typing) == typing)
        {
            await stop.CancelAsync();
            await reading.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            await typing;
            return 0;
        }

        // Nobody can stop waiting for the console, so the rest of the typing is left alone.
        return await reading ? 0 : 1;
    }

    /// <summary>What one character can do counts only for that one, so it is said again each time.</summary>
    private static async Task TurnToAsync(BridgeConnection connection, Screen screen, string characterId, string[] can, CancellationToken ct)
    {
        screen.ExpectAnswer();
        await connection.SendAsync(new Start(characterId, BridgeConnection.Version), ct);
        if (can.Length > 0)
        {
            await connection.SendAsync(new Abilities([.. can.Select(c => c.Split(':', 2, StringSplitOptions.TrimEntries)).Select(c => new GameAction(c[0], c[^1]))]), ct);
        }
    }

    /// <returns>False when there was a problem.</returns>
    private static async Task<bool> ShowAsync(BridgeConnection connection, Screen screen, CancellationToken ct)
    {
        while (await connection.ReadFromHostAsync(ct) is { } message)
        {
            screen.Show(message);
            if (message is Problem)
            {
                return false;
            }
        }

        WriteError("Sarunio has ended.");
        return false;
    }

    private static async Task TypeAsync(BridgeConnection connection, Screen screen, string[] can, CancellationToken ct)
    {
        await screen.WaitUntilReadyAsync(ct);
        while (true)
        {
            if (Console.IsInputRedirected)
            {
                // Lines from a file come all at once, and each would interrupt the answer to the one before.
                await screen.WaitUntilQuietAsync(ct);
            }

            var line = (await Task.Run(Console.ReadLine, CancellationToken.None).WaitAsync(ct))?.Trim();
            switch (line)
            {
                case null or "" or "/exit":
                    return;

                case "/stop":
                    await connection.SendAsync(new Interrupt(), ct);
                    break;

                case "/talk":
                    await connection.SendAsync(new PressTalk(), ct);
                    Console.WriteLine("Speak now, then press Enter.");
                    await Task.Run(Console.ReadLine, CancellationToken.None).WaitAsync(ct);
                    await connection.SendAsync(new ReleaseTalk(), ct);
                    break;

                case { } to when to.StartsWith("/to ", StringComparison.Ordinal):
                    await TurnToAsync(connection, screen, to[4..].Trim(), can, ct);
                    break;

                case { } sees when sees.StartsWith("/sees ", StringComparison.Ordinal):
                    await connection.SendAsync(new Surroundings(sees[6..]), ct);
                    break;

                case { } happens when happens.StartsWith("/happens ", StringComparison.Ordinal):
                    screen.ExpectAnswer();
                    await connection.SendAsync(new Happened(happens[9..]), ct);
                    break;

                case { } at when at.StartsWith("/at ", StringComparison.Ordinal):
                    var numbers = at[4..].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => double.TryParse(n, CultureInfo.InvariantCulture, out var number) ? number : double.NaN).ToList();
                    if (numbers.Count is not (1 or 2) || numbers.Any(n => !double.IsFinite(n)))
                    {
                        Console.WriteLine("Say how loud, and from which side if you like: /at 0.5 -1");
                        break;
                    }

                    await connection.SendAsync(new VoicePlace(numbers[0], numbers.ElementAtOrDefault(1)), ct);
                    break;

                default:
                    screen.ExpectAnswer();
                    await connection.SendAsync(new Say(line), ct);
                    break;
            }
        }
    }

    /// <summary>Shows what a game would show, and knows when nobody talks.</summary>
    private sealed class Screen
    {
        private const string Bars = " ▁▂▃▄▅▆▇█";

        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _lock = new();
        private TaskCompletionSource _quiet = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _hasAnswer;
        private long _asked;
        private string _name = "";

        public Task WaitUntilReadyAsync(CancellationToken ct) => _ready.Task.WaitAsync(ct);

        public Task WaitUntilQuietAsync(CancellationToken ct)
        {
            lock (_lock)
            {
                return _quiet.Task.WaitAsync(ct);
            }
        }

        public void ExpectAnswer()
        {
            lock (_lock)
            {
                (_quiet, _hasAnswer, _asked) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), false, Stopwatch.GetTimestamp());
            }
        }

        public void Show(HostMessage message)
        {
            switch (message)
            {
                case Loading loading:
                    WriteQuietly(loading.Text);
                    break;

                case Ready ready:
                    _name = ready.Name;
                    WriteQuietly(string.Create(CultureInfo.InvariantCulture, $"{ready.Name} is here, after {Stopwatch.GetElapsedTime(_asked).TotalSeconds:F1} s."));
                    if (!ready.SpeaksFirst)
                    {
                        _quiet.TrySetResult();
                    }

                    _ready.TrySetResult();
                    break;

                case StateChanged { State: var state }:
                    WriteQuietly($"[{state.ToString().ToLowerInvariant()}]");
                    NoteQuiet(state == TalkState.Idle);
                    break;

                case Words { IsComplete: true } words:
                    Console.ForegroundColor = words.IsPlayer ? ConsoleColor.Green : ConsoleColor.Cyan;
                    Console.Write(words.IsPlayer ? "You: " : $"{_name}: ");
                    Console.ResetColor();
                    Console.WriteLine(words.Text);
                    lock (_lock)
                    {
                        _hasAnswer |= !words.IsPlayer;
                    }

                    break;

                case Sentence sentence:
                    var bars = string.Concat(sentence.Loudness.Chunk(3).Select(c => Bars[(int)(c.Max() * (Bars.Length - 1))]));
                    WriteQuietly(string.Create(CultureInfo.InvariantCulture, $"  {sentence.Seconds:F1} s |{bars}| {(sentence.Mood is null ? "" : $"[{sentence.Mood}] ")}{sentence.Text}"));
                    break;

                case Act act:
                    WriteQuietly($"* {_name} does this: {act.Action}");
                    break;

                case Note note:
                    WriteQuietly($"Note: {note.Text}");
                    break;

                case Problem problem:
                    WriteError(problem.Text);
                    break;
            }
        }

        /// <summary>Quiet means that the character has said its first words, or answered.</summary>
        private void NoteQuiet(bool isIdle)
        {
            lock (_lock)
            {
                if (isIdle && _hasAnswer)
                {
                    _quiet.TrySetResult();
                }
            }
        }

        private static void WriteQuietly(string text)
        {
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine(text);
            Console.ResetColor();
        }
    }
}
