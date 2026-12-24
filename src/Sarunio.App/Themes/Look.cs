using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace Sarunio.App.Themes;

/// <summary>
/// Sarunio's own colours: a teal accent, the colour of the app icon, in place of the one from Windows, and the palette of the theme in use.
/// Applied again whenever the theme changes, also when Windows changes it while the app runs.
/// </summary>
public static class Look
{
    private const string PaletteFolder = "Themes/Palette.";

    private static bool _isReloading;

    /// <summary>Call once, after the application's resources are loaded and before the first window.</summary>
    public static void Start()
    {
        ApplicationThemeManager.Changed += (theme, _) => Use(theme);
        Use(ApplicationThemeManager.GetAppTheme());
    }

    /// <summary>The name of the palette file for a theme.</summary>
    public static string PaletteFor(ApplicationTheme theme) => theme switch
    {
        ApplicationTheme.Dark => "Dark",
        ApplicationTheme.HighContrast => "HighContrast",
        _ => "Light",
    };

    private static void Use(ApplicationTheme theme)
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        var assembly = typeof(Look).Assembly.GetName().Name;
        var palette = new ResourceDictionary
        {
            Source = new Uri($"/{assembly};component/{PaletteFolder}{PaletteFor(theme)}.xaml", UriKind.Relative),
        };

        // The new one goes in before the old one leaves, so nothing is ever without its colour.
        var merged = app.Resources.MergedDictionaries;
        var old = merged.Where(d => d.Source?.OriginalString.Contains(PaletteFolder, StringComparison.OrdinalIgnoreCase) == true).ToList();
        merged.Add(palette);
        foreach (var dictionary in old)
        {
            merged.Remove(dictionary);
        }

        if (theme == ApplicationTheme.HighContrast)
        {
            // The user chose these colours to be able to read the screen.
            ApplicationAccentColorManager.Apply(ApplicationAccentColorManager.GetColorizationColor(), theme);
        }
        else
        {
            ApplicationAccentColorManager.Apply(
                (Color)palette["SarunioAccentColor"],
                (Color)palette["SarunioAccentPrimaryColor"],
                (Color)palette["SarunioAccentSecondaryColor"],
                (Color)palette["SarunioAccentTertiaryColor"]);
        }

        // The brushes of WPF UI's theme (a primary button, a switch, a slider) take the accent once, when they are
        // first used, and the theme was put in place before this ran: with controls on screen they already hold the
        // accent of the theme before. Putting the theme in place once more makes them take the right one.
        if (_isReloading)
        {
            return;
        }

        _isReloading = true;
        try
        {
            ApplicationThemeManager.Apply(theme, updateAccent: false);
        }
        finally
        {
            _isReloading = false;
        }
    }
}
