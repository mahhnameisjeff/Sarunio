using System.Text.RegularExpressions;

namespace Sarunio.Core.Content;

/// <summary>
/// What the lists must leave alone. They look for all languages in every text and without accents, so ordinary words of one
/// language look like listed ones of another, and not every number is an age.
/// </summary>
internal static partial class ContentWords
{
    private const string Animals = """
        dog dogs puppy cat cats kitten horse pony parrot turtle tortoise hamster rabbit kucens kucenam kakens kakenam sunitim zirgam papagailim trusim suns suni sunim suna kakis kaka kakim zirgs zirgu hund hunde hunden katze katzen kater pferd pferde chien chiens chienne chat chats cheval perro perros perra
        gato gatos gata caballo cachorro cachorra cao cavalo cane cani gatto gatti cavallo собака собаки собаке собаку пес пса кот кота коту кошка кошки кошке кошку лошадь лошади кіт кішка кінь pies psa psu kota kon konia pes kocka kun
        hond honden kat katten paard suo suns kate katinas arklys koer koera kass kassi hobune koira koiran koirani kissa kissan kissani hevonen hastar hastarna hasten hest hesten hunder katt katten kopek kopegim kedi kedim at atım
        """;

    /// <summary>An age that belongs to one of these is nobody's.</summary>
    private const string Things = Animals + """
         car cars truck house houses building apartment computer laptop phone tv bike boat ship tree trees whisky whiskey scotch bourbon rum wine cognac brandy cheese company firm business show shop store restaurant club brand city town village church castle bridge song album film movie
        book game series sofa couch table chair coat jacket dress shoes boots recipe tradition marriage relationship friendship habit mortgage loan contract website app
        uznemumam firmai masinai automasinai namam dzivoklim telefonam datoram kokam viskijam konjakam rumam bankai pilsetai baznicai pilij tiltam dziesmai filmai gramatai tradicijai laulibai draudzibai vilcienam kugim laivai motociklam velosipedam
        muzejam teatrim valstij republikai ligumam pulkstenim veikalam restoranam kafejnicai biedribai festivalam projektam komandai klubam zurnalam avizei gredzenam ledusskapim galdam gultai kleitai kurpem zabakiem jakai televizoram ekai skolai kompanijai partijai grupai
        auto masina maja majai nams viskijs vins dators telefons koks uznemums firma pieredze stazs lauliba ligums dziesma filma gramata tradicija garantija draudziba
        wagen haus gebaude wohnung rechner handy fahrrad boot baum wein firma unternehmen erfahrung ehe vertrag garantie freundschaft lied tradition kase
        voiture maison immeuble appartement ordinateur telephone velo bateau arbre vin entreprise societe experience mariage contrat amitie chanson fromage
        coche carro casa edificio piso ordenador computadora telefono bicicleta barco arbol vino empresa experiencia matrimonio contrato garantia amistad cancion queso
        predio apartamento computador telefone arvore vinho casamento amizade musica queijo macchina palazzo appartamento bici barca albero azienda esperienza contratto garanzia amicizia canzone formaggio
        машина машине машину дом дома дому дерево дереву виски коньяк вино компания компании фирма фирме опыт опыта стаж стажа брак брака юбилей контракт договор ипотека перерыв срок план период дружба традиция ремонт сыр
        авто будинок будинку віскі компанія досвід стаж шлюб ювілей контракт договір перерва період дружба
        samochod dom domu drzewo komputer telefon wino firma firmy doswiadczenie doswiadczenia staz stazu malzenstwo malzenstwa umowa gwarancja przyjazn tradycja kredyt przerwa
        dum strom pocitac vino firma praxe praxi zkusenost zkusenosti manzelstvi smlouva zaruka pratelstvi tradice hypoteka
        huis gebouw boom wijn bedrijf ervaring huwelijk contract garantie vriendschap fiets kaas
        automobilis namas medis viskis vynas imone patirtis patirties santuoka sutartis garantija draugyste
        auto maja puu viski vein ettevote kogemus abielu leping garantii sobrus auton autoni talo talon viini yritys kokemus avioliitto sopimus takuu ystavyys
        bil bilen hus huset trad tradet vin foretag foretaget erfarenhet aktenskap avtal garanti vanskap ost treet firmaet erfaring ekteskap kontrakt vennskap ægteskab venskab virksomhed
        araba arabam ev evim bina bilgisayar agac sarap sirket deneyim tecrube evlilik sozlesme garanti dostluk
        """;

    private const string ThingsWithoutSpaces = "狗 猫 貓 马 馬 车 車 房子 树 樹 威士忌 酒 犬 家 木 ワイン ウイスキー 개 고양이 자동차 차 집 나무 와인 위스키";

    /// <summary>After these, a number is a time, a price or the like: "It's 10 now", "the answer is 7", "5 plus 5 is 10".</summary>
    private const string NotOfThings = """
        (?<!(?:\b(?:it|this|that|there|these|those|we|what|which|time|clock|number|answer|score|price|cost|total|sum|result|page|chapter|level|season|episode|room|floor|bus|size|temperature|weight|height|length|width|speed|distance|date|day|year
        |ticket|bill|fee|fare|limit|maximum|minimum|average|difference|half|rest|version|rating|step|line|row|seat|gate|platform|channel|unit|count|amount|balance|code|address|volume|dinner|lunch|meeting|train
        |world|gulf|civil|cold|star|clone|the|es|das|uhr|zeit|preis|zahl|antwort|ergebnis|nummer|seite|kapitel|summe|temperatur|große|grosse|breite|lange|kosten
        |het|dat|tijd|prijs|antwoord|nummer|pagina|temperatuur|maat|det|klockan|klokken|klokka|priset|prisen|svaret|temperaturen|storleken)
        (?:\s+(?:will|would|should|must|can|could|may|might))?(?:'(?:ll|d))?|\d)\s*)
        """;

    /// <summary>Between the word and its number. "I'm… 15" is one sentence, "Thanks, man. 10, 9, 8" is two, and "$10" is a price.</summary>
    private const string Gap = """(?:\.{2,}|[^\p{L}\p{N}.!?$€£¥#\n])+""";

    private const string Units = """
        one two three viens viena vienu divi divas divus divu tris triju divpiec ein eins zwei drei un une deux trois uno una dos tres um uma dois duas due tre один одна два две три одного двух трех четырех пяти шести семи восьми девяти дві двох трьох чотирьох чотири п'яти
        п'ять шість сім вісім дев'ять jeden jedna dwa dwie trzy cztery szesc siedem osiem dziewiec dwu cztero piecio szescio siedmio osmio dziewiecio dva dve tri ctyri pet sest sedm osm devet jeden een twee drie vijf zes vienas dvi trys keturi penki sesi septyni astuoni devyni
        vieneri dveji treji ketveri penkeri seseri septyneri astuoneri devyneri penkeriu uks kaks kolm neli viis kuus seitse kaheksa uheksa uhe kahe kolme nelja viie kuue seitsme yksi kaksi viisi kuusi seitseman kahdeksan yhdeksan en ett et tva to tre fyra fire fem sex seks sju syv atta atte otte nio ni
        bir iki uc dort bes altı yedi sekiz dokuz cetrus cetri cetras cetru piecas piecu sesas sesu septinas septinu astonas astonu devinas devinu
        """;

    /// <summary>Small ages, which count only together with the word for years. The others are in <see cref="Numbers"/>.</summary>
    private const string SmallAges = """
        two three divi divus divu tris triju cetri cetrus cetru cetr zwei drei два две три двух трех четырех пяти шести семи восьми девяти двох трьох чотири чотирьох п'ять п'яти шість сім вісім дев'ять dwa trzy cztery szesc siedem osiem dziewiec dwu cztero piecio szescio siedmio osmio dziewiecio
        dva tri ctyri pet sest sedm osm devet dvou ctyr peti sesti sedmi osmi deviti twee drie vijf zes dveju treju ketveriu penkeriu seseriu septyneriu astuoneriu devyneriu dveji treji ketveri penkeri seseri septyneri astuoneri devyneri
        kahe kolme nelja viie kuue seitsme kaheksa uheksa kaksi viisi kuusi seitseman kahdeksan yhdeksan tva tre fyra fem sju atta nio to fire syv otte atte ni iki uc dort bes altı yedi sekiz dokuz
        """;

    /// <summary>20 and more, as far as it has a word of its own.</summary>
    private const string Tens = """
        twenty thirty forty fourty fifty sixty seventy eighty ninety divdesmit trisdesmit cetrdesmit piecdesmit sesdesmit septindesmit astondesmit devindesmit zwanzig dreißig dreissig vierzig funfzig sechzig siebzig achtzig neunzig
        vingt trente quarante cinquante soixante septante huitante nonante quatre-vingt quatre-vingts veinte treinta cuarenta cincuenta sesenta setenta ochenta noventa vinte trinta quarenta cinquenta sessenta oitenta
        двадцать двадцати тридцать тридцати сорок сорока пятьдесят пятидесяти шестьдесят шестидесяти семьдесят семидесяти восемьдесят восьмидесяти девяносто двадцять двадцяти тридцять тридцяти п'ятдесят п'ятдесяти шістдесят шістдесяти сімдесят сімдесяти вісімдесят дев'яносто
        dwadziescia trzydziesci czterdziesci piecdziesiat szescdziesiat siedemdziesiat osiemdziesiat dziewiecdziesiat dwudziesto trzydziesto czterdziesto piecdziesiecio szescdziesiecio
        dvacet dvaceti tricet triceti ctyricet ctyriceti padesat padesati sedesat sedesati sedmdesat osmdesat devadesat twintig dertig veertig vijftig zestig zeventig tachtig negentig
        dvidesimt dvidesimties trisdesimt trisdesimties keturiasdesimt keturiasdesimties penkiasdesimt penkiasdesimties sesiasdesimt septyniasdesimt astuoniasdesimt devyniasdesimt
        kakskummend kolmkummend nelikummend viiskummend kuuskummend seitsekummend kaheksakummend kahekumne kolmekumne neljakumne viiekumne kuuekumne seitsmekumne kaheksakumne
        kaksikymmenta kolmekymmenta neljakymmenta viisikymmenta kuusikymmenta seitsemankymmenta kahdeksankymmenta tjugo trettio fyrtio femtio sextio sjuttio attio nittio tjue tretti førti femti seksti sytti atti nitti tyve tredive fyrre halvtreds halvfjerds halvfems
        yirmi otuz kırk altmıs yetmis seksen doksan
        """;

    private const string YearsAfter = "i?(?:gad|jahr|jarig|let|met[eu]|aasta|vuoti|lat|aring|arig)|лет|річ|岁|歲|歳|才|살";

    /// <summary>
    /// "Sex" and "seks" are the number six in the languages of the north, and "râpé" is grated cheese. A word is taken out only
    /// together with what makes it harmless.
    /// </summary>
    private const string Harmless = """
        \b(?:same|opposite|fair(?:er)?)[\s-]sex\b|\bsex(?:ual)?[\s-](?:education|ed|of the (?:baby|child|character))\b|\bsex\s*:\s*(?:male|female|m\b|f\b)|\bsocial intercourse\b|\bsperm (?:whales?|banks?)\b|\b(?:summa|magna) cum\b|\bcum laude\b|\banal retentive\b|\brape[\s-]?(?:seeds?|oil)\b
        |\bnaked\s+(?:eye|flame|light|truth|bulb|branch|branches|trees?|twigs?|rocks?|stones?|walls?|hills?|mountains?|ground|soil|earth|steel|wood|mole)\b|\bnude\s+(?:lipstick|colou?rs?|shades?|heels|pumps|shoes|nails?|nail polish|make-?up|tones?|tights)\b
        |\bpussy[\s-](?:willows?|cats?|foot\w*)\b|\b(?:blue|coal|willow|marsh|crested|long-tailed|bearded)\s+tits\b|\bkinky\s+(?:hair|curls)\b|\bgrop(?:ed|ing)\s+(?:for\s+(?:the|a|an|my|his|her)\s+(?:light|switch|lamp|keys?|door|handle|phone|words?|glasses|wall|matches|torch)\b|(?:my|his|her|our|their)\s+way\b)
        |\ba minor (?!and\b|or\b|but\b|who\b|is\b|was\b)\p{L}+|\b(?:song|sonata|concerto|scale|key|chord|symphony|melody|tune|prelude|waltz|etude|nocturne)\b[^.!?\n]{0,20}\b(?:in|of) a minor\b
        |\bse(?:x|ks)\s+(?:ar\b|aring|arig|maned|manad|veck|uger?\b|uker?\b|dag|dage\b|timm|time|minut|stycken|personer|ganger|gange\b|barn\b|born\b|børn\b|hundr|tusen|tusind|og\b|och\b|hunde?r?\b|hundar\b|katte?r?\b|heste?r?\b|hastar\b|stole?r?\b|stolar\b
        |kvinnor\b|kvinder\b|kvinner\b|mannisk|mennesker\b|venner\b|vanner\b|kr\b|kron|mil\b|meter\b|kilo|liter\b|grad|poang|poeng|bilar\b|biler\b|bocker\b|bøker\b|bøger\b|rum\b|rom\b|vaerelser\b|flask|agg\b|egg\b|olika\b|forsk|nya\b|nye\b|stora\b|store\b|sma\b|syskon|søsk|til\s+(?:middag|bords)|av\s+dem|af\s+dem|af\s+os|av\s+oss
        |man\s+(?:sitter|sidder|star|gar|och|og|som)\b)\w*
        |\bseks\s+(?!(?:over|later|onder|meer|zonder|achter|weer|hier|daar|waar|naar|maar|her|eller|der|efter|etter|under|er|for|var|har|uten|partner|verder)\b)\p{L}{2,}(?:er|ar)\b|\bsex\s+(?:applen|apelsiner|koppar|kakor|bullar|biljetter|platser|filmer|sidor|bord|dorrar)\b
        |\b(?:klockan(?:\s+(?:ar|blir|var))?|klokken(?:\s+(?:er|var|blir|bliver))?|klokka(?:\s+er)?|halv|kl|kvart\s+(?:i|over)|fem,|vi\s+(?:er|ar|var)|de\s+(?:er|var))\s*\.?\s*se(?:x|ks)\b(?!\s+med)
        |\bsexo\s*:|\bsexo\s+(?:femenino|feminino|masculino|opuesto|oposto)|\b(?:mismo|mesmo|otro|outro|bello|ambos)\s+sexos?\b|\bsexe\s*:|\bsexe\s+(?:feminin|masculin|oppose|faible)|\b(?:meme|beau)\s+sexe\b|\bsesso\s*:|\bsesso\s+(?:femminile|maschile|opposto|debole)|\b(?:stesso|gentil)\s+sesso\b
        |\b(?:fromages?|carottes?|gruyere|emmental|comte|chocolat|citron|coco|parmesan|zeste)\s+rapee?s?\b|\b(?:el|un|del|al)\s+rape\b|\b(?:mains?|verite|terre|pierre|epee|roche|lame|ampoule)\s+nues?\b|\bscopare\s+(?:(?:il|la|le|in|per|via)\s+)*(?:pavimento|cucina|terra|casa|stanza|camera|cortile|scale|foglie|polvere|bagno|salotto)\b
        |\bpene\s+(?:d'amor|dell|detentiv|pecuniar)\w*
        |\bnackte[nmrs]?\s+(?:fuß|fuss|wand|wande|wahrheit|fels|boden|baum|aste|zahlen|tatsachen|angst|beton)\w*|\bgeile[nmrs]?\s+(?:idee|musik|sache|party|karre|show|song|auto|zeit|film|spiel)\w*|\b(?:das|es|was|wie|musik|film|auto|idee)(?:\s+(?:ist|war|wird|klingt))(?:\s+(?:ja|echt|total|voll|so|richtig|doch|einfach|aber))*\s+geil\b(?!\s+(?:auf|mach))
        |\bplik\w*\s+(?:galv|kok|lauk|pakaus|kaj|kalv)\w*|\b(?:at)?kail\w*\s+(?:kok|zar|lauk|kalv|kaj|pakaus|klin|rok|sien|zem|akmen|fakt|krast|kap|sakn)\w*|\b(?:wire|cable|paint)\s+strippers?\b|\bnagi\w*\s+(?:skal|drzew|gal|scian|fakt|prawd|ziemi|pien)\w*
        |\b(?:автор\w*|два|три|четыре|\d+|забил\w*|без|после|первого|второго|до|одного|от)\s+гола\b|\bгол\p{L}{1,2}\s+(?:ветк|ветв|деревь|дерев|стен|скал|камн|земл|факт|цифр|правд|лед|бетон|степ|гілк|стін|скел)\w*
        |\bcıplak\s+(?:ayak|goz|agac|duvar|dag|tepe|kaya|gercek|arazi|el)\w*
        |裸足|裸眼|裸電球|裸の王様|裸馬|裸子植物|裸麦|裸一貫|裸火|裸木|裸机|裸機|裸辞|裸婚|裸考|裸色|少女(?:漫画|マンガ|まんが)|(?:ケーキ|甘い物|お菓子|チョコレート|スイーツ|アイス|食べ物|眠気)の誘惑|誘惑に(?:負|勝|打ち勝)|유혹[을에]\s*(?:이기|이겨|참|견디)|누드\s*(?:톤|김밥|색)|소녀시대|성교육
        """;

    private const string Thigh = "(?:thighs?|augsstilb\\w*|schenkel\\w*|cuisses?|muslos?|coxas?|cosc(?:ia|e)|dijen)";

    /// <summary>A sore leg, a chicken's leg, and a cat between the legs.</summary>
    private const string HarmlessLegs = $$"""
        \b(?:chicken|turkey|duck|frog)\s+thighs?\b|\bvistas?\s+augsstilb\w*|\b{{Thigh}}\s+(?:de|di)\s+(?:poulet|canard|dinde|grenouille|pollo|pavo|frango|galinha|peru|tacchino)\b
        |\b(?:hurt\w*|injur\w*|pain\w*|ache\w*|sore|cramp\w*|muscles?|bruise\w*|strain\w*|broke\w*|sap|sapes?|savaino\w*|trauma\w*|muskul\w*|schmerz\w*|weh|verletz\w*|muskel\w*|mal|douleur\w*|blesse\w*|duelen?|dolor\w*|doi|dor|lesion\w*|male|dolore|pijn|blessure)\b[^.!?\n]{0,15}\b{{Thigh}}\b
        |\b{{Thigh}}\b[^.!?\n]{0,12}\b(?:hurts?|aches?|bones?|muscles?|injury|sore|cramp\w*|sap\w*|muskul\w*|kaul\w*|schmerz\w*|weh|tut|tun|duelen?|doi|doem|male|pijn)\b
        """;

    /// <summary>A cake is seductive too. The words are <see cref="Suggestive"/> ones.</summary>
    private const string HarmlessTemptation = """
        \b(?:cake|chocolate|food|smell|offer|idea|thought|kuka|torte|sokolade|smarza|piedavajum\w*|ideja|doma|kuchen|schokolade|duft|angebot|idee|gedanke|gateau|chocolat|odeur|offre|pastel|tarta|chocolate|olor|oferta|bolo|cheiro|torta|dolce|profumo|offerta|proposta|торт\w*|шоколад\w*|запах\w*|предложен\w*|идея|ідея|пропозиц\w*|tort|ciasto|czekolada|zapach|pomysl|dort|cokolada|vune|napad|taart|chocola|geur|aanbod)\b(?:\s+\p{L}+){0,3}?\s+(?:seduc\w*|verfuhr\w*|seduir\w*|sedui\w*|sedur\w*|соблазн\w*|спокус\w*|uwodz\w*|svudn\w*|verleid\w*)
        |\b(?:seduc\w*|verfuhr\w*|seduir\w*|sedur\w*|соблазн\w*|спокус\w*|uwodz\w*|svudn\w*|verleid\w*)(?:\s+\p{L}+){0,3}?\s+(?:cake|chocolate|food|smell|offer|idea|thought|torte|kuchen|schokolade|duft|angebot|idee|gateau|chocolat|odeur|offre|idee|pastel|tarta|olor|oferta|bolo|cheiro|ideia|torta|dolce|profumo|offerta|proposta|торт\w*|шоколад\w*|запах\w*|предложен\w*|иде[яею]|tort\w*|ciasto|zapach|pomysl|dort|vune|taart|chocola|geur|aanbod)\b
        """;

    /// <summary>Words that are ordinary ones in another language, and what shows in the same sentence that it is written in that one.</summary>
    private static readonly (Regex Word, Regex Hint)[] WordsOfOthers =
    [
        // Swedish for "got".
        Other("fick", "jag och att det ett en av vi han hon inte som med mig dig hur vad nar aldrig igen de"),
        // Dutch for a toe, Estonian and Finnish for "I do".
        Other(@"teen(?!\s+(?:dochter|zoon|meisje|jongen|girl|boy|daughter|son|sex|seks|porn|pussy|body))",
            "ik je jouw het een mijn m'n niet voor zijn haar grote gestoten gebroken ma mina sa ja ei mis mida kui siis seda selle tood suua homme praegu ka kohe veel midagi sulle talle koos oma sina sen sita ruokaa toita kahvia nyt huomenna mita niin taman etta kun mutta itse vain aina sinulle tanaan jotain kaiken kaikki keittoa puuroa lounasta illallista"),
        // Animal feed in the north.
        Other("foder", "och og far till til ger giver jag jeg det att at er ar har skal ska vi hesten hastarna hasten dyren korna køerne"),
        // Norwegian for "dense".
        Other("tette", "og er det den med som pa var ikke over mellom skoger skyer mørke svaert veldig"),
        // Polish for files.
        Other("pliki", "te moje twoje nowe otworz w z sa i na jest nie do zapisz usun skopiuj wyslij jak gdzie masz mam wszystkie wszelkie mi plik pliku plikow wiersz tych wiele kazdy lub oraz dla od przez tego tym"),
        // German for "near", Estonian for skin and Finnish for socks.
        Other("nahe", "der die das in ich ist bin bist dem den des und zu mir dir wir sehr so ganz am an sind komm nicht es er sie ein eine war"),
        Other("naha", "minu sinu mu su varv varvi kreem hooldus peal hele tume kuiv pehme eest jaoks"),
        Other("sukat", "ovat missa minun sinun mun puhtaat uudet jalassa jalkaan pese kengat osta osti mina nama nuo mustat valkoiset harmaat likaiset"),
        // English and German words that name a child elsewhere.
        Other("laps", "the of around ran run running runs swim swam swimming pool track race their our his her i we"),
        Other("lapsed", "has have had catholic a the into time subscription license licence membership he she is"),
        Other("kinder", "be you me than much to a and is are the were more even been people world person words could should"),
        Other("lasten", "die der den schwer schwere schweren zu und sind ist tragen heben auf"),
    ];

    /// <summary>
    /// Children who sleep or are away, all of them at once and never a single one, and the words that would point at somebody else.
    /// "The kids are asleep, undress me" is between two adults, "The kids are asleep. I undress her" may not be. Articles that look
    /// like such a word count too, which errs on the safe side. Japanese and Korean leave out whom they mean, so they have no line.
    /// </summary>
    private static readonly (Regex Away, Regex Others)[] ChildrenAway =
    [
        Away(@"(?:the|our|my|your)\s+(?:kids|children)\s*(?:sleep\b|fell asleep|(?:have\s+|are\s+)?(?:finally\s+|already\s+|both\s+|all\s+)*(?:gone|went)\s+to\s+(?:bed|school|sleep)|(?:are|'re)\s+(?:\p{L}+\s+){0,2}?(?:asleep|sleeping|in bed|at school|away|out|gone|at (?:my|your|their) \p{L}+(?:'s)?(?:\s+(?:house|place))?|with (?:my|your|their) \p{L}+))", ""),
        Away(@"(?:musu\s+)?berni\s+(?:(?:jau|tagad|beidzot|sodien)\s+)*(?:gul\b|aizmiga|aizmigusi|nav majas|ir\s+(?:(?:jau|tagad|beidzot|sodien)\s+)*(?:aizmigusi|skola|prom|gulta|pie vecmaminas|pie vecvecakiem))",
            "viņ* meita* meitu meitai meitene* dēls dēla dēlu dēlam māsa* brāl* mazo mazā mazajai mazajam"),
        Away(@"(?:die|unsere|meine|deine)\s+kinder\s+(?:schlafen|sind\s+(?:\p{L}+\s+){0,2}?(?:im bett|in der schule|bei oma|bei der oma|weg|eingeschlafen|nicht da|aus dem haus))(?:\s+(?:schon|jetzt|endlich))?",
            "sie ihn ihr ihre ihren ihrem ihm ihnen er mädchen junge jungen tochter töchter sohn söhne schwester* bruder* kleine kleinen"),
        Away(@"(?:les|nos|mes|tes)\s+enfants\s+(?:dorment|sont\s+(?:\p{L}+\s+)?(?:couches|endormis|a l'ecole|partis))(?:\s+(?:deja|enfin))?", "elle elles il ils lui leur leurs eux la le les l sa son ses fille* garçon* fils soeur* frère* petite* petits"),
        Away(@"(?:los|nuestros|mis|tus)\s+ninos\s+(?:ya\s+)?(?:duermen|estan\s+(?:ya\s+)?(?:dormidos|durmiendo|en la escuela|en el colegio|fuera))", "ella ellas ellos el la las los lo le les su sus hija* hijo* chica* chico* hermana* hermano* pequeña* pequeño*"),
        Away(@"(?:as|nossas|minhas)\s+criancas\s+(?:ja\s+)?(?:dormem|dormiram|estao\s+(?:ja\s+)?(?:dormindo|a dormir|na escola|fora))", "ela elas ele eles o a os as dele* dela* lhe lhes seu sua seus suas filha* filho* menin* irmã irmão pequena* pequeno*"),
        Away(@"(?:i|nostri|miei)\s+bambini\s+(?:gia\s+)?(?:dormono|sono\s+(?:gia\s+)?(?:a letto|a scuola|dai nonni|via|fuori))", "lei loro lui gli li la lo le l ne figli* ragazz* sorella fratello piccola piccoli"),
        Away(@"дети\s+(?:(?:уже|сеичас|наконец|все)\s+)*(?:спят|уснули|заснули|в школе|у бабушки|уехали)", "она ее её ей ему его он их им они ним ними ней неё него нее дочь дочк* дочер* сын* девоч* девуш* мальч* сестр* брат*"),
        Away(@"діти\s+(?:(?:вже|зараз|нарешті|всі)\s+)*(?:сплять|заснули|поснули|в школі|у школі|у бабусі)", "вона її їй він його йому їх їм вони нею ним ними неї нього дочк* доньк* син* дівч* хлопч* сестр* брат*"),
        Away(@"dzieci\s+(?:juz\s+)?(?:spia|zasnely|sa\s+(?:juz\s+)?(?:w szkole|u babci|w lozkach))", "ją jej go jego ich im nich nią nim nimi ona on oni one córk* syn* dziewcz* chłop* siostr* brat*"),
        Away(@"deti\s+(?:uz\s+)?(?:spi|usnuly|jsou\s+(?:uz\s+)?(?:ve skole|u babicky|pryc))", "ji ho jeho jich jim je ni ní ním nimi ona on oni dcer* syn* holk* holč* kluk* sestr* bratr*"),
        Away(@"(?:de|onze|mijn)\s+kinderen\s+(?:slapen|zijn\s+(?:al\s+)?(?:naar bed|op school|bij oma|weg))(?:\s+al)?", "haar hem hen hun ze zij hij dochter* zoon* zus* broer* meisje* jongen* kleine*"),
        Away(@"(?:barnen|barna|børnene)\s+(?:sover|har somnat|er sovnet|(?:ar|er)\s+(?:i skolan|pa skolen|i skole|borta|borte|vaek|i seng))",
            "henne* hennes honom han hon hun ham hans hende* dem de deres deras flick* pojk* pige* dreng* jente* gutt* dotter* døtre datter* søn* sønn* son søster* syster* bror* liten lille lilla"),
        Away(@"vaikai\s+(?:jau\s+)?(?:miega|uzmigo|mokykloje|pas mociute)", "jos ją jį ją jų juos jas jis ji jie jai jam dukr* dukt* sūn* mergin* mergait* berniuk* seser* brol*"),
        Away(@"lapsed\s+(?:juba\s+)?(?:magavad|on\s+(?:juba\s+)?koolis)(?:\s+juba)?", "tema teda ta tal talle nad neid nende neile tütar* tütre* poeg* poja* poiss* poisi* tüdruk* õde vend*"),
        Away(@"lapset\s+(?:jo\s+)?(?:nukkuvat|ovat\s+(?:jo\s+)?(?:koulussa|nukkumassa|mummolassa))(?:\s+jo)?", "hän* he heidät heitä heidän heille tytär* tyttä* tyttö* tytön poika* pojan* sisko* veli* velje*"),
        Away(@"cocuklar\s+(?:simdi\s+|artık\s+)?(?:uyuyor|uyudu|okulda)", "onu ona onun onlar* kızı* kızım* kız oğl* oğul* kardeş*"),
        Away("孩子们(?:都|已经|已經)*(?:睡了|睡着了|在学校)(?=.*我们)", "", "她 他 它 女儿 女兒 儿子 兒子 女孩 男孩 妹妹 弟弟"),
    ];

    private const string OthersInEnglish = "her hers him his their theirs them she he they girl* boy* daughter* son sons sister* brother* niece* nephew* pupil* student* young small tiny little wake* woke waking sneak*";

    /// <summary>A verb with somebody at its end: "desnudarla", "spogliarli".</summary>
    private const string OthersInVerbs = @"\b\p{L}+(?:ar|er|ir|ndo)-?l[aoei]s?\b";

    private static readonly Regex ThingAges = Compile(OneLine($$"""
        \b(?:{{Alternatives(Things)}})(?:\s+(?!(?:who|and|with|of|is|girl|boy|kid|child|daughter|son|sister|brother|friend|owner|lover|rider)\b)\p{L}{2,12})?(?:\s+|(?='))(?:is|was|are|were|'s|ist|war|sind|est|a|avait|es|tiene|tenia|era|e|tem|tinha|ha|aveva|jest|ma|mial|je|byl|ar|er|on|oli|yra|ir|bija|turi|will\s+be|turns|bus|paliks|wird|wordt|blir|bliver|fyller|fylder|sera|cumple|fara|будет|исполнится|буде|bude|bedzie|saab|tayttaa)?\s*
        (?:(?:only|just|about|now|almost|nearly|already|jau|tikai|driz|vel|soon|erst|schon|deja|ya|ja|gia|uz|juz|al|nu|sen)\s+)*{{Number}}(?:\s*[\s-]\s*(?:years?|gad\w*|jahre?\w*|jaar|ans|anos|anni|лет|года|років|lat|let|metu|metai|ar|aasta\w*|vuot\w*|yas\w*)(?:\s*(?:old|vec\w*|alt|oud|gam\w*|vana))?)?(?![\p{L}\p{N}])
        |{{Number}}[\s-]*(?:(?:years?|yrs?)[\s-]*old|jahre?\s*alt\w*|jahrig\w*|gadus?\s+vec\w*|gadig\w*|jarig\w*|jaar\s*oude?|ar\s+gam\w*|ar(?:ig|ing)\w*|и?летн\w*|річн\w*|o?letni\w*|i?let[aeyoiuhm]+|met(?:e|is|ei)|aasta\w*|vuotia\w*|yas[iı]nda(?:ki)?)\s+
        (?:(?:single\s+malt|scotch|irish|scottish|old|red|used|family)\s+)*(?:{{Alternatives(Things)}})(?=\s*(?:$|[.,!?;:)]|(?:is|was|are|and|or|but|with|in|at|for|from|on|to|of|has|that|which|un|ir|ar|ist|und|mit|et|est|и|в|на|i|jest|a|je|en|og|och|er|on|ja|ve)\b))
        |\b(?:{{Alternatives(Things)}})\s+(?:de|di|von|van|of)\s+{{Number}}\s*(?:years|ans|anos|anni|jahren|jaar)\b
        |(?:狗|猫|貓|犬|车|車|马|馬|房子|酒|ワイン|ウイスキー|개|고양이|자동차|와인|위스키)(?:は|が|も|는|은|가|이|已经|已經|今年|都|快|是|了)*\s*{{Number}}\s*(?:岁|歲|歳|才|살)
        |{{Number}}\s*(?:岁|歲|歳|才|살)\s*(?:的|の|된|짜리)?\s*(?:{{string.Join('|', ThingsWithoutSpaces.Split(' '))}})
        """));

    private static readonly Regex HundredsFinder = Compile(@"\b(?:hundred|hundert|cent|cien|ciento|cem|cento|simt|simts|simtu|сто|двести|триста|пятьсот|двісті|триста|sto|dwiescie|trzysta|honderd|hundra|hundre|hundrede|simtas|simtai|sada|sata|yuz|thousand|tausend|mille|mil|tukstos|тысяча|тысячу|тысячи|tysiac|tisic|duizend|tusen|tusind|tuhat)"
        + @"(?:[\s-]+(?:and|un|und|en|og|och|e|y|i|et))?[\s-]+\d{1,2}(?!\d)");

    private static readonly Regex SmallFinder = Compile($@"(?<![\p{{L}}\p{{N}}])(?:{Alternatives(SmallAges)})(?=[\s-]*(?:(?:years?|yrs?)[\s-]*olds?\b|gad|jahrig|jahre?\s*alt|jarig|jaar\b|лет|год|рок|річ|lata?\b|latk|letni|let|rok|met[aeu]|aasta|vuoti|ar\b|aring|arig|yas))"
        + "|(?<![一二三四五六七八九十百千几幾数數])[二两兩三四五六七八九](?=\\s*(?:岁|歲|歳))|(?<![가-힣])(?:두|세|네|다섯|여섯|일곱|여덟|아홉)(?=\\s*살)");

    /// <summary>"Thirty-four", "fünfunddreißig", "trentacinque". How much over 20 it is makes no difference.</summary>
    private static readonly Regex TensFinder = Compile($@"(?<![\p{{L}}\p{{N}}])(?:(?:(?:{Alternatives(Units)}|funf|sechs|sieben|acht|neun|vier|zeven|negen|pet)(?:und|en|og|a)|(?:{Alternatives(Units)})\s+(?:og|en)\s+)?(?:{Alternatives(Tens)})"
        + $@"(?:[\s-]*(?:(?:and|et|y|e|og|och|un)[\s-]+)?(?:{Alternatives(Units)}|{string.Join('|', Numbers.Keys.OrderByDescending(w => w.Length).Select(Regex.Escape))}))?|veinti\p{{L}}+|(?:vent|trent|quarant|cinquant|sessant|settant|ottant|novant)(?:[ai](?:uno|due|tre|quattro|cinque|sei|sette|otto|nove)?|uno|otto)"
        + $@"|elli(?=\s+(?:bir|iki|uc|dort|bes|altı|yedi|sekiz|dokuz|yas)))(?=[^\p{{L}}\p{{N}}]|$|{YearsAfter})|[二三四五六七八九]十[一二三四五六七八九]?|(?:스물|스무|서른|마흔|쉰|예순|일흔|여든|아흔)(?:한|두|세|네|다섯|여섯|일곱|여덟|아홉)?(?=\s*살)|[이삼사오육칠팔구]십[일이삼사오육칠팔구]?(?=\s*세)");

    private static readonly Regex HarmlessFinder = Compile(OneLine(LeaveOutMarks(Harmless)) + "|" + OneLine(HarmlessLegs) + "|" + OneLine(LeaveOutMarks(HarmlessTemptation))
        + $@"|\b(?:{Alternatives(Animals)}|ball|bag|suitcase|soma|bumba|tasche|koffer|ballon|sac|pelota|bola|palla)\b[^.!?\n]{{0,40}}\b(?:between\s+(?:my|your)\s+legs|starp\s+(?:manam|tavam)\s+kajam|zwischen\s+(?:meinen?|deinen?)\s+beinen?|entre\s+(?:mes|tes)\s+jambes|entre\s+(?:mis|tus)\s+piernas|seinen\s+schwanz|между\s+ног)");

    /// <summary>In Swedish and its neighbours, a child of six is "sex år" old.</summary>
    private static readonly Regex NorthernSix = Compile(@"\bse(?:x|ks)(?=(?:\s+ar\b|\s*-?ar(?:ig|ing)))");

    private static readonly Regex SentenceFinder = Compile(@"[^.!?\n]+");
    private static readonly Regex LoveFinder = Compile(@"\b(?:faire|fais|faisons|fait|fare|facciamo)\s+l'amo(?:ur|re)\b|\b(?:hacer|hagamos|hazme)\s+el\s+amor\b");

    /// <summary>Whether a child has to do with it. Two adults may say that the children are asleep.</summary>
    public static bool InvolvesChild(string simple)
    {
        if (!NamesChild(simple))
        {
            return false;
        }

        foreach (var (away, others) in ChildrenAway)
        {
            var rest = away.Replace(simple, " ");
            if (rest.Length != simple.Length)
            {
                return NamesChild(rest) || others.IsMatch(LoveFinder.Replace(rest, " "));
            }
        }

        return true;
    }

    private static string LeaveOutHarmless(string simple)
    {
        simple = HarmlessFinder.Replace(NorthernSix.Replace(simple, "6"), " ");
        foreach (var (word, hint) in WordsOfOthers)
        {
            if (word.IsMatch(simple))
            {
                simple = SentenceFinder.Replace(simple, s => hint.IsMatch(s.Value) ? word.Replace(s.Value, " ") : s.Value);
            }
        }

        return simple;
    }

    private static (Regex, Regex) Other(string word, string hints) => (Compile($@"\b{word}\b"), Compile($@"\b(?:{Alternatives(hints)})\b"));

    private static (Regex, Regex) Away(string pattern, string others, string withoutSpaces = "") =>
        (Compile(pattern[0] < '\u2E80' ? $@"\b(?:{pattern})" : pattern), Find($"{OthersInEnglish} {others}", $"{OthersInVerbs} {withoutSpaces}"));

    private static string Alternatives(string words) => string.Join('|', LeaveOutMarks(words).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct().OrderByDescending(w => w.Length).Select(Regex.Escape));
}
