using System.Globalization;
using Sarunio.Core.Models;

namespace Sarunio.Cli;

internal static class Output
{
    public static string Gb(ulong bytes) => Gb((long)bytes);

    public static string Gb(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):F1} GB");

    public static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Name(Enum value) => value.ToString().ToLowerInvariant();

    public static void WriteLevel(FitLevel level, int width = 0)
    {
        Console.ForegroundColor = level switch
        {
            FitLevel.Green => ConsoleColor.Green,
            FitLevel.Yellow => ConsoleColor.Yellow,
            _ => ConsoleColor.Red,
        };
        Console.Write(Name(level).PadRight(width));
        Console.ResetColor();
    }

    public static void WriteError(string message)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.Error.WriteLine(message);
        Console.ResetColor();
    }
}
