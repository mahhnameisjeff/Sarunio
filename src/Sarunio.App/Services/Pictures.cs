using System.IO;
using System.Windows.Media.Imaging;
using Sarunio.Core.Privacy;

namespace Sarunio.App.Services;

/// <summary>Loads and converts portraits.</summary>
internal static class Pictures
{
    private const int PortraitWidth = 160;

    /// <summary>For a picture in the transcript or a gallery: sharp at its size, without holding every picture in full.</summary>
    private const int PreviewWidth = 480;
    private const int LargestSide = 1024;

    /// <summary>A small file can unpack to gigabytes. No camera takes more than this.</summary>
    private const long MostPixels = 120_000_000;

    /// <inheritdoc cref="Load(string?, bool)"/>
    public static BitmapImage? LoadPreview(string? path) => Load(path, PreviewWidth);

    /// <returns>Null when there is no picture, or it cannot be shown. A broken picture is no reason to stop.</returns>
    /// <param name="isLarge">In full size, instead of the small one for a portrait beside a name.</param>
    public static BitmapImage? Load(string? path, bool isLarge = false) => Load(path, isLarge ? 0 : PortraitWidth);

    private static BitmapImage? Load(string? path, int width)
    {
        if (path is null)
        {
            return null;
        }

        try
        {
            return Load(PrivateFiles.Read(path), width);
        }
        catch (Exception e) when (IsUnreadable(e) || e is InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Shows a picture that is not in a file yet.</summary>
    public static BitmapImage Load(byte[] png) => Load(png, 0);

    private static BitmapImage Load(byte[] png, int width)
    {
        using var data = new MemoryStream(png);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = width;
        image.StreamSource = data;
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>Turns any picture Windows can read into a PNG of reasonable size.</summary>
    /// <exception cref="InvalidDataException">The file is not a picture.</exception>
    public static byte[] ToPng(byte[] picture)
    {
        using var file = new MemoryStream(picture);
        return ToPng(file);
    }

    /// <returns>A name made of the character's name and the picture's own.</returns>
    public static string SuggestFile(string characterName, string picture) => $"{ToFileName(characterName)} {Path.GetFileName(picture)}";

    /// <summary>Leaves out what Windows does not allow in the name of a file.</summary>
    public static string ToFileName(string characterName) =>
        string.Concat(characterName.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim(' ', '.') is { Length: > 0 } name ? name : "character";

    /// <summary>Copies a character's picture to anywhere else, where every program can open it.</summary>
    public static Task SaveAsync(string picture, string target) => Task.Run(async () => await File.WriteAllBytesAsync(target, await PrivateFiles.ReadAsync(picture)));

    private static byte[] ToPng(Stream file)
    {
        try
        {
            // Reads only the size, before anything is unpacked.
            var size = BitmapFrame.Create(file, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
            if ((long)size.PixelWidth * size.PixelHeight > MostPixels)
            {
                throw new InvalidDataException("This picture is too large. Make it smaller first.");
            }

            file.Position = 0;
            BitmapSource picture = BitmapFrame.Create(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var scale = (double)LargestSide / Math.Max(picture.PixelWidth, picture.PixelHeight);
            if (scale < 1)
            {
                picture = new TransformedBitmap(picture, new System.Windows.Media.ScaleTransform(scale, scale));
            }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using var png = new MemoryStream();
            encoder.Save(png);
            return png.ToArray();
        }
        catch (Exception e) when (IsUnreadable(e))
        {
            throw new InvalidDataException("This file is not a picture Windows can read.", e);
        }
    }

    private static bool IsUnreadable(Exception e) =>
        e is NotSupportedException or FileFormatException or IOException or ArgumentException or OverflowException or OutOfMemoryException or System.Runtime.InteropServices.COMException;
}
