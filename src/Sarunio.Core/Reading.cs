using System.Globalization;

namespace Sarunio.Core;

public enum TextSize
{
    Small,
    Normal,
    Large,
    Larger,
}

public enum LineSpacing
{
    Compact,
    Normal,
    Relaxed,
}

/// <summary>How the conversation is shown: sizes in pixels, and when a message was said.</summary>
public static class Reading
{
    /// <summary>The size of the letters, in pixels.</summary>
    public static double FontSize(TextSize size) => size switch
    {
        TextSize.Small => 13,
        TextSize.Large => 16,
        TextSize.Larger => 18,
        _ => 14,
    };

    /// <summary>From one line to the next, in pixels: whole pixels keep the text sharp.</summary>
    public static double LineHeight(TextSize size, LineSpacing spacing) => Math.Round(FontSize(size) * spacing switch
    {
        LineSpacing.Compact => 1.3,
        LineSpacing.Relaxed => 1.65,
        _ => 1.43,
    });

    /// <summary>
    /// When a message was said, in the user's own time format: the time alone for today, with day and month for this
    /// year, and with the whole date before that.
    /// </summary>
    public static string FormatTime(DateTimeOffset said, DateTimeOffset now, CultureInfo culture)
    {
        var (local, today) = (said.ToLocalTime(), now.ToLocalTime());
        var time = local.ToString("t", culture);
        return local.Date == today.Date ? time
            : local.Year == today.Year ? $"{local.ToString(culture.DateTimeFormat.MonthDayPattern, culture)}, {time}"
            : $"{local.ToString("d", culture)}, {time}";
    }
}
