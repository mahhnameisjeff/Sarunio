using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using FakeWriter = Sarunio.Core.Tests.PictureTests.FakeWriter;

namespace Sarunio.Core.Tests;

/// <summary>
/// The text for the portrait also says how that one picture was framed. None of it may decide a picture in the chat, in
/// whichever of the four ways it is asked for, and what the user writes for the picture counts first.
/// </summary>
public sealed class PictureFramingTests
{
    private static readonly Character Anna = new()
    {
        Id = "anna",
        Name = "Anna",
        Persona = "{{char}} keeps bees.",
        PortraitPrompt = "Portrait of a woman in her forties, close-up, head and shoulders, grey hair, looking at the viewer, green shawl, studio background, soft studio lighting, oil painting",
    };

    /// <summary>As small models sort it: the framing is in every part.</summary>
    private const string AnnaLook = """
        {"framing":"close-up","background":"studio background, soft studio lighting","expression":"slight smile","clothes":"green shawl, head and shoulders","person":"portrait of a woman in her forties, close-up, grey hair, looking at the viewer, slight smile","style":"oil painting portrait, soft light"}
        """;

    /// <summary>What the chat model says about the moment, without any framing of its own but the shot.</summary>
    private const string Tea = """{"place":"kitchen, morning","action":"pouring tea","clothes":"","others":"","shot":"wide shot"}""";

    private static readonly ChatMessage[] Talk = [new(ChatRole.User, "Is there tea?"), new(ChatRole.Assistant, "Of course.")];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<SceneDescription> DrawMomentAsync(string scene, string wishes = "", string look = AnnaLook, bool isSent = false)
    {
        var engine = new FakeWriter(look, """{"changed":""}""", scene);
        var known = await ScenePrompter.FindLookAsync(engine, new SamplerSettings(), Anna, "Peter", Anna.PortraitPrompt, new(), Talk, null, 8192, Ct);
        return await ScenePrompter.WriteAsync(engine, new SamplerSettings(), Anna, "Peter", known, new(), Talk, wishes, 8192, Ct, isSent: isSent);
    }

    private static Task<SceneDescription> DrawWordsAsync(string words, string picture) =>
        ScenePrompter.WriteFromWordsAsync(new FakeWriter(AnnaLook, "{}", picture), new SamplerSettings(), Anna, "Peter", Anna.PortraitPrompt, words, Ct);

    [Fact]
    public async Task Moment_HasTheLooks_ButNotTheFramingOfThePortrait()
    {
        var scene = await DrawMomentAsync(Tea);
        Assert.Equal("wide shot, woman in her forties, grey hair, green shawl, pouring tea, kitchen, morning, oil painting", scene.Prompt);
        Assert.Equal("Anna (woman in her forties, grey hair, green shawl), pouring tea, kitchen, morning", scene.Shows);
        Assert.False(scene.IsCloseUp);
    }

    /// <summary>What the 9B model answered for every picture until now: the question for the portrait itself suggests this style.</summary>
    [Fact]
    public async Task Moment_IsNoPortraitPhoto()
    {
        var look = """{"background":"kitchen with a window","expression":"slight smile","clothes":"grey hoodie","person":"woman in her late twenties, freckles","style":"natural portrait photo"}""";
        Assert.Equal("wide shot, woman in her late twenties, freckles, grey hoodie, pouring tea, kitchen, morning, natural photo", (await DrawMomentAsync(Tea, look: look)).Prompt);
    }

    [Theory]
    [InlineData("whole body, seen from behind", "full body, from behind")]
    [InlineData("a wide scene from far away", "extreme wide shot")]
    [InlineData("a portrait, close to the face", "close-up portrait")]
    public async Task Moment_IsFramedAsTheUserWishes(string wishes, string shot)
    {
        var scene = await DrawMomentAsync($$"""{"wished":"","withoutCharacter":false,"place":"beach","action":"walking","clothes":"","others":"","shot":"{{shot}}","style":""}""", wishes);
        Assert.Equal($"{shot}, woman in her forties, grey hair, green shawl, walking, beach, oil painting", scene.Prompt);
        Assert.Equal(shot == "close-up portrait", scene.IsCloseUp);
    }

    /// <summary>Models put the kind of picture into its own part, or leave it among the things that were wished for.</summary>
    [Theory]
    [InlineData("a pencil sketch", "", "pencil sketch", "wide shot, woman in her forties, grey hair, green shawl, walking, beach, pencil sketch")]
    [InlineData("a pencil sketch", "pencil sketch", "", "wide shot, pencil sketch, woman in her forties, grey hair, green shawl, walking, beach")]
    [InlineData("anime style, at night", "night sky", "", "wide shot, night sky, woman in her forties, grey hair, green shawl, walking, beach")]
    [InlineData("she looks at an old photo on the wall", "old photo on the wall", "", "wide shot, old photo on the wall, woman in her forties, grey hair, green shawl, walking, beach, oil painting")]
    public async Task Moment_IsDrawnInTheKindOfPictureTheUserWishes(string wishes, string wished, string style, string expected) => Assert.Equal(expected,
        (await DrawMomentAsync($$"""{"wished":"{{wished}}","withoutCharacter":false,"place":"beach","action":"walking","clothes":"","others":"","shot":"wide shot","style":"{{style}}"}""", wishes)).Prompt);

    /// <summary>The model does not repeat a wished place, so its own part stays empty. The portrait's place then took it.</summary>
    [Fact]
    public async Task WishedPlace_IsNotJoinedByThatOfThePortrait()
    {
        var look = """{"background":"market square, noon","expression":"","clothes":"green shawl","person":"woman","style":"oil painting"}""";
        var scene = """{"wished":"snowy mountain at night","withoutCharacter":false,"place":"","action":"climbing","clothes":"","others":"","shot":"wide shot","style":""}""";
        Assert.Equal("wide shot, snowy mountain at night, woman, green shawl, climbing, oil painting", (await DrawMomentAsync(scene, "on a snowy mountain at night", look)).Prompt);
    }

    [Fact]
    public async Task SentPicture_IsWhatWasAskedFor()
    {
        var wish = PictureRequest.DescribeWish("Anna", "Peter", [new(ChatRole.User, "Send me a photo of you in the garden!"), new(ChatRole.Assistant, "Here I am.")]);
        Assert.Equal("full body, woman in her forties, grey hair, green shawl, waving, garden, oil painting", (await DrawMomentAsync(
            """{"wished":"","withoutCharacter":false,"place":"garden","action":"waving","clothes":"","others":"","shot":"full body","style":"photo"}""", wish, isSent: true)).Prompt);
        Assert.Equal("wide shot, beehives, garden, oil painting", (await DrawMomentAsync(
            """{"wished":"beehives","withoutCharacter":true,"place":"garden","action":"","clothes":"","others":"","shot":"wide shot","style":""}""", wish, isSent: true)).Prompt);
    }

    /// <summary>People say "photo" for any picture somebody sends, so the character stays in its own style. Other kinds are meant as they are said.</summary>
    [Theory]
    [InlineData("", "photo", "full body, woman, waving, garden, oil painting")]
    [InlineData("", "natural photo", "full body, woman, waving, garden, oil painting")]
    [InlineData("photo of a beehive", "", "full body, beehive, woman, waving, garden, oil painting")]
    [InlineData("", "old photo", "full body, woman, waving, garden, old photo")]
    [InlineData("", "black and white photo", "full body, woman, waving, garden, black and white photo")]
    [InlineData("", "pencil drawing", "full body, woman, waving, garden, pencil drawing")]
    [InlineData("pencil sketch of a beehive", "", "full body, pencil sketch of a beehive, woman, waving, garden")]
    public async Task SentPhoto_KeepsTheStyleOfTheCharacter(string wished, string style, string expected) => Assert.Equal(expected, (await DrawMomentAsync(
        $$"""{"wished":"{{wished}}","withoutCharacter":false,"place":"garden","action":"waving","clothes":"","others":"","shot":"full body","style":"{{style}}"}""", "asked for",
        """{"person":"woman","style":"oil painting"}""", isSent: true)).Prompt);

    /// <summary>What the user writes into the box describes the picture itself, so there a photo is a photo. So it is when the character has no style.</summary>
    [Fact]
    public async Task WishedPhoto_IsAPhoto()
    {
        var photo = """{"wished":"","withoutCharacter":false,"place":"garden","action":"waving","clothes":"","others":"","shot":"full body","style":"photo"}""";
        Assert.EndsWith("garden, photo", (await DrawMomentAsync(photo, "as a photo")).Prompt);
        Assert.EndsWith("garden, photo", (await DrawMomentAsync(photo, "asked for", """{"person":"woman"}""", isSent: true)).Prompt);
    }

    [Theory]
    [InlineData("a battle", "", "wide shot, burning gate, woman in her forties, grey hair, charging, castle, smoke, oil painting")]
    [InlineData("old photo of Anna", "old photo, faded", "old photo, faded, wide shot, burning gate, woman in her forties, grey hair, charging, castle, smoke")]
    [InlineData("a watercolor of a battle", "", "wide shot, burning gate, woman in her forties, grey hair, charging, castle, smoke")]
    public async Task FewWords_KeepOnlyTheLooks(string words, string kind, string expected) => Assert.Equal(expected, (await DrawWordsAsync(words,
        $$"""{"subject":"burning gate","kind":"{{kind}}","shot":"wide shot","hasCharacter":true,"hasUser":false,"action":"charging","character":"","user":"","others":"","place":"castle","light":"smoke"}""")).Prompt);

    /// <summary>What users type, what the chat model writes, and what comes with an imported character.</summary>
    [Theory]
    [InlineData("portrait of a woman, red hair", "woman, red hair")]
    [InlineData("A beautiful oil painting portrait of an old smith, grey beard", "old smith, grey beard")]
    [InlineData("black and white photo of a nurse", "nurse")]
    [InlineData("bust, half body, upper body shot, red hair", "red hair")]
    [InlineData("selfie, red hair, facing the camera", "red hair")]
    [InlineData("profile view, side profile shot, in profile, from the side, red hair", "red hair")]
    [InlineData("full body, full-length portrait, cowboy shot, red hair", "red hair")]
    [InlineData("shown from the waist up, framed from the chest up, red hair", "red hair")]
    [InlineData("medium close-up with a scar on the cheek", "scar on the cheek")]
    [InlineData("(close-up:1.2), 85mm, 2:3, red hair", "red hair")]
    [InlineData("woman looking straight into the camera, eye contact, red hair", "woman, red hair")]
    [InlineData("sitting on a chair, arms crossed, hands on her hips, leaning against a wall, red hair", "red hair")]
    [InlineData("woman against a plain grey background, blurred background, bokeh, soft studio lighting", "woman")]
    [InlineData("woman, digital painting, anime style", "woman")]
    [InlineData("strong profile, large bust, full figure, standing six feet tall, medium-length hair, looking young", "strong profile, large bust, full figure, standing six feet tall, medium-length hair, looking young")]
    [InlineData("portrait painter, wedding photographer, stand-up comic, studio musician", "portrait painter, wedding photographer, stand-up comic, studio musician")]
    [InlineData("tattoo of a wolf, shoulder-length hair, in her thirties, light skin", "tattoo of a wolf, shoulder-length hair, in her thirties, light skin")]
    public void Looks_StayWithoutTheFraming(string person, string expected) => Assert.Equal(expected, ScenePrompter.WithoutPortrait(new() { Person = person }).Person);

    [Theory]
    [InlineData("full-length coat, knee-high boots, shirt with a cartoon", "full-length coat, knee-high boots, shirt with a cartoon")]
    [InlineData("knitted sweater visible from the chest up, scarf", "knitted sweater, scarf")]
    public void Clothes_StayWithoutTheFraming(string clothes, string expected) => Assert.Equal(expected, ScenePrompter.WithoutPortrait(new() { Clothes = clothes }).Clothes);

    [Theory]
    [InlineData("natural portrait photo, soft light", "natural photo")]
    [InlineData("studio portrait photography, dramatic lighting, detailed", "photography, detailed")]
    [InlineData("oil painting of a woman in her forties", "oil painting")]
    [InlineData("anime portrait, headshot", "anime")]
    [InlineData("portrait", "")]
    [InlineData("digital painting, detailed", "digital painting, detailed")]
    [InlineData("Studio Ghibli style, light watercolor", "Studio Ghibli style, light watercolor")]
    [InlineData("in the style of Rembrandt", "in the style of Rembrandt")]
    public void KindOfPicture_StaysWithoutTheFraming(string style, string expected) => Assert.Equal(expected, ScenePrompter.WithoutPortrait(new() { Style = style }).Style);

    [Theory]
    [InlineData("studio background, studio lighting", "")]
    [InlineData("dark blurred backdrop", "")]
    [InlineData("studio", "")]
    [InlineData("harbour in the background, morning light", "harbour, morning light")]
    [InlineData("recording studio, night", "recording studio, night")]
    public void Backdrop_IsNoPlace(string background, string expected) => Assert.Equal(expected, ScenePrompter.WithoutPortrait(new() { Background = background }).Background);

    /// <summary>The look of a conversation is kept, so the next picture would have gone on with the old words.</summary>
    [Fact]
    public async Task KeptLook_LosesTheFramingToo_WithoutAnotherQuestion()
    {
        var found = await ScenePrompter.FindLookAsync(new FakeWriter(AnnaLook, """{"changed":""}"""), new SamplerSettings(), Anna, "Peter", Anna.PortraitPrompt, new(), Talk, null, 8192, Ct);
        var before = found with { Person = "close-up portrait of a woman", Clothes = "red dress", Style = "natural portrait photo" };
        Assert.Equal(found with { Person = "woman", Clothes = "red dress", Style = "natural photo" },
            await ScenePrompter.FindLookAsync(new FakeWriter(), new SamplerSettings(), Anna, "Peter", Anna.PortraitPrompt, new(), Talk, before, 8192, Ct));
    }

    /// <summary>A model that can only start from the portrait would otherwise turn her face to the viewer again.</summary>
    [Theory]
    [InlineData("close-up from behind", "", false)]
    [InlineData("close-up", "seen from the side", false)]
    [InlineData("close-up", "red hat, bag over the shoulder", true)]
    [InlineData("close-up", "cat peeking from behind the curtain", true)]
    public async Task CloseUpOfAnotherSide_DoesNotStartFromThePortrait(string shot, string wished, bool expected) => Assert.Equal(expected, (await DrawMomentAsync(
        $$"""{"wished":"{{wished}}","withoutCharacter":false,"place":"beach","action":"waiting","clothes":"","others":"","shot":"{{shot}}","style":""}""", "as told")).IsCloseUp);

    /// <summary>Only a kind of picture takes the place of the portrait's, not a thing or something she does.</summary>
    [Theory]
    [InlineData("a pencil sketch of her", true)]
    [InlineData("as an oil painting", true)]
    [InlineData("at night, in watercolor", true)]
    [InlineData("make it look like an old photo", true)]
    [InlineData("black and white photo", true)]
    [InlineData("photorealistic, rain", true)]
    [InlineData("comic style", true)]
    [InlineData("Anna painting", false)]
    [InlineData("she is drawing a map", false)]
    [InlineData("reading a comic", false)]
    [InlineData("holding a photo of her mother", false)]
    [InlineData("in a photo studio", false)]
    [InlineData("full body, from behind", false)]
    public async Task OnlyAWishedKindOfPicture_ReplacesThatOfThePortrait(string wishes, bool isKind) => Assert.Equal(!isKind, (await DrawMomentAsync(
        """{"wished":"","withoutCharacter":false,"place":"beach","action":"waiting","clothes":"","others":"","shot":"wide shot","style":""}""", wishes)).Prompt.EndsWith("oil painting", StringComparison.Ordinal));

    [Fact]
    public async Task ExactWords_GetNothingFromThePortrait() => Assert.Equal("full body, from behind, a woman on a pier, ink drawing",
        await Task.Run(() => ScenePrompter.UseWords("full body, from behind, a woman on a pier, ink drawing").Prompt, Ct));

    /// <summary>The portrait still is one, with every word the user or the model chose for it.</summary>
    [Fact]
    public async Task Portrait_StaysAPortrait()
    {
        var engine = new FakeWriter("""{"person":"woman in her forties","face":"grey hair, looking at the viewer","clothes":"green shawl","background":"studio background","style":"natural portrait photo, soft light"}""");
        Assert.Equal("portrait, head and shoulders, woman in her forties, grey hair, looking at the viewer, green shawl, studio background, natural portrait photo, soft light",
            await PortraitPrompter.WriteAsync(engine, new SamplerSettings(), Anna, Ct));
        Assert.Equal(Anna.PortraitPrompt, new AppSettings().ToImageRequest(Anna.PortraitPrompt, PortraitPrompter.NegativePrompt, null, isScene: false).Prompt);
    }
}
