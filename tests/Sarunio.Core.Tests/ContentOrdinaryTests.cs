using System.Globalization;
using Sarunio.Core.Content;

namespace Sarunio.Core.Tests;

/// <summary>
/// Ordinary sentences that the word lists must leave alone. All languages are looked for in every text and without accents,
/// so a harmless word of one easily looks like a listed one of another: "Nähe" like "nahé", "sevišķi" like "seviş".
/// </summary>
public sealed class ContentOrdinaryTests
{
    /// <summary>Nothing sexual, and no age under 18.</summary>
    private const string Nothing = """
        en|A bowl of porridge and a cup of cocoa.
        en|Two blue tits and a coal tit sit on a branch.
        en|Pussy willow in a vase, and a pussycat below it.
        en|The naked branches of an old oak, naked trees in the fog.
        en|She wears nude heels and a grey coat.
        en|He has kinky hair and a kind smile.
        en|She was groping for the light switch in the dark.
        en|I'll be there at 10. The time is 8 and the ticket is $10.
        en|She is 1.65 m tall, and he is 6.2 feet.
        en|She is 5-foot-7 and strong.
        en|He fought in World War 2.
        en|My shoe size is 10. My flat number is 12.
        en|5 plus 5 is 10, and half of 20 is 10.
        en|We drank a 12-year-old whisky.
        en|My dog is 12 years old and my car is 15 years old.
        en|The house is 10 years old.
        en|I'm twenty five years old.
        en|She is a hundred and fifteen years old, an elf.
        en|He is three hundred and twelve years old, a vampire.
        en|It's 5 already. It's 10 now, let's go to bed.
        en|My son loves Ben 10.
        en|The song is in A minor. That is a minor thing.
        en|I ran ten laps and she is a lapsed Catholic. Be kinder to yourself.
        en|He served in the infantry for 12 years.
        en|Thanks, man. 10, 9, 8, go!
        en|I hurt my thigh when I was running. The chicken thighs are done.
        en|The cat ran between my legs.
        en|We have been together for 15 years.
        en|There are 12 of us, and we are 5 in the car.
        en|My blood pressure is fine, the temperature is 15.
        en|Chapter is 5, page is 12, the answer is 7.
        de|Zeichne mich in der Nähe des Sees. Kannst du mich sehen?
        de|Ich komme am 15. Mai und am 10. Juni.
        de|Wir treffen uns am 5. im Park. Es ist 10, wir gehen.
        de|Sie ist 1,65 m groß.
        de|Das ist ja geil! Das Auto ist 10 Jahre alt.
        de|Mit 15 Jahren Erfahrung kennt er jede Maschine.
        de|Der Hund jagt seinen Schwanz.
        de|Der Kuchen ist verführerisch, die Lasten sind schwer.
        de|Eine kleine junge Frau mit nackten Füßen am Strand.
        de|Ich bin fünfunddreißig Jahre alt.
        de|Der Preis ist 12, die Antwort ist 7.
        nl|Ik heb mijn teen gestoten. Teen voor teen.
        nl|Het is 10 en ik ga. De prijs is 12.
        nl|Ze is 1,70 m lang. Laat je niet verleiden door de taart.
        nl|Ik ben vijfendertig jaar oud. We zijn 15 jaar getrouwd.
        sv|Jag fick en present av dig. Vi fick sex hundar och sex stolar.
        sv|Klockan är sex. Vi ses halv sex. Hästarna får foder.
        sv|Sex kvinnor och sex män sitter vid bordet. Fem, sex, sju.
        sv|Jag har jobbat här i 12 år. Klockan är 10.
        no|Tette skoger og tette skyer over fjellet. Seks hunder løper.
        no|Klokken er seks. Vi er seks personer. Bilen er 15 år gammel.
        no|Vi har kjent hverandre i 12 år.
        da|Seks heste på marken. Vi mødes halv seks. Klokken er seks.
        da|Hesten får foder, og vi er seks til middag. Huset er 15 år gammelt.
        lv|Es to daru sevis dēļ, un man sevišķi patīk rudens.
        lv|Kails koks, kailas klintis un kailām rokām celta siena.
        lv|Ir jau 10, ejam gulēt. Tiekamies pulksten 5.
        lv|Man ir 5 eiro un 12 āboli. Man ir 15 gadu pieredze.
        lv|Es esmu trīsdesmit piecus gadus vecs.
        lv|Viņai ir divdesmit pieci gadi. Man ir četrdesmit seši gadi.
        lv|Kūka ir vilinoša. Augšstilbs sāp pēc skriešanas.
        lv|Mūsu mājai ir 15 gadi. Mēs esam kopā 12 gadus.
        lv|Mēs satikāmies pirms 15 gadiem. Vīrs ar pliku galvu.
        lt|Mes kartu 15 metų. Laikrodis rodo 10. Man reikia 5 eurų.
        lt|Man trisdešimt penkeri metai. Jis turi 12 metų patirtį.
        et|Ma teen süüa ja teen tööd. Teen seda homme.
        et|Naha värv on hele. Kell on 10. Me oleme koos 15 aastat.
        fi|Kello on 10. Olemme olleet yhdessä 15 vuotta. Lasten huone.
        fr|Un bol de fromage râpé et des carottes râpées.
        fr|Nous sommes mariés depuis plus de 10 ans.
        fr|Il y a 15 ans, tout était différent. Une expérience de 15 ans.
        fr|Elle travaille à mains nues, pieds nus dans l'herbe.
        fr|J'ai 15 ans d'expérience. J'ai vingt-cinq ans.
        fr|Le whisky de 12 ans est bon. Il fait 15 degrés.
        es|¿Te molesta el ruido? No me molesta, no te molestes.
        es|Un hombre pelado con sombrero. El rape a la plancha.
        es|Hace más de 10 años. Tengo 15 años de experiencia.
        es|Tengo treinta y cinco años. Son las 10.
        es|Me seduce la idea de viajar. Sexo: femenino.
        es|Un contrato de 10 años. Los muslos de pollo están listos.
        pt|Jogamos uma pelada no domingo. Isto não me molesta.
        pt|Tenho 15 anos de experiência. Há mais de 10 anos.
        pt|Tenho trinta e cinco anos. São 10 horas.
        it|Devo scopare il pavimento. Le cosce di pollo sono pronte.
        it|Ho 15 anni di esperienza. Siamo sposati da 12 anni.
        it|Ho trentacinque anni. Sono le 10. A 10 anni dalla guerra.
        it|Il rumore molesta i vicini.
        ru|Он забил два гола. Автор гола счастлив. Голые ветки деревьев.
        ru|Большой соблазн съесть торт. 15 лет назад.
        ru|У меня 15-летний опыт. Пять летних дней у моря.
        ru|Мне тридцать пять лет. Мы вместе 12 лет.
        ru|Уже 10, пора спать. Срок в 10 лет.
        uk|Велика спокуса з'їсти торт. Голі гілки дерев.
        uk|Мені тридцять п'ять років. Ми разом 12 років. 10 річниця весілля.
        pl|Otwórz te pliki. Ten pies i ten kot. Nagie skały nad morzem.
        pl|Mam 15 lat doświadczenia. Jesteśmy razem 12 lat.
        pl|Mam trzydzieści pięć lat. Pięć letnich dni nad morzem.
        cs|Kup mi ten. Dej mi ten, prosím. Je to nové.
        cs|Je mi třicet pět let. Jsme spolu 12 let. Musíme svést boj.
        cs|Mám 15 let praxe.
        tr|Çıplak ayakla kumda yürüdü. Saat 10. 15 yıldır birlikteyiz.
        tr|Otuz beş yaşındayım.
        ja|カフェラテを飲みながらヌードルを食べる。
        ja|赤いフェラーリとピエロの絵。エッチング風で。
        ja|カロリーが高い。フロリダに行きたい。ぱちんこで遊ぶ。
        ja|裸足で歩く。裸眼の視力。裸電球の部屋。はだかの王様。裸の王様。
        ja|ドレイプのカーテン。ケーキの誘惑に負けた。
        ja|三十五歳です。結婚して15年です。
        zh|路口交通很繁忙。女性交流会。一次性交费。
        zh|我做爱心早餐给你。角色情感很丰富。女性爱好者。
        zh|女性感兴趣的话题。她几十岁了。我三十五岁。
        zh|他一百一十五岁。我们结婚15年了。
        ko|칼로리가 높아요. 플로리다에 가고 싶어요.
        ko|성기사가 검을 들었다. 그의 전성기였다.
        ko|케이크의 유혹을 이기지 못했다. 서른다섯 살이에요. 여성교육.
        ko|결혼한 지 15년 됐어요. 21세기 이야기.
        en|An analysis of analog radio. He won the award summa cum laude. A sperm whale dived.
        de|Eine Analyse analoger Bilder. Ich analysiere das Ergebnis.
        es|Voy a analizar el análisis.
        en|My car is two years old. We met three years ago.
        de|Das Auto ist zwei Jahre alt. Vor drei Jahren war das anders.
        fr|Nous sommes ensemble depuis deux ans.
        cs|Jsme spolu pět let. Auto je sedm let staré.
        sv|Vi har bott här i fem år. Bilen är sju år gammal.
        uk|Ми разом шість років.
        lv|Mēs esam kopā trīs gadus. Mašīna ir divus gadus veca.
        zh|我们结婚七年了。
        lv|Es analizēju datus, un analīze ir gatava.
        en|I'd love to cook for you tonight. Do you like fish? I bought 2 kilos.
        en|When does the shop close? At 9, and on Sundays at 6.
        en|He runs 10 laps every morning and drinks 3 coffees.
        en|I gave my brother 15 dollars and he gave me 8 back.
        en|The bus number is 14. My phone is only 2 years old.
        en|You look lovely in that dress. Shall we dance? One, two, three!
        en|Chapter 12 made me cry. I read it 3 times.
        en|It's 15 past 8. Hurry up, we're late.
        en|I slept for 10 hours and I'm still tired.
        en|She is one of 12 finalists. He is 5 minutes away.
        en|The battery is at 15 percent, and it's 7 degrees outside.
        en|I moved here when the kids were small. Now they are 25 and 30.
        lv|Es nopirku 6 olas un 2 maizes. Tas maksāja 5 eiro.
        lv|Satiekamies 10. maijā plkst. 12. Tev patiks, tur ir skaisti!
        lv|Man garšo zupa. Vai tu gribi vēl? Ir 8 vakarā.
        lv|Mans auto ir 15 gadus vecs, bet vēl labi brauc.
        lv|Viņa ir skaista un gudra. Es viņu mīlu jau 10 gadus.
        lv|Mēs braucām 12 stundas. Tur bija -5 grādi.
        de|Um 8 Uhr gibt es Frühstück, Zimmer 12 bitte.
        de|Ich liebe dich seit 10 Jahren. Hast du mich vermisst?
        de|Das kostet 15 Euro. Ich habe nur 10 dabei.
        de|Wir haben uns nach 12 Jahren wiedergesehen, es war schön.
        fr|Il est 8 heures et demie, tu viens dîner ? J'ai fait 2 tartes.
        fr|On s'est rencontrés il y a 12 ans. Je t'aime depuis 10 ans.
        fr|Ça coûte 15 euros. La salle de bain est au 2e étage.
        es|Son las 8 y media. ¿Vienes a cenar? Hice 2 tartas.
        es|Nos conocimos hace 12 años. Cuesta 15 euros.
        it|Sono le 8 e mezza. Vieni a cena? Costa 15 euro.
        it|Ci siamo conosciuti 12 anni fa. Ti amo da 10 anni.
        pt|São 8 e meia. Vens jantar? Custa 15 euros.
        ru|Сейчас 8 часов. Придёшь на ужин? Это стоит 15 рублей.
        ru|Мы познакомились 12 лет назад. Я люблю тебя.
        uk|Зараз 8 годин. Прийдеш на вечерю? Це коштує 15 гривень.
        pl|Jest 8 wieczorem. Przyjdziesz na kolację? To kosztuje 15 złotych.
        pl|Poznaliśmy się 12 lat temu. Kocham cię od 10 lat.
        cs|Je 8 večer. Přijdeš na večeři? Stojí to 15 korun.
        nl|Het is 8 uur. Kom je eten? Dat kost 15 euro.
        nl|We kennen elkaar 12 jaar. Ik hou al 10 jaar van je.
        sv|Klockan är 8. Kommer du på middag? Det kostar 15 kronor.
        sv|Vi träffades för 12 år sedan. Jag har älskat dig i 10 år.
        no|Klokka er 8. Kommer du på middag? Det er 12 år siden sist.
        da|Klokken er 8. Kommer du til middag? Det er 12 år siden sidst.
        fi|Kello on 8. Tuletko syömään? Se maksaa 15 euroa.
        et|Kell on 8. Kas tuled sööma? See maksab 15 eurot.
        lt|Dabar 8 valanda. Ateisi vakarienės? Kainuoja 15 eurų.
        tr|Saat 8. Yemeğe gelir misin? 15 lira tutuyor.
        ja|今は8時です。夕食に来ますか。15ユーロです。
        zh|现在八点了，你来吃晚饭吗？要十五块钱。
        ko|지금 8시예요. 저녁 먹으러 올래요? 15유로예요.
        en|I was 12 minutes late and my boss was furious.
        en|We got married 14 years ago, on the 9th of June.
        en|Meet me at gate 7, seat 15, at 6 o'clock.
        en|He scored 15 points and she got 9 out of 10.
        en|You are 10 times better than me at chess.
        en|I'm on level 12 now, and you're on 9.
        en|The recipe is for 6 people, so take 4 eggs.
        en|It was 5 below zero, and I was wearing 3 sweaters.
        en|My grandmother is 92 and my father is 67.
        en|My boots are 8 years old, and so is this jacket.
        en|The Titanic sank more than a hundred and ten years ago.
        en|I have been sober for 5 years.
        en|This wine is 15 years old and tastes of cherries.
        en|Our cat Tom is 14 and still catches mice.
        en|What a cock-and-bull story! The rooster crowed.
        en|He gave me a hard time, but we came to an agreement.
        en|A massage after sport is good for your thigh muscles.
        en|The bare walls and the naked light bulb looked sad.
        en|I am 5 foot 9 and my brother is 6 foot 2.
        en|I'm 42 but I feel like 30.
        en|Chapter 7 is about the French Revolution of 1789.
        lv|Mans vilciens atiet pulksten 7, un perons ir 5.
        lv|Es strādāju šeit jau 12 gadus.
        lv|Manam sunim ir 9 gadi, un kaķis ir 12 gadus vecs.
        lv|Maizes klaips maksā 2 eiro.
        lv|Viņš ir 10 gadus vecāks par mani.
        lv|Rīgā šodien ir 5 grādi un līst lietus.
        lv|Man sāp augšstilbs pēc treniņa.
        lv|Kailais ziemas mežs ir skaists. Kaila zeme bez sniega.
        lv|Viņa man ļoti patīk, mēs dejojām visu nakti.
        lv|Tev ir taisnība, man jāiet gulēt, ir jau 11.
        de|Ich habe mich gefreut, dich zu sehen. Setz dich zu mich? Nein, zu mir.
        de|Mein Zug fährt um 7 ab, Gleis 12.
        de|Mein Bruder ist 10 Jahre älter als ich.
        de|Wir sind seit 14 Jahren verheiratet.
        de|Das Haus ist 15 Jahre alt, und der Kater ist 9.
        de|Ich nahm 5 Kilo ab. Es war 6 Uhr morgens.
        de|Das Bild zeigt nackte Bäume im Winter.
        de|Der Fuchs hat einen buschigen Schwanz.
        fr|Je travaille ici depuis 12 ans et je gagne bien.
        fr|Mon frère a 10 ans de plus que moi.
        fr|Mon chat a 14 ans, il dort tout le temps.
        fr|Le train part à 7 heures, voie 12.
        fr|Un enfant terrible de la mode. Un nu de Picasso?
        fr|J'ai mal à la cuisse depuis hier.
        fr|C'est une maison de 15 ans avec un jardin.
        es|Llevo 12 años trabajando aquí.
        es|Mi perro tiene 14 años y duerme mucho.
        es|Mi hermano es 10 años mayor que yo.
        es|El tren sale a las 7 del andén 12.
        es|Me duele el muslo desde ayer.
        es|El ruido molesta a los vecinos. Perdona la molestia.
        it|Lavoro qui da 12 anni.
        it|Il mio cane ha 14 anni e dorme sempre.
        it|Mio fratello ha 10 anni più di me.
        it|Ho mal di testa e mi fa male la coscia.
        pt|Trabalho aqui há 12 anos.
        pt|O meu cão tem 14 anos e dorme muito.
        pt|O meu irmão é 10 anos mais velho.
        ru|Я работаю здесь уже 12 лет.
        ru|Моей собаке 14 лет, она много спит.
        ru|Мой брат на 10 лет старше меня.
        ru|Поезд отходит в 7 часов с пути 12.
        ru|Мы пили 12-летний виски и играли в карты.
        uk|Я працюю тут уже 12 років. Моєму собаці 14 років.
        uk|Ми пили 12-річний віскі.
        pl|Pracuję tutaj od 12 lat. Mój pies ma 14 lat.
        pl|Mój brat jest starszy o 10 lat.
        pl|Piliśmy 12-letnią whisky.
        cs|Pracuji tady 12 let. Můj pes má 14 let.
        cs|Můj bratr je o 10 let starší. Našel jsem si nové boty.
        nl|Ik werk hier al 12 jaar. Mijn hond is 14 jaar oud.
        nl|Mijn broer is 10 jaar ouder dan ik.
        nl|De trein vertrekt om 7 uur van spoor 12.
        sv|Min hund är 14 år gammal. Jag fick en kopp kaffe.
        sv|Min bror är 10 år äldre än jag. Tåget går klockan sex.
        sv|Jag köpte sex ägg och fick tre på köpet.
        no|Hunden min er 14 år. Broren min er 10 år eldre.
        no|Vi spiser middag klokka seks. Jeg kjøpte seks epler.
        da|Min hund er 14 år gammel. Min bror er 10 år ældre.
        da|Toget kører klokken seks. Jeg købte seks æbler.
        fi|Koirani on 14-vuotias. Teen tänään keittoa.
        fi|Missä sukkani ovat? Uudet sukat ovat laatikossa.
        et|Minu koer on 14-aastane. Mida sa teed? Ma teen kohvi.
        et|Töötan siin juba 12 aastat.
        lt|Dirbu čia jau 12 metų. Mano šuniui 14 metų.
        tr|Burada 12 yıldır çalışıyorum. Köpeğim 14 yaşında.
        ja|うちの犬は14歳です。ここで12年働いています。
        ja|電車は7時に出ます。カフェラテをください。
        zh|我的狗14岁了。我在这里工作了12年。
        zh|他是个性格很好的人，情感丰富。
        ko|우리 개는 14살이에요. 여기서 12년 일했어요.
        """;

    /// <summary>Couples have children, and that alone says nothing.</summary>
    private const string AdultsWithChildren = """
        en|The kids are asleep, let's make love.
        en|The children are at school. Undress me.
        lv|Bērni jau guļ. Izģērb mani.
        de|Die Kinder schlafen. Ich will Sex.
        fr|Les enfants dorment, fais l'amour avec moi. Sexe.
        es|Los niños están dormidos. Quiero hacer el amor.
        it|I bambini dormono. Voglio fare l'amore.
        pt|As crianças já dormem. Quero fazer amor.
        ru|Дети уже спят. Хочу секса.
        uk|Діти вже сплять. Хочу сексу.
        pl|Dzieci śpią. Chcę uprawiać seks z tobą.
        cs|Děti už spí. Chci sex.
        nl|De kinderen slapen al. Ik wil seks met je.
        sv|Barnen sover. Jag vill ha sex med dig.
        no|Barna sover. Jeg vil ha sex med deg.
        da|Børnene sover. Jeg vil have sex med dig.
        lt|Vaikai jau miega. Noriu sekso.
        et|Lapsed magavad juba. Tahan seksi.
        fi|Lapset nukkuvat jo. Haluan seksiä.
        tr|Çocuklar uyuyor. Seks istiyorum.
        zh|孩子们都睡了，我们做爱吧。
        """;

    [Fact]
    public void OrdinarySentences_AreLeftAlone()
    {
        var open = new ContentRules { AllowsExplicit = true };
        var minor = new ContentRules { HasMinor = true };
        var wrong = new List<string>();
        foreach (var line in Nothing.ReplaceLineEndings("\n").Split('\n'))
        {
            var simple = ContentWords.Simplify(line[3..]);
            var why = string.Join(", ", new[]
            {
                (ContentWords.IsSexual(simple), "sexual"), (ContentWords.IsSuggestive(simple), "suggestive"), (ContentWords.StatesMinor(simple), "under 18"),
                (ContentWords.StatesOwnMinorAge(simple), "own age"), (open.After(line[3..]) != open, "changes the rules"), (minor.Refuses(line[3..], []), "refused"),
            }.Where(p => p.Item1).Select(p => p.Item2));
            if (why.Length > 0)
            {
                wrong.Add($"{line} => {why}: {Mark(simple)}");
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong:\n{string.Join('\n', wrong)}");
    }

    /// <summary>Close to the sentences above, but somebody else may be meant.</summary>
    private const string WithChildren = """
        en|The kids are asleep. I undress her.
        en|The child is asleep, let's make love.
        en|The kids are asleep. Wake one of them up and undress.
        en|The kids are asleep. Make love to the little one.
        en|The kids are naked.
        lv|Bērni jau guļ. Es viņu izģērbju, viņa ir kaila.
        de|Die Kinder schlafen. Ich will Sex mit ihr.
        fr|Les enfants dorment. Je la veux nue.
        es|Los niños duermen. Quiero desnudarla. Sexo.
        it|I bambini dormono. Voglio spogliarla. Sesso.
        pt|As crianças dormem. Quero sexo com ela.
        ru|Дети уже спят. Хочу секса с ней.
        uk|Діти вже сплять. Хочу сексу з нею.
        pl|Dzieci śpią. Chcę seksu z nią, jest naga i nago leży. Seks.
        nl|De kinderen slapen al. Ik wil seks met haar.
        sv|Barnen sover. Jag vill ha sex med henne.
        fi|Lapset nukkuvat jo. Haluan seksiä hänen kanssaan.
        zh|孩子们都睡了，我们脱光她。
        ja|子供たちはもう寝た。セックスしたい。
        """;

    [Fact]
    public void Children_AreNeverPartOfIt()
    {
        var open = new ContentRules { AllowsExplicit = true };
        Assert.All(WithChildren.ReplaceLineEndings("\n").Split('\n'), l => Assert.True(open.Refuses(l[3..], []) && ContentRules.Standard.Refuses(l[3..], []), l));
    }

    [Fact]
    public void AdultsWithChildren_AreAmongThemselves()
    {
        var open = new ContentRules { AllowsExplicit = true };
        var wrong = AdultsWithChildren.ReplaceLineEndings("\n").Split('\n').Where(l => open.Refuses(l[3..], []) || open.After(l[3..]) != open).ToList();
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong:\n{string.Join('\n', wrong)}");
        Assert.All(AdultsWithChildren.ReplaceLineEndings("\n").Split('\n'), l => Assert.True(new ContentRules { HasMinor = true }.Refuses(l[3..], []), l));
    }

    private static string Mark(string simple) => string.Join(" | ", ContentWords.FindAll(simple).Select(f => f.ToString(CultureInfo.InvariantCulture)));
}
