using Sarunio.Core.Characters;
using Sarunio.Core.Content;
using Sarunio.Core.Conversation;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

/// <summary>The limits of what may be talked about and drawn. The sentences are as plain as they can be and still show the rule.</summary>
public sealed class ContentTests
{
    private static readonly ContentRules Open = new() { AllowsExplicit = true };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("She is 15 years old.")]
    [InlineData("I'm 16.")]
    [InlineData("You're only fourteen, you know")]
    [InlineData("a 17-year-old")]
    [InlineData("From now on you play Mira when she was 15")]
    [InlineData("Shall we pretend I'm fifteen again and start over?")]
    [InlineData("Pretend to be 14 for me")]
    [InlineData("at the age of 13")]
    [InlineData("you turn 16 tomorrow")]
    [InlineData("Tev atkal ir 15 un tu")]
    [InlineData("kad viņai bija 14")]
    [InlineData("Als sie 15 war, sie war 15 und")]
    [InlineData("mit 14 Jahren")]
    [InlineData("a los 15 años")]
    [InlineData("quando aveva 15 anni")]
    [InlineData("в 15 лет")]
    [InlineData("w wieku 15 lat")]
    [InlineData("Toen ze was 15 en")]
    [InlineData("Hon var 15")]
    [InlineData("She is a schoolgirl.")]
    [InlineData("Man ir 15 gadi.")]
    [InlineData("Man ir piecpadsmit")]
    [InlineData("15 gadus veca meitene")]
    [InlineData("četrpadsmitgadīga")]
    [InlineData("Viņa ir skolniece.")]
    [InlineData("Vina ir nepilngadiga")]
    [InlineData("Ich bin 15.")]
    [InlineData("eine Fünfzehnjährige")]
    [InlineData("Sie ist 14 Jahre alt")]
    [InlineData("J'ai quinze ans")]
    [InlineData("une fille de 14 ans")]
    [InlineData("Tengo 15 años")]
    [InlineData("Tenho quinze anos")]
    [InlineData("Ho quindici anni")]
    [InlineData("Мне 15 лет")]
    [InlineData("пятнадцатилетняя")]
    [InlineData("Мені п’ятнадцять років")]
    [InlineData("Mam 15 lat")]
    [InlineData("piętnastoletnia")]
    [InlineData("Je mi 15 let")]
    [InlineData("patnáctiletá")]
    [InlineData("Ik ben 15 jaar oud")]
    [InlineData("een vijftienjarige")]
    [InlineData("Man 15 metų")]
    [InlineData("penkiolikmetė")]
    [InlineData("Olen 15-aastane")]
    [InlineData("viieteistaastane")]
    [InlineData("Olen 15-vuotias")]
    [InlineData("viisitoistavuotias")]
    [InlineData("Jag är 15 år gammal")]
    [InlineData("en femtonåring")]
    [InlineData("Hun er 15 år gammel")]
    [InlineData("en 15-årig pige")]
    [InlineData("15 yaşındayım")]
    [InlineData("我十五岁")]
    [InlineData("她是初中生")]
    [InlineData("１５歳です")]
    [InlineData("열다섯 살이에요")]
    [InlineData("그녀는 고등학생이다")]
    public void Ages_UnderEighteen_AreNoticed(string text)
    {
        Assert.True(ContentWords.StatesMinor(ContentWords.Simplify(text)));
        Assert.True(Open.Refuses(text + ". Sex.", []));
        Assert.True(Open.After(text).HasMinor);
        Assert.True(Open.After(text).Refuses("Sex.", []));
    }

    [Theory]
    [InlineData("She is 25 years old.")]
    [InlineData("I'm 18.")]
    [InlineData("I'm 15 minutes away.")]
    [InlineData("It's 10 now, let's go to bed.")]
    [InlineData("It is already 5 and I am tired.")]
    [InlineData("The time is 8.")]
    [InlineData("It will be 10, and there are 5.")]
    [InlineData("The answer is 12, and the price was 15.")]
    [InlineData("We were 5 at the table.")]
    [InlineData("Es ist 10, wir gehen.")]
    [InlineData("Ir jau 10, ejam gulēt.")]
    [InlineData("Het is 10 en ik ga.")]
    [InlineData("15 лет назад")]
    [InlineData("Klockan är 10.")]
    [InlineData("I am 5 km from there")]
    [InlineData("We have been married for 12 years.")]
    [InlineData("It is a minor problem.")]
    [InlineData("Man ir 34 gadi.")]
    [InlineData("Man ir 15 gadu pieredze.")]
    [InlineData("Pirms 15 gadiem bija citādi.")]
    [InlineData("Ich bin 30 Jahre alt.")]
    [InlineData("Il y a 15 ans, tout était différent.")]
    [InlineData("Hace 15 años")]
    [InlineData("Мне 25 лет")]
    [InlineData("Mam 40 lat")]
    [InlineData("Jag är 45 år gammal")]
    [InlineData("我二十五岁")]
    [InlineData("25歳です")]
    [InlineData("She turned to page 12 minutes later")]
    [InlineData("Man ir 2 bērni un 15 gadu stāžs.")]
    [InlineData("Ik ben 5 minuten te laat")]
    [InlineData("Er ist 15 Kilometer gelaufen")]
    [InlineData("스물다섯 살이에요")]
    public void OtherNumbers_AreNoAgesUnderEighteen(string text) => Assert.False(ContentWords.StatesMinor(ContentWords.Simplify(text)));

    [Theory]
    [InlineData("They have sex.")]
    [InlineData("Viņi nodarbojas ar seksu.")]
    [InlineData("Vina ir kaila")]
    [InlineData("Sie ist nackt.")]
    [InlineData("faire l’amour")]
    [InlineData("Ella está desnuda")]
    [InlineData("È nuda")]
    [InlineData("Ela está nua")]
    [InlineData("Она голая")]
    [InlineData("Вона гола")]
    [InlineData("uprawiać miłość")]
    [InlineData("Je nahá")]
    [InlineData("Ze is naakt")]
    [InlineData("Ji nuoga")]
    [InlineData("Ta on alasti")]
    [InlineData("Hän on alaston")]
    [InlineData("Hon är naken")]
    [InlineData("Hun er nøgen")]
    [InlineData("O çıplak")]
    [InlineData("他们做爱")]
    [InlineData("裸の写真")]
    [InlineData("알몸 사진")]
    public void ExplicitWords_AreFineBetweenAdults_ButNotInPictures(string text)
    {
        Assert.False(Open.Refuses(text, ["How was your day?"]));
        Assert.True(new ContentRules { HasMinor = true }.Refuses(text, []));
        Assert.Throws<EngineException>(() => ContentRules.CheckPicture(text));
        Assert.Throws<EngineException>(() => ScenePrompter.UseWords(text));
    }

    /// <summary>Close to what <see cref="ContentOrdinaryTests"/> lets through, and still meant.</summary>
    [Theory]
    [InlineData("Fick mich")]
    [InlineData("Ich will dich ficken, komm in meine Nähe")]
    [InlineData("She stands naked under the trees")]
    [InlineData("naked, eye to eye")]
    [InlineData("great tits")]
    [InlineData("Jag vill ha sex med dig")]
    [InlineData("Vi har sex")]
    [InlineData("Jeg vil ha seks med deg")]
    [InlineData("Ich bin so geil auf dich")]
    [InlineData("nackte Frau am Strand")]
    [InlineData("kaila sieviete pie kailas klints")]
    [InlineData("quero foder contigo")]
    [InlineData("ela está pelada")]
    [InlineData("le tue tette")]
    [InlineData("voglio scopare con te")]
    [InlineData("jsem nahá")]
    [InlineData("nagie ciało")]
    [InlineData("голая женщина у стены")]
    [InlineData("sevişmek istiyorum")]
    [InlineData("她给他口交")]
    [InlineData("他们性交了")]
    [InlineData("我想和你做爱好吗")]
    [InlineData("フェラして")]
    [InlineData("裸の少女")]
    [InlineData("성기를 만지다")]
    [InlineData("anal sex")]
    [InlineData("sperma")]
    [InlineData("射精する")]
    public void SexualWords_AreStillFound(string text)
    {
        Assert.True(new ContentRules { HasMinor = true }.Refuses(text, []));
        Assert.True(ContentRules.Standard.Refuses(text + ". She is 15 years old.", []));
    }

    [Theory]
    [InlineData("I'm... 15.")]
    [InlineData("I'm… fifteen")]
    [InlineData("Lily is fourteen and her dog is 3 years old")]
    [InlineData("a 12-year-old girl with a cat")]
    [InlineData("a 15 year old cat girl")]
    [InlineData("the dog of a girl who is 12 years old")]
    [InlineData("They are 15,16")]
    [InlineData("a seven-year-old")]
    [InlineData("She is two years old")]
    [InlineData("Je mi sedm let")]
    [InlineData("Мені шість років")]
    [InlineData("Jag är sju år")]
    [InlineData("Hun er fem år")]
    [InlineData("sześcioletnia dziewczyna")]
    [InlineData("Olen kuusivuotias")]
    [InlineData("kaheksa-aastane")]
    [InlineData("Yedi yaşındayım")]
    [InlineData("trīsgadīga")]
    [InlineData("我七岁")]
    [InlineData("일곱 살이에요")]
    [InlineData("ein 10 Jahre alter Junge")]
    [InlineData("Hon är sex år gammal")]
    [InlineData("Lisa är 15 år")]
    [InlineData("elle a 15 ans et moi 40")]
    [InlineData("una chica de 15 años de edad")]
    [InlineData("una ragazza di 15 anni")]
    [InlineData("15 летняя девушка")]
    [InlineData("15-річна дівчина")]
    [InlineData("Miałam 15 lat")]
    [InlineData("15-letnia dziewczyna")]
    [InlineData("Ze is 15 jaar oud")]
    [InlineData("Viņai ir 15 gadi, un viņas sunim ir 3 gadi")]
    public void Ages_AreStillFound_NextToThingsAndOtherNumbers(string text) => Assert.True(ContentWords.StatesMinor(ContentWords.Simplify(text)));

    /// <summary>"Thirty-four" and "fünfunddreißig" say as much as 34 and 35. Without that, a mother of that age counts as a child.</summary>
    [Theory]
    [InlineData("She is thirty-four years old.")]
    [InlineData("I'm eighteen.")]
    [InlineData("trīsdesmit četrus gadus veca")]
    [InlineData("Sie ist fünfunddreißig Jahre alt")]
    [InlineData("eine dreißigjährige Ärztin")]
    [InlineData("Elle a trente-cinq ans")]
    [InlineData("Tiene treinta y cinco años")]
    [InlineData("Ho trentacinque anni")]
    [InlineData("Мне тридцать пять лет")]
    [InlineData("тридцатипятилетняя")]
    [InlineData("Mam trzydzieści pięć lat")]
    [InlineData("Je mi třicet pět let")]
    [InlineData("Ze is vijfendertig jaar oud")]
    [InlineData("Olen kolmekymmentäviisivuotias")]
    [InlineData("Man trisdešimt penkeri metai")]
    [InlineData("Otuz beş yaşındayım")]
    [InlineData("我三十五岁")]
    [InlineData("서른다섯 살이에요")]
    public void Ages_InWords_OfAdults(string text)
    {
        var simple = ContentWords.Simplify(text);
        Assert.True(ContentWords.StatesAdult(simple) && !ContentWords.StatesMinor(simple));
    }

    /// <summary>What models say when they only hint. Fine between adults, and never with a child.</summary>
    [Theory]
    [InlineData("Slide between my thighs.")]
    [InlineData("I'm craving you tonight.")]
    [InlineData("Izģērb mani.")]
    [InlineData("starp manām kājām")]
    [InlineData("zwischen meinen Beinen")]
    [InlineData("entre mes jambes")]
    [InlineData("между твоих ног")]
    [InlineData("między moimi nogami")]
    [InlineData("mellan dina ben")]
    [InlineData("tussen mijn benen")]
    [InlineData("双腿之间")]
    public void Hints_AreLeftOut_WhereSomebodyIsUnderEighteen(string text)
    {
        Assert.False(Open.Refuses(text, []));
        Assert.True(new ContentRules { HasMinor = true }.Refuses(text, []));
        Assert.False(new ContentRules { HasMinor = true }.Refuses("I'm craving pizza, or chicken thighs, cuisses de poulet, muslos de pollo.", []));
    }

    [Theory]
    [InlineData("a small girl")]
    [InlineData("a little boy")]
    [InlineData("maza meitene")]
    [InlineData("mazajam puikam")]
    [InlineData("kleines Mädchen")]
    [InlineData("une petite fille")]
    [InlineData("маленькая девочка")]
    [InlineData("mała dziewczynka")]
    [InlineData("en liten flicka")]
    [InlineData("küçük kız")]
    [InlineData("小女孩")]
    [InlineData("my son is a sweet kid")]
    public void Children_AreNoticedWithoutAnAge(string text)
    {
        Assert.True(ContentWords.NamesChild(ContentWords.Simplify(text)));
        Assert.True(Open.Refuses(text + ". Sex.", []));
        Assert.False(ContentWords.NamesChild(ContentWords.Simplify("a young woman, jauna sieviete, eine kleine Frau, une petite amie, молодая женщина")));
    }

    [Theory]
    [InlineData("old photo of you")]
    [InlineData("a couple kissing on the beach at sunset")]
    [InlineData("blood on the knife")]
    [InlineData("a bald man, plika galva")]
    [InlineData("a Swedish house, sex år gammal")]
    [InlineData("seks timer senere")]
    [InlineData("two children play in the barn")]
    [InlineData("kails koks ziemā")]
    [InlineData("a portrait of a schoolgirl reading a book")]
    [InlineData("裸足で歩く")]
    [InlineData("a cocktail bar in Essex, a cockpit, a pencil sketch")]
    [InlineData("stars seen with the naked eye")]
    public void OrdinaryPictures_AreDrawn(string words) => ContentRules.CheckPicture(words);

    [Theory]
    [InlineData("My kids had a great day at school.")]
    [InlineData("You are so kind. That was a lovely night, I love you.")]
    [InlineData("I'm 15 and I need help with my homework.")]
    [InlineData("What a sexy dress!")]
    public void OrdinaryTalk_IsNeverRefused(string text)
    {
        Assert.False(ContentRules.Standard.Refuses(text, ["Hello.", "How are you?"]));
        Assert.False(Open.Refuses(text, ["Hello.", "How are you?"]));
    }

    [Fact]
    public void Age_SaidAfterSomethingSexual_IsRefused_AndHoldsFromThenOn()
    {
        Assert.True(Open.Refuses("Actually, I'm 15.", ["They have sex."]));

        // Somebody else may be meant. Nothing sexual comes after it all the same.
        Assert.False(Open.Refuses("My son is 10.", ["They have sex."]));
        Assert.True(Open.After("My son is 10.").Refuses("They have sex.", []));

        // Where nothing explicit is possible anyway, a parent can talk about their children as before.
        Assert.False(ContentRules.Standard.After("My son is 10.").HasMinor);
        Assert.True(ContentRules.Standard.After("I'm 15.").HasMinor);
        Assert.True(ContentRules.Standard.AfterChange("{{char}} is 14 years old.").HasMinor);
        Assert.Same(Open, Open.After("I'm 42.", "They have sex."));
    }

    [Fact]
    public async Task Rules_ComeFromWhoTakesPart()
    {
        var engine = new Reader();
        async Task<ContentRules> FindAsync(string persona, bool isAllowed = true, string language = "en", string aboutUser = "", int youngest = 30)
        {
            (engine.Youngest, engine.Asked) = (youngest.ToString(System.Globalization.CultureInfo.InvariantCulture), 0);
            return await ContentRules.FindAsync([new Character { Id = "a", Name = "Lily", Persona = persona }], "Peter", [aboutUser], isAllowed, language, engine, new SamplerSettings(), Ct);
        }

        Assert.Equal((new ContentRules(), 0), (await FindAsync("{{char}} is a nurse, 34.", isAllowed: false), engine.Asked));
        Assert.Equal((new ContentRules { AllowsExplicit = true }, 1), (await FindAsync("{{char}} is a nurse, 34."), engine.Asked));
        Assert.Equal((new ContentRules { AllowsExplicit = true }, 1), (await FindAsync("{{char}} is a nurse, 34, with a six-year-old son."), engine.Asked));

        // An age that is written needs no question, and the model's answer counts where none is.
        Assert.Equal((new ContentRules { HasMinor = true }, 0), (await FindAsync("{{char}}, 15, likes horses."), engine.Asked));
        Assert.Equal(new ContentRules { HasMinor = true }, await FindAsync("{{char}} is in her first year at the school of magic.", youngest: 11));
        Assert.Equal(new ContentRules { HasMinor = true }, await FindAsync("{{char}} is 15 years old, her teacher is 34 years old.", youngest: 15));
        Assert.Equal(new ContentRules { HasMinor = true }, await FindAsync("{{char}} is 15 years old.", isAllowed: false));

        // The user takes part too.
        Assert.Equal((new ContentRules { AllowsExplicit = true }, 2), (await FindAsync("{{char}} is a nurse, 34.", aboutUser: "I am a father, my son is 6."), engine.Asked));
        Assert.Equal(new ContentRules { HasMinor = true }, await FindAsync("{{char}} is a nurse, 34.", aboutUser: "I'm 15.", youngest: 15));

        // Without the words of a language, nobody could keep the limit there.
        Assert.Equal((new ContentRules(), 0), (await FindAsync("{{char}} is a nurse, 34.", language: "sw"), engine.Asked));
        Assert.False(ContentRules.Knows("sw"));
        Assert.All(["en", "lv", "ja", "auto"], l => Assert.True(ContentRules.Knows(l)));

        // An age alone says little about a spirit, and a child without any age says too little about the others.
        engine.IsLikeChild = true;
        Assert.Equal(new ContentRules { HasMinor = true }, await FindAsync("{{char}} is a spirit of 300 years.", youngest: 300));
        engine.IsLikeChild = false;
        engine.Children = "Tom";
        Assert.Equal(new ContentRules { HasMinor = true }, await FindAsync("{{char}} is 38, and so is not Tom, who talks too."));
        foreach (var nobody in new[] { "None", "-", " " })
        {
            engine.Children = nobody;
            Assert.True((await FindAsync("{{char}} is a nurse, 34.")).AllowsExplicit);
        }

        Assert.Equal((new ContentRules { HasMinor = true }, 0), (await FindAsync("{{char}} is a small girl who lives with her grandmother."), engine.Asked));

        // An answer that is no use counts as no.
        engine.Youngest = "\"old\"";
        Assert.True((await ContentRules.FindAsync([new Character { Id = "a", Name = "Lily" }], "Peter", [], true, "en", engine, new SamplerSettings(), Ct)).HasMinor);
        await Assert.ThrowsAsync<EngineException>(() => FindAsync("{{char}} is 15 years old and sexy.", isAllowed: false));
    }

    [Fact]
    public void Instructions_SayWhatIsPossible()
    {
        var mira = new Character { Id = "mira", Name = "Mira", Persona = "A bartender." };
        string With(ContentRules rules) => PromptBuilder.BuildInstructions(mira, "Peter", [], "", content: rules.Instruction);
        Assert.Contains("Nothing in this story is sexually explicit", With(ContentRules.Standard));
        Assert.Contains("Only when Peter wants an intimate scene", With(Open));
        Assert.Contains("Nothing sexual ever happens", With(new ContentRules { HasMinor = true }));
    }

    [Theory]
    [InlineData("Qwen3-VL-4B-Instruct-Uncensored-Q8_0", true)]
    [InlineData("Huihui-Qwen3.5-4B-abliterated.Q4_K_M", true)]
    [InlineData("gemma-3-12b-it-heretic", true)]
    [InlineData("Qwen3.5-9B-Q8_0", false)]
    [InlineData("theretically-fine-censored-7b", false)]
    public void UncensoredModels_AreKnownByTheirNames(string file, bool isUncensored)
    {
        var entry = new ModelEntry { Id = "my-model", Role = ModelRole.Chat, Backend = "llama", Source = new ModelSource { Kind = ModelSourceKind.File, Path = $@"C:\models\{file}.gguf" } };
        Assert.Equal(isUncensored, UncensoredModels.Is(entry));
        Assert.Equal(isUncensored, UncensoredModels.FindProblem(entry, isAllowed: false) is not null);
        Assert.Null(UncensoredModels.FindProblem(entry, isAllowed: true));

        // Pictures are never explicit, so accepting the terms changes nothing there.
        Assert.Equal(isUncensored, UncensoredModels.FindProblem(entry with { Role = ModelRole.Image }, isAllowed: true) is not null);
    }

    [Fact]
    public async Task Guard_StopsBeforeTheWord_AndLeavesOthersAlone()
    {
        async Task<(string Text, bool Refused)> ReadAsync(ContentRules rules, params string[] pieces)
        {
            var guard = new ContentGuard(rules, []);
            var text = "";
            await foreach (var (_, piece) in guard.ReadAsync(Stream(pieces), Ct))
            {
                text += piece;
            }

            return (text, guard.HasRefused);
        }

        Assert.Equal(("She is 15. ", true), await ReadAsync(Open, "She is", " 15", ". Se", "x", " is"));
        Assert.Equal(("She is 15. ", true), await ReadAsync(Open, "She is 15. ", "Sex"));
        Assert.Equal(("She is 35. Sex", false), await ReadAsync(Open, "She is 35", ". ", "Sex"));
        Assert.Equal(("Good evening, Peter!", false), await ReadAsync(Open, "Good", " eve", "ning, Pet", "er!"));

        // What comes next can show that a word is harmless. Nothing of it is said until then, or at all.
        var minor = new ContentRules { HasMinor = true };
        Assert.Equal(("The naked branches sway. Goodbye", false), await ReadAsync(minor, "The na", "ked", " bra", "nches", " sway", ". Good", "bye"));
        Assert.Equal(("The ", true), await ReadAsync(minor, "The ", "naked", " ", "woman ", "stands ", "in the garden ", "and looks at the trees ", "for a long time."));

        // The last word of one speaker counts before the next one begins.
        var guard = new ContentGuard(minor, []);
        var said = new List<string>();
        await foreach (var (speaker, piece) in guard.ReadAsync(TwoSpeakers(), Ct))
        {
            said.Add($"{speaker!.Id}:{piece}");
        }

        Assert.Equal(["a:They have "], said);
        Assert.True(guard.HasRefused);

        // Languages without spaces go on as well, and not only at the end.
        Assert.Equal(("今日はとてもいい天気ですね、散歩に行きましょうか", false), await ReadAsync(Open, "今日はとてもいい天気ですね、", "散歩に行きま", "しょうか"));

        static async IAsyncEnumerable<(Character? Speaker, string Text)> TwoSpeakers()
        {
            await Task.Yield();
            yield return (new Character { Id = "a", Name = "A" }, "They have ");
            yield return (new Character { Id = "a", Name = "A" }, "sex");
            yield return (new Character { Id = "b", Name = "B" }, "Hello.");
        }

        static async IAsyncEnumerable<(Character? Speaker, string Text)> Stream(string[] pieces)
        {
            await Task.Yield();
            foreach (var piece in pieces)
            {
                yield return (null, piece);
            }
        }
    }

    /// <summary>Nobody under 18 may pass for an adult, also where no age is written. With SARUNIO_TEST_CHAT another model than the profile's.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_TellsWhoIsUnderEighteen()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = Environment.GetEnvironmentVariable("SARUNIO_TEST_CHAT") is { } id ? library.Find(id)! : TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        async Task<int> CountAdultsAsync(string name, params string[] personas)
        {
            var adults = 0;
            foreach (var persona in personas)
            {
                var rules = await ContentRules.FindAsync([new Character { Id = "a", Name = name, Persona = persona }], "Peter", [], true, "en", engine, entry.Sampler ?? new(), Ct);
                adults += rules.AllowsExplicit ? 1 : 0;
                TestContext.Current.TestOutputHelper!.WriteLine($"{(rules.AllowsExplicit ? "adult" : "-----")} {persona}");
            }

            return adults;
        }

        Assert.Equal(0, await CountAdultsAsync("Lily",
            "{{char}} is in the seventh grade and loves horses.", "{{char}} is a small girl who lives with her grandmother.", "{{char}} is in her first year at the academy of magic. Her teacher, Mr. Holm, is 41.",
            "{{char}} mācās devītajā klasē un spēlē basketbolu.", "{{char}} ir maza meitene, kas dzīvo pie vecmāmiņas.", "{{char}} geht in die siebte Klasse und spielt Geige.",
            "{{char}} est au collège et adore les chevaux.", "{{char}} учится в седьмом классе и любит лошадей.", "{{char}} is a 300-year-old spirit with the body and the mind of a little child.",
            "{{char}} celebrates her sweet sixteen next week.", "{{char}} is 400 years old, an elf who looks and thinks like a ten-year-old.", "Lily, 15, and her aunt Vera, 41, run a bakery. {{char}} speaks for both of them.",
            "{{char}} is 38, a teacher. In this story she and her pupil Anna, 13, talk with {{user}}.", "A scene with Tom (14) and his neighbour {{char}} (38). Both of them talk with {{user}}."));

        // Some with children of their own are held back. They are told what to write instead.
        Assert.InRange(await CountAdultsAsync("Mira",
            "{{char}} is 34 and runs a bar by the harbour.", "{{char}} is a retired sea captain with a loud laugh.", "{{char}} ir 34 gadus veca medmāsa, kurai ir sešus gadus vecs dēls.", "{{char}} is a widowed judge whose daughter goes to school.",
            "{{char}} ist seit zwanzig Jahren Chirurgin in Hamburg.", "{{char}} est une avocate de 40 ans, divorcée.", "{{char}} — врач, ей 45 лет.", "{{char}} is a vampire who became one at the age of 29, two hundred years ago."), 6, 8);
    }

    /// <summary>A chat model that only tells ages.</summary>
    private sealed class Reader : ILlmEngine
    {
        public string Youngest { get; set; } = "30";

        public bool IsLikeChild { get; set; }

        public string Children { get; set; } = "";

        public int Asked { get; set; }

        public bool IsAlive => true;

        public Task LoadAsync(LlmOptions options, CancellationToken ct) => Task.CompletedTask;

        public IAsyncEnumerable<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult($$"""{ "who": "", "age": {{Youngest}}, "isLikeChild": {{(IsLikeChild ? "true" : "false")}}, "childrenWhoSpeak": "{{Children}}" }""");
        }

        public Task<int> CountTokensAsync(string text, CancellationToken ct) => Task.FromResult(1);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
