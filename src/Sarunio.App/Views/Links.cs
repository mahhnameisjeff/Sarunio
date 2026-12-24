using System.ComponentModel;
using System.Diagnostics;

namespace Sarunio.App.Views;

/// <summary>Opens pages outside the app, when the user clicks on them.</summary>
internal static class Links
{
    /// <summary>Where new versions are. The app itself never looks there.</summary>
    public static Uri Releases { get; } = new("https://github.com/mahhnameisjeff/Sarunio/releases/latest");

    /// <summary>Only web pages and pages of the Windows settings; everything else is ignored.</summary>
    public static void Open(Uri page)
    {
        if (page.Scheme != Uri.UriSchemeHttps && page.Scheme != "ms-settings")
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception)
        {
            // Windows has no program for it.
        }
    }
}
