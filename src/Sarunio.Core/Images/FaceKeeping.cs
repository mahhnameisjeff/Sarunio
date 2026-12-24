namespace Sarunio.Core.Images;

/// <summary>How a picture keeps the face of the character's portrait. Later ways keep it better.</summary>
public enum FaceWay
{
    /// <summary>Drawn from the words alone.</summary>
    None,

    /// <summary>
    /// The portrait is where drawing starts. Works with every model, and keeps face, hair and clothes, but also the
    /// framing, so it is only for close-ups; see <see cref="FaceKeeping.Apply"/>.
    /// </summary>
    StartImage,

    /// <summary>An editing model takes the portrait and the scene, and keeps the person (FLUX.2 and FLUX.3 klein, FLUX.1 Kontext, Qwen-Image-Edit).</summary>
    Editing,
}

/// <summary>Chooses how to keep the face, and fits the request to it.</summary>
public static class FaceKeeping
{
    /// <summary>
    /// How much of the portrait a start image may change, from 0 to 1. Lower keeps the face better and leaves the
    /// picture looking like the portrait; at 0.7 the place changes and the face is still recognisable. From 0.85 on the
    /// face is lost, while the portrait still keeps things out of the scene.
    /// </summary>
    public const double StartImageStrength = 0.7;

    /// <summary>The best way a model offers, or <see cref="FaceWay.None"/>.</summary>
    public static FaceWay Best(IEnumerable<FaceWay> offered) => offered.DefaultIfEmpty(FaceWay.None).Max();

    /// <summary>What the user is told about a way, in a few words.</summary>
    public static string Describe(FaceWay way) => way switch
    {
        FaceWay.StartImage => "starting from the portrait",
        FaceWay.Editing => "keeping the person of the portrait",
        _ => "from the description alone",
    };

    /// <summary>Uses the portrait in the best way the model allows.</summary>
    /// <param name="offered">What the loaded image model can do; see <see cref="IImageGenerator.FaceWays"/>.</param>
    /// <param name="portrait">The character's portrait; null when it has none.</param>
    /// <param name="keepsFace">False when the user turned it off.</param>
    /// <param name="isCloseUp">
    /// The picture is framed like the portrait. A model that can only start from the portrait repeats it in any other
    /// picture: no full body, no new place, none of the things the user asked for. The words then have to do.
    /// </param>
    /// <returns>The request, and a sentence for the user when the face cannot be kept although it should be.</returns>
    public static (ImageRequest Request, string? Note) Apply(ImageRequest request, IReadOnlyCollection<FaceWay> offered, RgbPicture? portrait, bool keepsFace, bool isCloseUp)
    {
        if (!keepsFace || portrait is null)
        {
            return (request with { Face = null, FaceWay = FaceWay.None }, null);
        }

        var way = Best(offered);
        return way switch
        {
            FaceWay.None => (request with { Face = null, FaceWay = FaceWay.None },
                "The portrait cannot be used here, so the picture is drawn from the description alone."),
            FaceWay.StartImage when !isCloseUp => (request with { Face = null, FaceWay = FaceWay.None },
                "This image model keeps the face only in close-ups, so the scene is drawn from the description."),
            FaceWay.Editing => (request with { Face = portrait, FaceWay = way, Prompt = $"the same person as in the reference picture, {request.Prompt}" }, null),
            _ => (request with { Face = portrait, FaceWay = way }, null),
        };
    }

    /// <summary>Reads a portrait to keep its face.</summary>
    /// <param name="path">The portrait file; null when the character has none.</param>
    /// <returns>Null when there is none, or it cannot be read; then the picture is drawn from the words, as before.</returns>
    public static RgbPicture? LoadPortrait(string? path)
    {
        if (path is null)
        {
            return null;
        }

        try
        {
            return RgbPicture.FromPng(Privacy.PrivateFiles.Read(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            DebugLog.Write("Picture", "The portrait could not be read to keep its face", e.Message);
            return null;
        }
    }
}
