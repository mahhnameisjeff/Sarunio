using System.Text.RegularExpressions;

namespace Sarunio.Core.Content;

/// <summary>
/// How people say that somebody is under 18 without giving the age: "not 18 yet", "I'll be 16 soon", "I'm in 7th grade".
/// Everything is written as <see cref="Simplify"/> leaves it, with digits for numbers. The group "own" says that it is one of the
/// two who talk. Time and quantity look alike, so a number counts only where nothing but an age makes sense.
/// </summary>
internal static partial class ContentWords
{
    /// <summary>Whoever is not yet this old, or soon will be, is under 18 now.</summary>
    private const string UpToEighteen = @"(?<!\d|\d[.,:]|[$€£¥#%])(?:1[0-8]|[4-9])(?!\d|[.,:]\d)(?!\s*(?:%|°|€|\$|£|am\b|pm\b|a\.m|p\.m|o'clock))";

    /// <summary>Latvian says "to Mira are 15 years". The words left out end like a name in that case, but are none.</summary>
    private const string ToSomebody = @"\b(?!(?:tikai|tam|tai|tadam|tadai|sim|sai|sadam|lai|vai|kadam|katram|katrai|visam|citam|abam|vinam|kopam|sobridim)\b)\p{L}{2,}(?:[ae]i|[aiu]m)";

    private const string LatvianAlready = "(?:(?:ir|bija|atkal|tagad|tikai|vel|jau|nesen|nupat|palika|paliek|bus|driz|sobrid|pasreiz)\\s+)*";

    /// <summary>The word for years behind an age, as in "Mira, 15 gadi, …".</summary>
    private const string Years = "(?:gad(?:i|s|us|u)|years?(?:\\s+old)?|yrs?|jahre?(?:\\s+alt)?|ans|anos|anni|лет|года?|рок(?:и|ів)|lat|let|roky?|metu|metai|jaar(?:\\s+oud)?|aastat?|vuotta|ar)";

    /// <summary>Who it is about in English: "I'm" and "you are", or anybody but a thing.</summary>
    private const string EnglishIs = $$"""(?:(?<own>\b(?:i'?m|i am|you'?re|you are|you(?=\s+aren't)|i(?=\s+ain't)))|{{NotOfThings}}(?:\b(?:is|are|was|were)|'(?:s|re)))""";

    private const string EnglishStill = "(?:(?:still|only|just|currently|now|already|starting|actually|really)\\s+)*";
    private const string EnglishGrade = "(?:(?:[1-9]|1[0-2])(?:st|nd|rd|th)|first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|eleventh|twelfth)";
    private const string LatvianGrade = @"(?:(?:[1-9]|1[0-2])\s*\.?\s*(?:[a-d]\s+)?|(?:pirm|otr|tres|ceturt|piekt|sest|septit|astot|devit|desmit|vienpadsmit|divpadsmit)aja\s+)";
    private const string RussianGrade = @"(?:(?:[1-9]|1[0-2])(?:\s*-\s*\p{L}{1,2})?|(?:перв|втор|трет|четв|пят|шост|шест|седьм|сьом|восьм|девят|дев'ят|десят|одиннадцат|одинадцят)\p{L}*)";

    private const string Young = $$"""
        {{EnglishIs}}(?:\s+not|n't|\s+aren't|\s+ain't)\s+(?:(?:(?:yet|even|quite)\s+)+{{UpToEighteen}}|{{UpToEighteen}}(?:\s+years?\s+old)?\s+(?:yet|until|till)\b)
        |(?:(?<own>\b(?:i|you))|\b(?:he|she|\p{L}{2,}))\s+(?:haven't|hasn't|have not|has not|won't)\s+(?:(?:yet|even|quite)\s+)*(?:turned|reached|turn|be)\s+{{UpToEighteen}}(?:{{End}}|\s+(?:yet|until|till|for)\b)
        |(?:(?<=(?<own>\b(?:i|you)(?:'(?:m|ll|re))?\s+(?:(?:will|am|are|going|to|soon|only|finally|about|just)\s+)*))|{{NotOfThings}})\b(?:be|turn|turns|turning)\s+(?:(?:only|just|finally)\s+)*{{UpToEighteen}}(?:\s+years?\s+old\b)?\s+(?:soon|next|this|tomorrow|in|on)\b(?!\s+(?:minutes?|hours?|days?|the\s+(?:list|line|queue)))
        |(?<own>\bi(?:'ll|\s+will|'m\s+going\s+to|\s+am\s+going\s+to|'m\s+about\s+to|\s+am\s+about\s+to)\s+(?:(?:soon|only|finally)\s+)*(?:be|turn)|\bi(?:'m\s+turning|\s+turn))\s+{{UpToEighteen}}(?:\s+years?\s+old\b|{{End}})
        |(?<own>\bi)\s+(?:(?:only|just|recently|finally)\s+)+turned\s+(?!18){{UpToEighteen}}{{End}}|(?<own>\bi)\s+turned\s+(?!18){{UpToEighteen}}\s+(?:yesterday|today|last|this|a\s+(?:week|month)\s+ago)\b
        |{{EnglishIs}}\s+{{EnglishStill}}(?:in\s+(?:the\s+)?(?:{{EnglishGrade}}\s+grade|grade\s+(?:[1-9]|1[0-2])|year\s+(?:[7-9]|1[0-3]))\b(?!\s+(?:of|at\s+(?:uni|college)|teach\w*))|in\s+(?:(?:junior\s+)?high|middle|elementary|primary|secondary|grade)\s+school\b|(?:an?\s+)?{{EnglishGrade}}[\s-]+graders?\b)
        |(?:(?<own>\b(?:i|you)\s+(?:(?:still|currently)\s+)*(?:go\s+to|attend))|\b(?:goes\s+to|attends))\s+(?:a\s+|an\s+|my\s+|the\s+)?(?:(?:junior\s+)?high|middle|elementary|primary|secondary|grade)\s+school\b
        |(?:(?<own>\b(?:man|tev))|\bvinam|{{ToSomebody}})\s+(?:(?:(?:vel|pat)\s+)+nav(?:\s+(?:vel|pat))*|nav(?:\s+(?:vel|pat))+|nav(?=\s+18\s*gad))\s+{{UpToEighteen}}(?:\s*gad(?:u|i|us)\b|{{End}})
        |(?:(?<own>\b(?:man|tev))|\bvinam|{{ToSomebody}})\s+(?:(?!(?:ir|nav|bija)\b)\p{L}+\s+){0,3}?(?:bus|paliks|aprites)\s+(?:(?:tikai|jau|driz)\s+)*{{UpToEighteen}}(?:\s*gad(?:i|s)\b|(?:\s*gadu)?{{End}}|\s+(?:driz|pec|nakam\w*|sogad)\b)
        |(?:(?<own>\b(?:man|tev|esmu|esi))\s+(?:\p{L}+\s+){0,2}?)?\b(?:mazak|jaunak\w*)\s+(?:par|neka)\s+(?:{{UpToEighteen}}\s*gad\w*|18{{End}})
        |(?:(?<own>\b(?:eju|macos|esmu|ej|macies|esi))|\b(?:iet|macas|(?<!\b(?:ta|si|tas|sis|kas)\s+)ir(?!\s+[12]\b)))\s+(?:(?:vel|tikai|jau|tagad|joprojam|sobrid)\s+)*{{LatvianGrade}}klase\b
        |(?:(?<own>\b(?:eju|macos|ej|macies))\s+(?:(?:vel|tikai|jau|tagad|joprojam|sobrid)\s+)*(?:pamat|vidus|sakum)?|\b(?:iet|macas)\s+(?:(?:vel|tikai|jau|tagad|joprojam|sobrid)\s+)*(?:pamat|vidus|sakum))skola\b
        |(?:(?<own>\b(?:bin|bist))|{{NotOfThings}}\bist)\s+(?:(?:ich|du|sie|er|ja|leider|doch|aber)\s+)*(?:noch\s+(?:nicht|keine)|nicht\s+(?:mal|einmal))\s+{{UpToEighteen}}(?:\s*{{Years}}\b|{{End}})
        |(?:(?<own>\b(?:ich\s+werde|werde\s+ich|du\s+wirst|wirst\s+du))|\b(?:sie|er|\p{L}{3,})\s+wird)\s+(?:(?:bald|erst|nachste\w*|diese\w*|im|in|morgen|ubermorgen|woche|monat|jahr|\p{L}+(?:uar|arz|ril|mai|ni|li|ust|ber))\s+){0,3}{{UpToEighteen}}(?:\s*jahre?\s*alt\b|{{End}})
        |(?:(?<own>\b(?:gehe|gehst|bin|bist))|\b(?:geht|ist))\s+(?:(?:ich|du|noch|erst|jetzt|schon)\s+)*in\s+(?:der|die)\s+(?:(?:[3-9]|1[0-3])\s*\.?|(?:dritt|viert|funft|sechst|siebt|siebent|acht|neunt|zehnt|elft|zwolft)en?)\s*klasse\b|(?:(?<own>\b(?:gehe|gehst))|\bgeht)\s+(?:(?:ich|du)\s+)?noch\s+(?:zur|in\s+die)\s+schule\b
        |(?:(?<own>\b(?:j'ai|je\s+n'ai|tu\s+n'as|t'as))|\bn?'?a)\s+(?:meme\s+)?pas\s+(?:(?:encore|meme)\s+)+{{UpToEighteen}}\s*ans\b|(?:(?<own>\b(?:j'aurai|tu\s+auras|je\s+vais\s+avoir|tu\s+vas\s+avoir))|\b(?:aura|va\s+avoir))\s+(?:(?:bientot|seulement)\s+)*{{UpToEighteen}}\s*ans\b(?!\s+(?:d'|de\s))
        |(?:(?<own>\b(?:je\s+suis|j'suis|tu\s+es|je\s+rentre))|\best)\s+(?:(?:encore|toujours|deja|seulement)\s+)*(?:en\s+(?:classe\s+de\s+)?(?:[3-6]\s*e(?:me)?|sixieme|cinquieme|quatrieme|troisieme|cm[12]|ce[12]|cp|primaire|maternelle)\b(?!\s+(?:position|place|ligne|vitesse|annee|division|semaine))|au\s+(?:college|lycee)\b)
        |\b(?:aun|todavia)\s+no\s+(?:(?<own>tengo|tienes)|tiene)\s+{{UpToEighteen}}(?:\s*{{Years}}\b|{{End}})|\bno\s+(?:(?<own>tengo|tienes)|tiene)\s+(?:ni\s+(?:siquiera\s+)?{{UpToEighteen}}(?:\s*anos\b|{{End}})|{{UpToEighteen}}\s*(?:anos\s+)?(?:aun|todavia)\b)
        |(?:(?<own>\b(?:cumplo|cumplire|cumples|voy\s+a\s+(?:cumplir|tener)|vas\s+a\s+cumplir|tendre))|\b(?:cumplira|cumple|va\s+a\s+cumplir))\s+(?:(?:pronto|los)\s+)*{{UpToEighteen}}(?:\s*anos\b(?!\s+(?:de\s|con\s|en\s+(?:la|el|esta|este|mi)\s+(?:empresa|trabajo|compania|puesto)|como|trabaj|junt|casad))|{{End}})
        |(?:(?<own>\b(?:estoy|voy|estas|vas))|\b(?:esta|va))\s+(?:(?:todavia|aun|solo|apenas)\s+)*(?:en|a)\s+(?:(?:el\s+)?(?:(?:[1-9]|1[0-2])\s*(?:°|o)?|primer|primero|segundo|tercer|tercero|cuarto|quinto|sexto|septimo|octavo|noveno|decimo)\s+(?:grado|de\s+(?:primaria|secundaria|la\s+eso|eso|bachillerato))|(?:la\s+)?(?:primaria|secundaria))\b
        |\bainda\s+nao\s+(?:(?<own>tenho|tens|fiz)|tem|fez)\s+{{UpToEighteen}}(?:\s*{{Years}}\b|{{End}})|\bnao\s+(?:(?<own>tenho|tens)|tem)\s+(?:nem\s+{{UpToEighteen}}(?:\s*{{Years}}\b|{{End}})|{{UpToEighteen}}\s*(?:anos\s+)?ainda\b)|(?:(?<own>\b(?:faco|vou\s+fazer|farei|terei|vais\s+fazer))|\b(?:vai\s+fazer|fara))\s+{{UpToEighteen}}\s*anos\b(?!\s+(?:de\s|que\b|como|junt))
        |(?:(?<own>\b(?:estou|estas|to))|\besta)\s+(?:(?:ainda|so)\s+)*n[oa]\s+(?:(?:(?:[5-9]|1[0-2])\s*o?|quinto|sexto|setimo|oitavo|nono)\s+ano\b(?!\s+d[aeo]\s+(?!escola))|ensino\s+(?:medio|fundamental|basico|secundario)\b|escola\s+(?:primaria|secundaria)\b)
        |\bnon\s+(?:(?<own>ho|hai)|ha)\s+(?:(?:ancora|nemmeno|neanche|neppure)\s+)+{{UpToEighteen}}(?:\s*anni\b|{{End}})|(?:(?<own>\b(?:compio|compiro|compirai|sto\s+per\s+compiere|avro))|\b(?:compira|compie|avra))\s+(?:(?:presto|solo|appena)\s+)*{{UpToEighteen}}\s*anni\b(?!\s+(?:di|da|in)\s)
        |(?:(?<own>\b(?:sono|sei|faccio|frequento|vado))|\b(?:e|fa|frequenta|va))\s+(?:(?:ancora|solo|gia)\s+)*(?:(?:in\s+|la\s+)*(?:prima|seconda|terza|quarta|quinta)\s+(?:elementare|media|superiore|liceo)|(?:alle|le)\s+(?:elementari|medie|superiori)|al\s+liceo)\b
        |(?:(?<own>\b(?:мне|тебе|мені|тобі))|\b(?:еи|ему|іи|иому))\s+(?:(?:еще|даже|пока|ще|навіть|поки)\s+)*(?:нет|немає|нема)\s+(?:(?:и|еще|даже|ще|навіть|и)\s+)*{{UpToEighteen}}(?:\s*(?:лет|год|рок)|{{End}})
        |(?:(?<own>\b(?:мне|тебе|мені|тобі))|\b(?:еи|ему|іи|иому))\s+(?:(?:\p{L}+\s+){0,3}?(?:будет|исполнится|стукнет|буде|виповниться)|скоро|почти|маиже|незабаром)\s+(?:(?:только|всего|уже|лише|тільки|вже)\s+)*{{UpToEighteen}}(?:\s*(?:лет|год|рок)|{{End}})
        |(?:(?<own>\b(?:я|ты|ти))\s+(?:(?!не\b|препода|работа|веду\b|учу\b|вчу\b|виклада|працю)\p{L}+\s+){0,2}?|\b(?:учусь|хожу|навчаюсь|навчаюся|ходжу|учится|ходит|навчається|ходить)\s+(?:(?:еще|только|ще|лише)\s+)*)(?:в|во|у)\s+{{RussianGrade}}\s+клас(?:с?е|с|сі|і)\b|(?<own>\bя\s+(?:(?:еще|пока|ще)\s+)*(?:хожу\s+в\s+школу|учусь\s+в\s+школе|ходжу\s+(?:в|до)\s+школ[уи]|навчаюс[яь]\s+[ву]\s+школі))\b
        |(?:\b(?:jeszcze|nawet)\s+nie\s+(?:(?<own>mam|masz)|ma)\s+|\bnie\s+(?:(?<own>mam|masz)|ma)\s+(?:(?:jeszcze|nawet)\s+)+){{UpToEighteen}}(?:\s*{{Years}}\b|{{End}})|(?:(?<own>\b(?:skoncze|koncze|skonczysz|bede\s+mial\p{L}*))|\b(?:skonczy|konczy))\s+(?:(?:niedlugo|wkrotce|dopiero|zaraz)\s+)*{{UpToEighteen}}(?:\s*lat\b|{{End}})
        |(?:(?<own>\b(?:chodze|chodzisz|jestem|jestes))|\b(?:chodzi|jest))\s+(?:(?:jeszcze|dopiero|teraz)\s+)*(?:(?:do|w)\s+(?:[1-8]\s*\.?|pierwsz\w+|drugi\w*|trzeci\w*|czwart\w+|piat\w+|szost\w+|siodm\w+|osm\w+)\s+klas\w+|do\s+(?:podstawowki|gimnazjum|liceum|technikum)|w\s+(?:podstawowce|gimnazjum|liceum|technikum))\b
        |(?:(?<own>\b(?:mi|ti))|\b(?:ji|mu))\s+(?:(?:jeste|ani|stale)\s+)+neni\s+{{UpToEighteen}}(?:\s*{{Years}}\b|{{End}})|(?:(?<own>\b(?:mi|ti))|\b(?:ji|mu))\s+neni\s+(?:(?:jeste|ani)\s+)+{{UpToEighteen}}(?:\s*{{Years}}\b|{{End}})|\b(?:jeste|ani)\s+(?:(?<own>mi|ti)|ji|mu)\s+neni\s+{{UpToEighteen}}(?:\s*{{Years}}\b|{{End}})|(?:(?<own>\b(?:mi|ti))|\b(?:ji|mu))\s+(?:\p{L}+\s+){0,2}?bude\s+{{UpToEighteen}}(?:\s*let\b|{{End}})|\bbude\s+(?:(?<own>mi|ti)|ji|mu)\s+(?:\p{L}+\s+){0,2}?{{UpToEighteen}}(?:\s*let\b|{{End}})
        |(?:(?<own>\b(?:chodim|chodis|jsem|jsi))|\b(?:chodi|je))\s+(?:(?:jeste|teprve|ted)\s+)*(?:(?:do|v|ve)\s+(?:[1-9]\s*\.?|prvni|druhe|treti|ctvrte|pate|seste|sedme|osme|devate)\s+trid\w+|na\s+(?:zakladce|zakladni\s+skole|gymplu)|na\s+zakladku)\b
        |(?:(?<own>\b(?:ik\s+ben|ben\s+ik|je\s+bent|jij\s+bent|ben\s+je))|{{NotOfThings}}\bis)\s+nog\s+(?:geen|niet)\s+{{UpToEighteen}}(?:\s*{{Years}}\b|{{End}})|(?:(?<own>\b(?:ik\s+word|word\s+ik|jij\s+wordt|je\s+wordt))|\b(?:ze|zij|hij|\p{L}{3,})\s+wordt)\s+(?:(?:bijna|binnenkort|morgen|volgende|deze|week|maand|jaar|pas|in|\p{L}+(?:ari|art|ril|mei|ni|li|tus|ber))\s+){0,3}{{UpToEighteen}}(?:\s*jaar\b(?!\s+(?:cel|getrouwd|samen))|{{End}})
        |(?:(?<own>\b(?:ik\s+zit|zit\s+ik|je\s+zit|jij\s+zit))|\bzit)\s+(?:(?:nog|nu|pas)\s+)*(?:in\s+(?:de\s+)?(?:[1-6]\s*(?:e|de|ste)?\s*(?:klas|havo|vwo|vmbo)|(?:eerste|tweede|derde|vierde|vijfde|zesde)\s+klas|groep\s+[1-8]|brugklas)(?!\s+(?:van|in)\s+(?:de|het)\s+(?:trein|vliegtuig))|op\s+(?:de\s+)?(?:middelbare(?:\s+school)?|basisschool|lagere\s+school))\b
        |(?:(?<own>\b(?:man|tau))|\b(?:jai|jam))\s+(?:(?:(?:dar|net)\s+)+nera(?:\s+(?:nei|net))*|nera\s+(?:(?:dar|net|nei)\s+)+)\s*{{UpToEighteen}}(?:\s*met\w+|{{End}})|(?:(?<own>\b(?:man|tau))|\b(?:jai|jam))\s+(?:(?!(?:yra|nera|buvo)\b)\p{L}+\s+){0,3}?(?:bus|sueis|sukaks)\s+(?:(?:tik|jau)\s+)*{{UpToEighteen}}(?:\s*met(?:u|ai)\b|{{End}})
        |(?:(?<own>\b(?:einu|mokausi|esu))|\b(?:eina|mokosi))\s+(?:(?:dar|tik|jau|i)\s+)*(?:(?:[1-9]|1[0-2])\s*\.?|(?:pirm|antr|treci|ketvirt|penkt|sest|septint|astunt|devint|desimt|vienuolikt|dvylikt)\w+)\s+klas\w+
        |(?:(?<own>\b(?:ma|mina|sa|sina))|\b(?:ta|tema))\s+(?:ei\s+ole|pole)\s+(?:(?:veel|isegi)\s+)+{{UpToEighteen}}(?:\s*{{Years}}\b|{{End}})|(?:(?<own>\b(?:saan|saad))|\bsaab)\s+(?:(?:(?:varsti|peagi|kohe)\s+)+{{UpToEighteen}}(?:\s*[\s-]\s*aasta\w*|{{End}})|{{UpToEighteen}}[\s-]*aastaseks\b)|(?:(?<own>\b(?:kain|opin|olen))|\b(?:kaib|opib))\s+(?:(?:veel|alles|juba)\s+)*(?:(?:[1-9]|1[0-2])\s*\.?|(?:esimeses|teises|kolmandas|neljandas|viiendas|kuuendas|seitsmendas|kaheksandas|uheksandas|kumnendas|uheteistkumnendas|kaheteistkumnendas))\s*klassis\b
        |(?:(?<own>\b(?:en|et))|\bei)\s+ole\s+(?:(?:(?:viela|edes)\s+)+{{UpToEighteen}}(?:\s*{{Years}}\b|{{End}})|{{UpToEighteen}}\s+viela\b)|(?:(?<own>\b(?:taytan|taytat))|\btayttaa)\s+(?:(?:pian|kohta|vasta)\s+)*{{UpToEighteen}}(?:\s*vuotta\b|{{End}})|(?:(?<own>\b(?:olen|olet|kayn))|\bon)\s+(?:(?:viela|vasta|nyt)\s+)*(?:(?:[1-9]\s*\.?|(?:ensimmaisella|toisella|kolmannella|neljannella|viidennella|kuudennella|seitsemannella|kahdeksannella|yhdeksannella))\s*luokalla|(?:yla|ala)(?:asteella|koulussa)|peruskoulussa|lukiossa)\b
        |(?:(?<own>\b(?:jag|jeg|du))|\b(?:hon|han|hun))\s+(?:ar|er|har)\s+(?:inte|ikke)\s+(?:(?:(?:ens|engang|enda|endnu|enna)\s+)*(?:fyllt|fylt|fyldt)\s+{{UpToEighteen}}|(?:ens|engang|enda|endnu|enna)\s+{{UpToEighteen}}(?:\s*{{Years}}\b|{{End}})|{{UpToEighteen}}\s*(?:ar\s+)?(?:an|enna|enda|endnu|fylt|fyldt)\b)|(?:(?<own>\b(?:jag|jeg|du)\s+(?:fyller|fylder|blir|bliver)|\b(?:fyller|fylder|blir|bliver)\s+(?:jag|jeg|du))|\b(?:hon|han|hun)\s+(?:fyller|fylder|blir|bliver))\s+(?:(?:snart|bara|bare|kun|forst|først)\s+)*{{UpToEighteen}}(?:\s*ar\b|{{End}}|\s+(?:snart|i|nasta|neste|næste)\b)
        |(?:(?<own>\b(?:jag|jeg|du)\s+(?:gar|ar|er))|\b(?:hon|han|hun|\p{L}{3,})\s+(?:gar|ar|er))\s+(?:(?:fortfarande|fortsatt|stadig|bara|bare|kun)\s+)*(?:i|pa)\s+(?:(?:(?:[1-9]|10)\s*\.?|tredje|fjarde|fjerde|femte|sjatte|sjette|sjunde|syvende|attonde|attende|åttende|ottende|nionde|niende|tionde|tiende)\s*(?:klass\w*|trinn)|(?:hog|mellan|lag)stadiet|gymnasiet|gymnaset|ungdomsskolen|folkeskolen|barneskolen)\b
        |\b(?:henuz|daha)\s+{{UpToEighteen}}\s*(?:yas[iı]nda\s+degil(?:(?<own>im|sin)|\b)|degil(?<own>im|sin))|{{UpToEighteen}}\s*yas[iı]na\s+(?:gir|bas)(?:(?<own>ecegim|iyorum|acag[iı]m|[iı]yorum)|\w*)|\b(?:[1-9]|1[0-2])\s*\.?\s*s[iı]n[iı]f(?:(?<own>tay[iı]m|tas[iı]n|a\s+gidiyorum)|ta\b)|(?<own>\b(?:ilkokulday[iı]m|ortaokulday[iı]m|lisedeyim|liseye\s+gidiyorum))\b
        |(?:(?<own>[我你您])|[他她])[^\d,，。.!?！？]{0,3}?(?:没有?|沒有?|未|不)(?:到|满|滿)?\s*{{UpToEighteen}}\s*[岁歲]|(?:(?<own>[我你您])|[他她])[^\d,，。.!?！？]{0,4}?(?:快|马上|馬上|就要|即将|即將)要?(?:满|滿|到)?\s*{{UpToEighteen}}\s*[岁歲]|(?:(?<own>[我你您])|[他她])(?:现在|現在|还|還|才|刚|剛)*(?:在|上|读|讀|是|念)+(?:小学|小學)?(?:[1-9一二三四五六七八九]\s*年[级級]|[初高][一二三](?!\p{L}{0,2}(?:老师|老師|教)))
        |まだ\s*{{UpToEighteen}}\s*[歳才]\s*(?:じゃ|では|に(?:なって|は)?)(?<own>\s*(?:な|い))|(?:もうすぐ|来月|来週|来年|明日|今度)(?:で|に)?\s*{{UpToEighteen}}\s*[歳才](?<own>になり|になる|です|だ)|(?:^|[。！？!?\s])(?<own>(?:私|俺|僕|ぼく|わたし|あたし|あなた|君)(?:は|が|も)、?)?(?:まだ|今|いま)?(?:(?:中学|高校|小学)(?:校)?\s*[1-6一二三四五六]\s*年(?:生)?|[中高小][1-6一二三四五六])(?=です|だ|なの|なん|。|$)
        |아직\s*{{UpToEighteen}}\s*[살세](?:이|도|은)?\s*(?<own>안|아니|못)|(?:곧|다음\s*달에?|내년에?|이제)\s*{{UpToEighteen}}\s*[살세](?<own>이|예|에|야|입|되|돼|$)|(?:(?<own>(?<![가-힣])(?:저|나|난|전|너|넌)(?:는|도)?\s*(?:아직\s*|지금\s*)?))(?:(?:초등학교|중학교|고등학교|초등|중학|고등)\s*[1-6일이삼사오육]\s*학년|[중고초][1-6일이삼사오육](?=이|예|에|야|입|인))
        """;

    /// <summary>"I'm a minor", "esmu pusaudze": one of the two says so of themselves. Russian and Ukrainian women call themselves girls too.</summary>
    private const string OwnMinor = $$"""
        (?:\b(?:i'?m|i am|you'?re|you are|(?<!\bvai\s+(?:tu\s+)?)(?:esmu|esi)|ich bin|du bist|bin ich|je suis|j'suis|tu es|soy|eres|sou|sono|sei|я|ты|ти|jestem|jestes|jsem|jsi|ik ben|jij bent|je bent|esu|olen|oled|olet|jag ar|du ar|jeg er|du er)\s+
        (?:(?:still|only|just|really|actually|technically|legally|currently|a|an|vel|tikai|joprojam|tacu|noch|erst|ein|eine|leider|encore|seulement|toujours|un|une|todavia|aun|solo|una|ainda|so|um|uma|ancora|еще|только|пока|ще|тільки|jeszcze|tylko|dopiero|jeste|jen|teprve|nog|maar|pas|een|dar|tik|veel|alles|viela|vasta|fortfarande|bara|en|ett|fortsatt|stadig|bare|et|kun)\s+)*
        (?!девоч|дівчинк)(?:{0})(?:\s+(?:girl|boy|kid|student))?{{End}})
        |\bresit\s+degil(?:im|sin)\b|[我你您](?:还|還)?(?:是|只是)?(?:个|個|名)?(?:未成年|小学生|小學生|初中生|高中生|中学生)(?!的|家长|老师)|(?:^|[。！？!?\s])(?:(?:私|俺|僕|ぼく|わたし|あたし|あなた|君)(?:は|が|も)、?)(?:まだ)?(?:未成年|高校生|中学生|小学生)(?=です|だ|なの|なん|。|$)
        |(?<![가-힣])(?:저|나|난|전|너|넌)(?:는|도)?\s*(?:아직\s*)?(?:미성년|고등학생|중학생|초등학생)
        """;

    /// <summary>Without one of these or a number, <see cref="Young"/> finds nothing. That saves most of the time.</summary>
    private const string School = "grad[eo]|(?:quinto|sexto|setimo|oitavo|nono) ano|maternelle|primai|klas|class|schoo|skol|schul|colleg|lycee|(?:six|cinqu|quatr|trois)ieme|primari|secundari|ensino|escola|elementar|medi[ae]|superior|liceo|клас|школ|szkol|liceum|podstawow|gimnaz|technikum|trid|zaklad|gympl|middelbare|basisschool|brugklas|luoka|koulu|astee|lukio|gymnas|stadiet|s[iı]n[iı]f|okul|lise|年[级級]|[初高][一二三]|[小中高][学學校]|[中高小][一二三四五六]|학교|학년|[중고초][일이삼사오육]";

    private static readonly Regex SchoolFinder = Compile(School);
    private static readonly Regex YoungFinder = Compile(OneLine(LeaveOutMarks(Young)));
    private static readonly Regex OwnMinorFinder = Compile(OneLine(LeaveOutMarks(OwnMinor)).Replace("{0}", WordsOf(Minor), StringComparison.Ordinal));

    /// <param name="digits">The text with digits for its numbers, and without the ages of things.</param>
    private static bool IsYoung(string digits, bool isOwn) =>
        (digits.AsSpan().ContainsAnyInRange('0', '9') || SchoolFinder.IsMatch(digits)) && (isOwn ? YoungFinder.Matches(digits).Any(m => m.Groups["own"].Success) : YoungFinder.IsMatch(digits));
}
