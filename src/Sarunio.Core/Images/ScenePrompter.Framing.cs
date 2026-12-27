using System.Text.RegularExpressions;

namespace Sarunio.Core.Images;

/// <summary>
/// The text for the portrait also says how that one picture was taken: "portrait of", "close-up", "looking at the viewer",
/// "studio background". In the text for a scene these words stood beside the framing the user had wished for, and won. The
/// question that sorts the text has a part for them, but small models still leave some with the looks, and the kind of
/// picture they answer is mostly "natural portrait photo".
/// </summary>
public static partial class ScenePrompter
{
    /// <summary>What a picture can be, as a noun.</summary>
    private const string Picture = @"(?:photo(?:s|graphs?|graphy)?|polaroids?|snapshots?|pictures?|images?|paintings?|drawings?|sketch(?:es)?|illustrations?|renders?|renderings?|artworks?|portraits?|portraiture|depictions?|cartoons?|manga|anime|watercolou?rs?|engravings?|etchings?|woodcuts?|(?:pixel|line|concept) art|(?:film|movie) stills?)";

    private const string Colour = "white|black|gr[ae]y|beige|brown|cream|blue|green|red|pink|purple|yellow|orange";

    /// <summary>Leaves what the character looks like, and the kind of picture without its framing.</summary>
    /// <returns>The same one when there was nothing to leave out.</returns>
    internal static KnownLook WithoutPortrait(KnownLook look)
    {
        // What the model has put into two parts belongs to the portrait.
        var ofPortrait = new HashSet<string>([.. Split(look.Framing), .. Split(look.Expression), .. Split(look.Style)], StringComparer.OrdinalIgnoreCase);
        string Looks(string part) => Keep(part, p => ofPortrait.Contains(p) || Pose().IsMatch(p) ? "" : OnlyPicture().Replace(TakeFraming(PictureOf().Replace(p, "")), ""));
        var kept = look with
        {
            Person = Looks(look.Person),
            Clothes = Looks(look.Clothes),
            Background = Keep(look.Background, p => OnlyStudio().Replace(TakeFraming(p), "")),

            // The light was that of the portrait, too. A scene has its own.
            Style = Keep(look.Style, p => OnlyLight().Replace(TakeFraming(OfWhom().Replace(p, "")), "")),
        };
        return kept == look ? look : kept;
    }

    private static string Keep(string part, Func<string, string> clean) => string.Join(", ", Split(part).Select(clean).Where(p => p.Length > 0));

    /// <summary>"Close-up of a woman" becomes "woman", and "natural portrait photo" becomes "natural photo".</summary>
    private static string TakeFraming(string phrase)
    {
        if (OnlyFraming().IsMatch(phrase))
        {
            return "";
        }

        var rest = Framing().Replace(phrase, " ");
        if (rest == phrase)
        {
            return phrase;
        }

        rest = LooseEnds().Replace(Spaces().Replace(rest, " "), "");
        return rest.Any(char.IsLetter) ? rest : "";
    }

    /// <summary>
    /// The user, or the chat model for them, names a kind of picture. The portrait's own would contradict it, as in "pencil
    /// sketch, oil painting". Things in the picture do not count, such as "an old photo on the wall".
    /// </summary>
    private static bool NamesPicture(params string[] texts) => texts.SelectMany(t => t.Split([',', '.', ';', ':', '!', '?', '"', '\n'])).Any(p => NamedPicture().IsMatch(p));

    /// <summary>Wherever it stands in a phrase. A "full-length coat" and a "strong profile" are looks, so such words need a picture after them.</summary>
    [GeneratedRegex(@"\b(?:"
        + @"(?:(?:extreme|medium|tight) )?close[- ]?ups?(?: (?:shot|view))?"
        + @"|(?:(?:passport|studio|profile|bust|full[- ]length|(?:upper|half|full)[- ]body|(?:chest|shoulders?|waist|hips?|knees?|thighs?)[- ]up) )+(?=" + Picture + @"\b)"
        + @"|(?:self[- ])?portrait(?:s|ure)?\b(?! (?:painter|artist|photographer))(?: (?:format|orientation|mode|style|shot|view|lens)\b)?"
        + @"|head[- ]?shots?|mug[- ]?shots?|selfies?"
        + @"|(?:(?:framed|shown|seen|visible|cropped) )?(?:(?:from|at) )?(?:the )?(?:head (?:and|&|to) shoulders?|(?:chest|shoulders?|waist|hips?|knees?|thighs?)[- ]up)(?: (?:shot|view|framing))?"
        + @"|(?:(?:extreme|medium|very|wide|long|full|half|close|american|cowboy|establishing|bust|profile|side|studio|beauty|(?:three[- ]quarters?|3/4)|(?:low|high|wide)[- ]angle|eye[- ]level|full[- ]length|(?:upper|half|full)[- ]body) )+shots?"
        + @"|(?:side|profile|front|frontal|back|rear|three[- ]quarters?|3/4|low[- ]angle|high[- ]angle|bird'?s[- ]eye|worm'?s[- ]eye|over[- ]the[- ]shoulder) (?:view|profile|perspective)"
        + @"|(?:low|high|wide|dutch|camera)[- ]angle"
        + @"|(?:looking|gazing|staring|glancing|smiling|facing|turned|turning|posing)(?: (?:\w+ly|straight|back|up|down))*(?: (?:at|into|in|to|for|towards?))? (?:the )?(?:viewer|camera|lens|photographer)"
        + @"|(?:(?:direct|steady) )?eye contact(?: with (?:the )?(?:viewer|camera))?"
        + @"|(?:square|vertical|horizontal|landscape) (?:format|orientation|crop|composition)|aspect ratio(?: of)?(?: \d+:\d+)?"
        + @"|(?:in )?(?:(?:soft|harsh|dramatic|bright|warm|even|professional) )*studio (?:light(?:ing|s)?|setting|set[- ]?up)|(?:(?:shallow|low) )?depth of field|bokeh|\d{2,3} ?mm(?: lens)?"
        + @"|(?:in front of |against |with |in )?(?:(?:an?|the) )?(?:(?:soft|softly|blurred|blurry|out[- ]of[- ]focus|plain|neutral|simple|solid|clean|empty|dark|light|bright|muted|warm|pastel|gradient|abstract|minimal(?:ist)?|seamless|studio|" + Colour + @")[ -])*(?:background|backdrop)"
        + @")\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Framing();

    /// <summary>Says how a picture is framed only when nothing else is in the phrase.</summary>
    [GeneratedRegex(@"\A(?:(?:in |a )?(?:full|upper|half|whole)[- ]body|full[- ]length|bust|(?:in )?profile|(?:seen |viewed |shown )?from (?:the )?(?:behind|back|front|side|above|below)|front(?:al|[- ]facing)|facing forwards?|cent(?:er|re)d(?: composition)?|symmetrical composition|\d+:\d+)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnlyFraming();

    /// <summary>What somebody did while the portrait was made. Nobody looks like that wherever they are.</summary>
    [GeneratedRegex(@"\A(?:(?:sitting|seated|leaning|kneeling|crouching|lying|posing|gazing|staring|facing|standing(?!.*\btall\b))\b|(?:looking|glancing) (?:\w+ly |straight )?(?:at|into|away|over|up|down|to|towards?|out|off|back|ahead)\b|(?:arms|legs|hands) (?:crossed|folded|clasped)|(?:crossed|folded) arms|hands? (?:on|in) (?:the |\w+ )?(?:hips?|pockets?|chin|lap)|head (?:slightly )?(?:tilted|turned))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pose();

    /// <summary>"Oil painting of a", in front of what somebody looks like.</summary>
    [GeneratedRegex(@"\A(?:black[- ]and[- ]white )?(?:(?!(?:with|and|holding|carrying|wearing|tattoo\w*)\b)[\w'-]+ ){0,4}(?:" + Picture + @"|close[- ]?up|head[- ]?shot|shot|view) of (?:(?:an?|the) )?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PictureOf();

    /// <summary>" of a woman", behind the kind of picture.</summary>
    [GeneratedRegex(@"(?<=\b" + Picture + @") of .*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OfWhom();

    /// <summary>A kind of picture among the looks. Those with a word such as "with" in front are things.</summary>
    [GeneratedRegex(@"\A(?:(?!(?:with|and|holding|carrying|wearing|tattoo\w*)\b)[\w'-]+ ){0,3}" + Picture + @"(?: style)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnlyPicture();

    [GeneratedRegex(@"\A(?:in )?(?:(?:an?|the) )?(?:(?:photo\w*|plain|simple|neutral) )?studio\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnlyStudio();

    [GeneratedRegex(@"\A.*\b(?:light|lights|lighting|lit|sunlight|daylight|glow|shadows?)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnlyLight();

    /// <summary>What is left of a phrase around the words that were taken out: " of a woman", "painting in".</summary>
    [GeneratedRegex(@"\A(?:\W|(?:of|with|and|showing|an?|the)\b)+|(?:\W|\b(?:of|with|and|in|from|on|as|an?|the|at|for))+\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LooseEnds();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>"Photo" or "a picture of", which say nothing about the kind. An "old photo" does, and so does a "realistic photo".</summary>
    [GeneratedRegex(@"\A\W*(?:(?:an?|the|natural|casual|simple|digital|phone|colou?r) )*(?:photo(?:s|graphs?|graphy)?|pictures?|images?|pics?|snapshots?|selfies?)(?: of (?:(?:an?|the) )?|\W*\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnyPicture();

    /// <summary>
    /// "A pencil sketch of you", "as an oil painting", "anime style". Painting and drawing are also what somebody does, so they need
    /// a word that tells the picture.
    /// </summary>
    [GeneratedRegex(@"\A\W*(?:(?:please )?(?:make|draw|do|paint|show)(?: (?:it|this|that|me|you|us|her|him|them))? )?(?:(?:as|in|like) )?(?:(?:an?|the) )?(?:black[- ]and[- ]white )?"
        + @"(?:(?:(?!(?:with|and|on|at|by|to|near|is|are|her|his|my|your|their|\w+ing)\b)[\w'’-]+ ){0,3}(?:photo(?:graph|graphy)?|polaroid|snapshot|sketch|illustration|render(?:ing)?|cartoon|comic|manga|anime|watercolou?r|engraving|etching|woodcut|(?:pixel|line|concept) art|(?:film|movie) still)"
        + @"|(?:[\w'’-]+ )?(?:oil|acrylic|digital|gouache|watercolou?r|pencil|ink|pen|charcoal|pastel|chalk|crayon|line|cave|old|fantasy|classical|abstract|child'?s|children'?s|baroque|renaissance|impressionist) (?:painting|drawing)|(?:painting|drawing)(?= of\b))(?=\W*\z| of\b| style\b)"
        + @"|\b(?:as|like) (?:(?:an?|the) )?(?:(?!\w+ing\b)[\w'’-]+ ){0,3}(?:photo(?:graph)?|painting|drawing|sketch|illustration|cartoon|comic|manga|anime|watercolou?r)(?=\W*\z| style\b)"
        + @"|\bin (?:the style of|watercolou?rs?|oils?|pencil|charcoal|(?:pixel|line) art)(?=\W*\z| )"
        + @"|\b(?:photo|painting|drawing|sketch|comic|cartoon|manga|anime|watercolou?r|(?:pixel|line) art)[- ]style\b"
        + @"|\b(?:photo-?realistic|hyper-?realistic|photo-?realism)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedPicture();
}
