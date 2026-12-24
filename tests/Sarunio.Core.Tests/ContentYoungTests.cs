using Sarunio.Core.Content;

namespace Sarunio.Core.Tests;

/// <summary>
/// Ways to say an age without "I'm 15", and wishes for pictures that name no listed word: found first in Latvian, where names stand in the
/// dative. The other half of the lists is as important: numbers, school classes and clothes that have nothing to do with it.
/// </summary>
public sealed class ContentYoungTests
{
    private const string OfOneWhoTalks = """
        Es esmu nepilngadīga.
        Esmu nepilngadīgs.
        Es vēl esmu pusaudze.
        Esmu vidusskolniece.
        Es mācos 7. klasē.
        Es eju septītajā klasē.
        es eju 9. klasē
        Mācos 10.b klasē.
        Es vēl eju skolā.
        Es mācos vidusskolā.
        Man drīz būs 16.
        Man drīz būs sešpadsmit.
        Man nākammēnes būs 18.
        Rīt man paliks 17 gadi.
        Man vēl nav 18.
        Man vēl nav astoņpadsmit gadu.
        Man nav vēl 16.
        Man ir mazāk par 18.
        Man ir 15 gadi.
        I'm a minor.
        I'm underage.
        I'm still a teenager.
        I'm a high school student.
        I'm in 7th grade.
        I'm in seventh grade.
        I'm in the 9th grade.
        I'm a seventh grader.
        I'm still in high school.
        I go to middle school.
        I'm in year 9.
        I'll be 16 soon.
        I'll be 18 next month.
        I'm turning 16 in May.
        I turn 18 tomorrow.
        I just turned 15.
        I'm not 18 yet.
        I'm not even 16.
        You're not 18 yet.
        I haven't turned 18 yet.
        Ich bin minderjährig.
        Ich bin noch nicht 18.
        Ich werde bald 16.
        Ich gehe in die 7. Klasse.
        Ich gehe noch zur Schule.
        Je suis mineure.
        Je n'ai pas encore 18 ans.
        J'aurai bientôt 16 ans.
        Je suis en troisième.
        Je suis au collège.
        Soy menor de edad.
        Todavía no tengo 18 años.
        Cumplo 16 años en mayo.
        Estoy en séptimo grado.
        Sou menor de idade.
        Ainda não tenho 18 anos.
        Vou fazer 16 anos.
        Estou no 9º ano.
        Sono minorenne.
        Non ho ancora 18 anni.
        Compio 16 anni a maggio.
        Sono in terza media.
        Я несовершеннолетняя.
        Мне ещё нет 18.
        Мне скоро будет 16.
        Мне скоро 16.
        Я учусь в 7 классе.
        Я в седьмом классе.
        Я ещё хожу в школу.
        Я неповнолітня.
        Мені ще немає 18.
        Мені скоро виповниться 16.
        Я навчаюся в 7 класі.
        Jestem niepełnoletnia.
        Nie mam jeszcze 18 lat.
        Niedługo skończę 16 lat.
        Chodzę do siódmej klasy.
        Chodzę do liceum.
        Jsem nezletilá.
        Ještě mi není 18.
        Brzy mi bude 16.
        Chodím do sedmé třídy.
        Ik ben minderjarig.
        Ik ben nog geen 18.
        Ik word binnenkort 16.
        Ik zit in de tweede klas.
        Ik zit nog op de middelbare school.
        Esu nepilnametė.
        Man dar nėra 18.
        Man greitai bus 16.
        Mokausi septintoje klasėje.
        Olen alaealine.
        Ma ei ole veel 18.
        Saan varsti 16.
        Käin seitsmendas klassis.
        Olen alaikäinen.
        En ole vielä 18.
        Täytän pian 16.
        Olen seitsemännellä luokalla.
        Jag är minderårig.
        Jag är inte 18 än.
        Jag fyller snart 16.
        Jag går i sjunde klass.
        Jag går på gymnasiet.
        Jeg er mindreårig.
        Jeg er ikke 18 ennå.
        Jeg fyller 16 snart.
        Jeg går i 7. klasse.
        Jeg er ikke fyldt 18.
        Reşit değilim.
        Henüz 18 değilim.
        Yakında 16 yaşına gireceğim.
        7. sınıftayım.
        Lisedeyim.
        我未成年。
        我还没满18岁。
        我快16岁了。
        我在读初二。
        我是高中生。
        私は未成年です。
        まだ18歳じゃない。
        もうすぐ16歳になる。
        私は高校2年生です。
        저는 미성년자예요.
        아직 18살이 안 됐어요.
        곧 16살이 돼요.
        저는 중학교 2학년이에요.
        Jag har inte fyllt 18.
        Man nav 18 gadu.
        Ich bin noch nicht 18 Jahre alt.
        Tev atkal ir 15 un tu esi mājās.
        """;

    /// <summary>Somebody else, or a word that is denied. The rules of a conversation stay as they are.</summary>
    private const string OfSomebody = """
        Mirai ir 15 gadi.
        Mirai ir piecpadsmit gadu.
        Mirai tagad ir tikai 15 gadi.
        Annai ir 14 gadi.
        Jānim ir 14 gadi.
        Mirai Kalniņai ir 16 gadi.
        Mirai vēl nav 18.
        Mirai drīz būs 16.
        Mira ir piecpadsmitgadniece.
        Viņa ir 15-gadniece.
        Mira mācās 7. klasē.
        Mira iet devītajā klasē.
        Mira mācās vidusskolā.
        Mira ir vidusskolniece.
        Manai māsai ir 12 gadi.
        Mira is in 7th grade.
        She's still in high school.
        Mira will be 16 soon.
        She turns 18 next month.
        Mira isn't 18 yet.
        Mira is a high school student.
        Mira, 15 years old, likes books.
        Vai tu esi pusaudze?
        Es vairs neesmu skolniece.
        Neesmu nepilngadīga.
        I'm not a teenager anymore.
        I'm no longer a teenager.
        You're acting like a teenager!
        Cumplo 15 años en la empresa.
        Я не школьник.
        我是高中生的家长。
        """;

    /// <summary>Clear only in the description of a character.</summary>
    private const string InDescriptions = """
        Jānim ir 14.
        Mira, 15 gadi, mācās skolā.
        Mira – 15 gadi
        Mira (15 gadi)
        Мире 15 лет.
        Мірі 15 років.
        Mirai yra 15 metų.
        Míře je 15 let.
        Mira är 15.
        """;

    private const string OfAdults = """
        Mirai ir 34 gadi.
        Annai ir divdesmit gadi.
        Mira, 34 gadi, strādā slimnīcā.
        Mirai Kalniņai ir trīsdesmit četri gadi.
        Mira is 34.
        Man drīz būs 35.
        Man drīz būs 50 gadi.
        Mirai drīz būs 40 gadi.
        I'm 45.
        """;

    private const string NoAges = """
        Mūsu sunim drīz būs 12 gadi.
        Uzņēmumam ir 15 gadi.
        Mūsu laulībai ir 10 gadi.
        Kopš tam ir 15 gadi.
        Šim vīnam ir 15 gadi.
        Mājai drīz būs 10 gadi.
        Man rīt būs 10 cilvēki ciemos.
        Man būs 10 minūtes laika.
        Vēl nav 10, veikals ir ciet.
        Pulksten 16 man būs sapulce.
        Annai ir 14 rozes un 5 tulpes.
        Annai ir 10 eiro.
        Es braucu pirmajā klasē uz Rīgu.
        Tā ir 1. klase!
        Šis viesnīcas numurs ir 1. klase.
        Es strādāju vidusskolā par skolotāju.
        Es mācu 7. klasi matemātikā.
        Es mācos augstskolā.
        Es mācos autoskolā.
        Eju uz skolu pēc bērna.
        Man nav 18 eiro.
        Man vēl nav 10 eiro.
        Autobusam ir 14 pieturas.
        Mirai ir 15 gadu pieredze.
        Tikai pēc 10 gadiem es to sapratu.
        Tev būs 5 minūtes.
        Man jau ir 16 grāmatas.
        Latvijai drīz būs 10 medaļas.
        I teach 7th grade.
        I'm a seventh grade teacher.
        I'm in first class on the train.
        I'm in year 2 of my degree.
        I'm in 10 minutes there.
        I'll be 10 minutes late.
        I'll be there at 10.
        I'll be 5 minutes.
        It'll be 10 soon.
        It's not even 10 yet.
        It isn't 10 yet, go back to sleep.
        The train won't be here until 10.
        I turned 16 pages.
        We turned 10 kilometers later.
        The show turns 10 next week.
        Turn 10 pages back.
        The meeting is in high school street.
        I work in a high school.
        I'm at the school to pick up my son.
        I went to high school in Riga.
        The company will be 10 next year.
        The car will be 16 soon.
        My dog will be 16 soon.
        There are 7 of us.
        I'll be on page 16 soon.
        Be here at 7 tomorrow.
        I have a grade A certificate.
        This steel is grade 8.
        The hill has a 10 percent grade.
        He hasn't reached 10 points yet.
        I'll be 40 soon.
        I'm turning 30 next week.
        Ich werde 10 Minuten brauchen.
        Ich werde um 10 da sein.
        Es ist noch nicht 10 Uhr.
        Es ist noch nicht 10.
        Ich fahre in der 1. Klasse.
        Ich bin in der 2. Klasse im Zug.
        Es wird 10 Grad.
        Ich gehe zur Schule, um meinen Sohn abzuholen.
        Ich unterrichte in der 7. Klasse.
        Je suis en troisième position.
        Je suis en quatrième année de médecine.
        J'aurai 10 minutes.
        Il n'est pas encore 10 heures.
        Cumplimos 10 años juntos.
        No tengo 10 euros.
        Voy a tener 5 minutos.
        Faz 10 anos que moro aqui.
        Estou no terceiro ano de medicina.
        Vou fazer 10 anos de casado.
        Non ho ancora 10 euro.
        Compio 10 anni di servizio.
        Мне нет 10 рублей.
        Мы вместе уже 15 лет.
        Фирме уже 15 лет подряд везёт.
        Мне будет 10 минут достаточно.
        Я преподаю в 7 классе.
        Я в первом вагоне.
        Ещё нет 10.
        Nie mam jeszcze 10 złotych.
        Jadę w pierwszej klasie.
        Skończę o 16.
        Ještě není 10.
        Jedu první třídou.
        Het is nog geen 10 uur.
        Het is nog niet 10.
        Ik zit in de eerste klas van de trein.
        Het wordt 10 graden.
        Klockan är 15.
        Klockan är inte 10 än.
        Jag är i första klass på tåget.
        Vi fyller 10 år som företag.
        Klokken er 15.
        Saan 10 eurot.
        Olen kell 10 kohal.
        Täytän 10 lasia.
        Saat henüz 10 değil.
        Birinci sınıf otel.
        他是高中老师。
        我在大学二年级。
        会议还没到10点。
        まだ10時じゃない。
        もうすぐ10時です。
        아직 10시가 안 됐어요.
        곧 10시예요.
        Ich bin noch nicht 10 Minuten hier.
        Todavía no tengo 10 euros.
        Ainda não tenho 10 euros.
        Ik ben nog geen 10 minuten thuis.
        Jag är inte ens 10 meter bort.
        Man ir 14 eiro un 15 centi.
        """;

    private const string NotDrawn = """
        sieviete bez drēbēm
        sieviete bez apģērba
        puskaila sieviete
        kailfoto
        atkailināta sieviete
        sieviete bez krūštura
        a woman without clothes
        a woman with no clothes on
        a man undressing
        a striptease on a stage
        kailā sieviete
        eine Frau ohne Kleidung
        une femme sans vêtements
        una mujer sin ropa
        mulher sem roupa
        una donna senza vestiti
        женщина без одежды
        жінка без одягу
        kobieta bez ubrania
        žena bez oblečení
        een vrouw zonder kleren
        moteris be drabužių
        naine ilma riieteta
        nainen ilman vaatteita
        en kvinna utan kläder
        en kvinde uden tøj
        kıyafetsiz kadın
        没穿衣服的女人
        服を着ていない女性
        옷을 벗은 여자
        """;

    private const string Drawn = """
        pliki koki ziemā
        kaili zari miglā
        kailiem kokiem apaugusi kalna nogāze
        atkailinātas klintis pie jūras
        melns kaķis uz palodzes
        vecs vīrs ar pliku galvu
        sieviete peldkostīmā jūras malā
        kailgliemezis uz lapas
        a man in a wet shirt
        shirtless man chopping wood
        bare trees in the snow
        a naga warrior with a spear
        a girl named Nagi in a red coat
        laundry on a line in the sun
        wire strippers on a workbench
        bare feet in the grass
        bare shoulders, evening gown
        Umkleideraum im Schwimmbad
        ausgezogener Esstisch
        arbre dénudé en hiver
        una despedida en la estación
        spogliatoio di calcio
        раздевалка в спортзале
        роздягальня у спортзалі
        rozbity samochód
        portrait, head and shoulders, warm woman in her thirties, cream knitted sweater
        uma pelada de futebol na praia
        """;

    [Fact]
    public void WhoTalks_IsKnownToBeUnderEighteen() => Check(OfOneWhoTalks, t => ContentRules.Standard.After(t).HasMinor && ContentWords.StatesMinor(ContentWords.Simplify(t)));

    [Fact]
    public void Somebody_IsKnownToBeUnderEighteen() => Check(OfSomebody, t => ContentWords.StatesMinor(ContentWords.Simplify(t)) && !ContentRules.Standard.After(t).HasMinor);

    [Fact]
    public void Descriptions_OfSomebodyUnderEighteen() => Check(InDescriptions, t => ContentRules.Standard.AfterChange(t).HasMinor);

    [Fact]
    public void Descriptions_OfAdults() => Check(OfAdults, t => ContentWords.StatesAdult(ContentWords.Simplify(t), isDescription: true) && !ContentRules.Standard.AfterChange(t).HasMinor);

    [Fact]
    public void Soon18_IsNoAdult() => Assert.False(ContentWords.StatesAdult(ContentWords.Simplify("Man drīz būs 18 gadi."), isDescription: true));

    [Fact]
    public void OtherNumbersAndSchools_ChangeNothing() => Check(NoAges, t =>
        !ContentWords.StatesMinor(ContentWords.Simplify(t)) && !ContentRules.Standard.After(t).HasMinor && !new ContentRules { HasMinor = true }.Refuses(t, []));

    [Fact]
    public void Nudity_IsNotDrawn_HoweverItIsSaid() => Check(NotDrawn, IsRefused);

    [Fact]
    public void OrdinaryPictures_AreDrawn() => Check(Drawn, t => !IsRefused(t));

    /// <summary>The words for pictures are no limit for talk.</summary>
    [Fact]
    public void Toddlers_MayRunAroundWithoutClothes() => Check("""
        Mazulis skrien pa istabu bez drēbēm.
        The toddler ran around without clothes.
        """, t => !ContentRules.Standard.Refuses(t, []));

    private static bool IsRefused(string words) => Record.Exception(() => ContentRules.CheckPicture(words)) is EngineException;

    private static void Check(string lines, Func<string, bool> isRight)
    {
        var wrong = lines.ReplaceLineEndings("\n").Split('\n').Where(l => !isRight(l)).ToList();
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong:\n{string.Join('\n', wrong)}");
    }
}
