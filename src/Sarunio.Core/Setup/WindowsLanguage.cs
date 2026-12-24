using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Sarunio.Core.Speech;

namespace Sarunio.Core.Setup;

/// <summary>
/// Which language the user probably speaks, from the Windows settings. Many people use Windows in English and speak
/// something else at home, so the country counts too. Nothing is asked over the internet, and no location is measured.
/// </summary>
public static partial class WindowsLanguage
{
    private const int TextSize = 64;

    public static string Guess() => Languages.Guess(CultureInfo.CurrentUICulture, LanguageOf(FindCountry()), CultureInfo.CurrentCulture);

    /// <returns>The country chosen in the Windows settings under Time and language, for example "LV". Null when there is none.</returns>
    internal static string? FindCountry()
    {
        var name = new char[TextSize];
        var length = GetUserDefaultGeoName(name, name.Length);
        return length > 1 ? new string(name, 0, length - 1) : null;
    }

    /// <returns>What most people speak in a country, for example "lv" for "LV". Null when Windows does not know.</returns>
    internal static string? LanguageOf(string? country)
    {
        // For a region of the world instead of a country, Windows answers with English.
        if (country is not { Length: 2 })
        {
            return null;
        }

        try
        {
            var likely = new byte[TextSize];
            var length = AddLikelySubtags($"und_{country}", likely, likely.Length, out var error);
            return error <= 0 && length > 0 ? Encoding.ASCII.GetString(likely, 0, length).Split('_')[0] : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // Came with Windows 10 version 1903.
            return null;
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetUserDefaultGeoName", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetUserDefaultGeoName([Out] char[] name, int size);

    /// <summary>From the language library that is part of Windows: completes "und_LV" to "lv_Latn_LV".</summary>
    [LibraryImport("icu.dll", EntryPoint = "uloc_addLikelySubtags", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int AddLikelySubtags(string locale, [Out] byte[] completed, int size, out int error);
}
