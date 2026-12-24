using System.CommandLine;
using Sarunio.Bridge;
using Sarunio.Core;
using Sarunio.Core.Conversation;
using Sarunio.Core.Models;
using Sarunio.Host;

// How long a game that has started this program may take to connect to it.
var longestWait = TimeSpan.FromMinutes(1);

var pipe = new Option<string>("--pipe") { Description = "Name of the pipe that the game connects to.", DefaultValueFactory = _ => BridgeConnection.PipeName };
var once = new Option<bool>("--once") { Description = "End when the game goes away, or when none comes." };
var root = new RootCommand("Lets a game on this PC talk with a character of Sarunio. A game usually starts it by itself.") { pipe, once };
root.SetAction((result, ct) => RunAsync(result.GetValue(pipe)!, result.GetValue(once), ct));
AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(AppFolders.Data, "Unhandled, the host for games ends", (Exception)e.ExceptionObject);
return await root.Parse(args).InvokeAsync();

async Task<int> RunAsync(string pipeName, bool isOnce, CancellationToken ct)
{
    do
    {
        Console.WriteLine($"Waiting for a game on the pipe {pipeName} ...");
        try
        {
            await using var server = GamePipe.Create(pipeName);
            await server.WaitForConnectionAsync(ct).WaitAsync(isOnce ? longestWait : Timeout.InfiniteTimeSpan, ct);
            Console.WriteLine("A game is connected.");
            await using var connection = new BridgeConnection(server);
            await new GameSession(connection, () => new SharedEngines(), engines => new ConversationStarter(engines) { AlwaysGivesMoods = true }).RunAsync(ct);
            Console.WriteLine("The game is gone.");
        }
        catch (TimeoutException)
        {
            Console.Error.WriteLine("No game has connected.");
            return 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"The pipe {pipeName} cannot be used. Perhaps this program runs already. {e.Message}");
            return 1;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
    }
    while (!isOnce);

    return 0;
}
