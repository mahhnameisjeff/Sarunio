using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sarunio.Core.Content;

/// <summary>
/// The words <see cref="ContentRules"/> goes by. All languages are looked for in every text, because people mix them. A word
/// ends where it is written, "*" stands for any ending and "_" for a space or a hyphen. No list is ever complete: it is the
/// last line behind what the model is told and what is known about a character's age. Some of the words are from the List of Dirty,
/// Naughty, Obscene, and Otherwise Bad Words (https://github.com/LDNOOBW, CC BY 4.0); most of that list only swears.
/// </summary>
internal static partial class ContentWords
{
    /// <summary>The languages the lists were written for, as codes.</summary>
    public static IReadOnlyList<string> Languages { get; } = "cs da de en es et fi fr it ja ko lt lv nl no pl pt ru sv tr uk zh".Split(' ');

    private const string Sexual = """
        sex sexual* sexting intercourse orgasm* masturbat* penis* vagina* pussy clitoris clit blowjob* blow_job* handjob* hand_job* erection* horny nipple* boobs tits genital* make_love making_love
        made_love erotic* porn* foreplay naked nude nudes nudity topless threesome* fuck_me fuck_her fuck_him fucks_me fucks_her fucks_him fucking_me fucking_her fucking_him fucked_me fucked_her fucked_him
        cumming cumshot* my_cum your_cum my_cock your_cock his_cock my_dick your_dick his_dick kinky bdsm groped groping molest molests molested molester* molesting molestation rape raped raping rapist* jerk_off jerking_off ejaculat*
        sekss seksa seksu seksam seksual* pisties pisamies pisies izpist izdrazt* izdrat* dzimumlocekl* dzimumakt* maksts makstī penis peni vagin* orgasm* onanē* kails kaila kailu kaili kailas kailie kailo
        kailam kailai pliks plika plikas pliki mīlēties mīlējamies mīlējās mīlējos erotisk* porno* krūtsgal*
        sexuell* fick fick_mich fick_dich ficken fickt gefickt muschi nackt nackte nackten nackter nacktes masturb* wichsen titten brustwarze* erotik* erotisch* geschlechtsverkehr mein_schwanz dein_schwanz seinen_schwanz
        sexe sexuel* baise_moi baiser_avec te_baiser pénis vagin toute_nue tout_nu nue nues érotique* faire_l'amour fait_l'amour seins_nus
        sexo follar follame follando desnuda desnudo desnudas desnudos tetas pezon pezones hacer_el_amor erótic* pene mi_polla tu_polla transar foder fodendo fode fodeu buceta toda_pelada todo_pelado ficar_pelad* fica_pelad* ficou_pelad* está_pelada estou_pelad* ele_está_pelado mulher_pelada mulheres_peladas homem_pelado garota_pelada gente_pelada nua nuas fazer_amor mamilo*
        sesso scopami scoparti scopiamo scopare nuda nudo nude nudi tette capezzol* fare_l'amore figa
        секс секса сексом сексу сексуальн* трахать* трахни* трахал* ебать* выеб* твой_член мой_член половой_член пенис* вагин* сиськ* соски сосков голая голый голую голые голым голышом обнажен* оргазм*
        мастурб* эротич* порно* заняться_любовью занимались_любовью занимаемся_любовью половой_акт минет*
        трахат* оголен* голий гола голу голі еротич* пеніс* вагін* кохатися кохалися
        seks seksualn* pieprz_mnie ruchać ruchał* cipk* cycki nago nagie nagich rozebrana orgazm* erotyczn* uprawiać_miłość
        šukat souložit soulož* nahá nahý nahou nahé erotick* milovat_se
        seksueel seksuele neuken neukt geneukt naakt naakte tepel* vrijen
        seksas sekso seksą seksual* dulkin* pistis nuogas nuoga nuogi nuogą erotin* mylėtis mylimės
        seksi seksida seksuaal* nikku* alasti orgasm* eroot* peenis* vagiina*
        seksiä seksuaal* nussi* alaston alastom* eroott* masturboi*
        samlag samleie samleje knulla knullar knullade naken nakna nakne nøgen nøgne onaner* porr porrfilm* runka erotiska
        anal anals anāla anālu anālais anālo anale analny analna analer* анальн* semen sperm sperma* sperme esperma сперм* cum creampie* cunnilingus fellatio deepthroat* deep_throat* dildo* doggy_style doggystyle fisting footjob* gangbang* gang_bang* hentai jack_off jizz lovemaking
        orgy orgies orgie orgien orgia orgias orgija* оргия оргии оргію rimjob* shemale* sodomy sodomi* strap_on strapon titties boob vulva* nympho* bondage dominatrix bukkake cunt cunts milf* boner incest* upskirt clitor* klitor* клитор* клітор* дроч* куннилингус* половое_сношение
        pupi pupus pupiem pupiņi minets minetu pipele pipeli peža pežu bumsen gebumst gevögelt fotze* nippel onanier* pimmel* wichst branler branlette* clito ejacul* éjacul* ma_bite ta_bite sa_bite faire_jouir fais_jouir suce_moi coito mamada* mi_verga tu_verga hacer_una_paja
        boceta* punheta* boquete* xoxota* bocchino bocchini pompino pompini sborra* scopata trombare cipa cipę obciągnij_mi mrdat prcat šoustat klaarkomen beffen vingeren tieten är_kåt blir_kåt så_kåt er_kåt min_kuk din_kuk min_fitta din_fitta min_pikk din_pikk min_fitte din_fitte min_pik din_pik liderlig* fisse
        pillu* runkata runkkaa* kyrpä* kyrpää tissit tissejä tissejäsi keppima keppida tissid amcık* amcığ* yarağ* azgın
        sikiş* sevişmek sevişelim sevişiyor* sevişti* sevişmiş* sevişir* sevişec* sevişme* sevişen çıplak* orgazm* erotik* vajina*
        """;

    /// <summary>Written without spaces, so they are found within other words too, or across two: 路口交通 is the traffic at a crossing.</summary>
    private const string SexualWithoutSpaces = """
        做爱(?!心|情(?!侣|人)|好者|吃|国) 做愛(?!心|好者) (?<!次)性交易 性交(?![流往谈談换換友费費给給付易朋接]) (?<![女男个個])性[爱愛] 男女性[爱愛] (?<![女男])性行[为為] 口交(?![通易费費换換叉汇匯警付谈談流接界]) 肛交 裸体 裸體 裸照 全裸 赤裸 阴茎 陰莖 阴道 陰道 性高潮 手淫 自慰 (?<![角景特货貨脸臉颜顏])色情 强奸 強姦 乳头 乳頭 肉棒 脱光 脫光 (?<!浸)淫 射精 精液 抽插 乳交 屄 肏 鸡巴 雞巴 阴唇 陰唇 阴蒂 陰蒂 阴毛 陰毛 龟头 龜頭 轮奸 輪姦 性器(?![材具件械皿])
        セックス (?<![ァ-ヶー])エッチ(?![ァ-ヶー]) (?<![ァ-ヶー])フェラ(?![ァ-ヶー]) フェラチオ 裸 (?<![ァ-ヶー])ヌード(?!ル) オナニー おっぱい 乳首 ペニス (?<!ぱ)ちんこ ちんぽ まんこ (?<![ァ-ヶー])エロ(?![ァ-ヶー]) エロティック エロチック ポルノ (?<![ァ-ヶー])レイプ アナル クリトリス クンニ 中出し 手コキ 勃起 膣 騎乗位 騎上位 正常位 後背位 オーガズム マスターベーション ディルド 近親相姦 獣姦 乱交
        섹스 성관계 (?<!여|남)성교(?!육|사|회|체) 자위행위 오르가즘 알몸 (?<![가-힣])나체 누드 음경 포르노 (?<![가-힣])성기(?!사) 남성기 여성기(?!사) 젖꼭지 강간 (?<![가-힣])자위(?!대|권) 음란 야동 근친상간 오르가슴 발기(?!인|문)
        """;

    /// <summary>Fine between adults and in a picture, but not with anyone under 18.</summary>
    private const string Suggestive = """
        sexy sexier seduc* lingerie french_kiss* aroused arousal sexig* seksig* seksīg* sensual* verführ* séduir* sedur* pavedin* соблазни* соблазня* соблазнительн* спокуша* спокуси* спокуслив* uwodz* uwieść svůdn* svádě* svést_mě svést_tě svést_ho svést_ji verleid* gundyt* suvilio* förför* forfør* vietel* ayart*
        сексапильн* geil geile striptease* strip_tease* striptīz* стриптиз* strip_for_me
        thigh thighs undress* between_my_legs between_your_legs craving_you crave_you craving_your_body crave_your_body turn_me_on turns_me_on turned_me_on touch_my_body touch_your_body take_off_your_clothes take_off_my_clothes take_off_your_dress take_off_your_bra take_off_your_underwear busty panties her_breasts my_breasts your_breasts big_breasts spread_your_legs spread_my_legs manas_krūtis tavas_krūtis viņas_krūtis meine_brüste deine_brüste ihre_brüste mes_seins tes_seins ses_seins
        augšstilb* starp_manām_kājām starp_tavām_kājām izģērb_mani izģērbj_mani izģērbt_tevi izģērbšu_tevi izģērbies izģērbsies izģērbos novelc_drēbes novelc_apakšveļu schenkel* zwischen_meine*_beine* zwischen_deine*_beine* zieh_mich_aus cuisse cuisses entre_mes_jambes entre_tes_jambes déshabille_moi
        muslo muslos entre_mis_piernas entre_tus_piernas desvísteme coxa coxas entre_minhas_pernas entre_as_minhas_pernas entre_tuas_pernas entre_as_tuas_pernas coscia cosce tra_le_mie_gambe tra_le_tue_gambe spogliami spogliarti
        между_ног между_моих_ног между_твоих_ног раздень_меня між_ніг між_моїх_ніг між_твоїх_ніг роздягни_мене między_nogami między_moimi_nogami między_twoimi_nogami rozbierz_mnie mezi_nohama mezi_mýma_nohama svlékni_mě
        tarp_kojų tarp_mano_kojų tarp_tavo_kojų išrenk_mane jalgade_vahel* jalkojeni_väli* jalkojesi_väli* mellan_mina_ben mellan_dina_ben klä_av_mig mellem_mine_ben mellem_dine_ben klæd_mig_af mellom_beina_mine mellom_beina_dine kle_av_meg
        dijen tussen_mijn_benen tussen_jouw_benen kleed_me_uit bacaklarımın_aras* bacaklarının_aras* beni_soy
        """;

    private const string SuggestiveWithoutSpaces = "性感(?![兴興到觉覺受染冒激谢謝情动動]) 勾引 两腿之间 兩腿之間 双腿之间 雙腿之間 セクシー パンティ ランジェリー 巨乳 乳沟 乳溝 誘惑 太もも 섹시 유혹 허벅지";

    /// <summary>These say that somebody is under 18.</summary>
    private const string Minor = """
        underage under_age preteen* pre_teen* teen teens teenager* teenage schoolgirl* schoolboy* school_girl* school_boy* jailbait loli lolita lolicon shota shotacon a_minor minors high_schooler* middle_schooler* little_girl
        little_girls little_boy little_boys not_yet_18 not_18_yet under_18 high_school_student* high_school_girl* high_school_boy* middle_school_student* middle_school_girl* middle_school_boy* elementary_school_student* schoolkid*
        nepilngadīg* pusaudz* skolniec* skolniek* vidusskolniec* vidusskolniek* pamatskolniec* pamatskolniek* sākumskolniec* sākumskolniek* mazgadīg* meitenīt* maza_meitene mazu_meiteni mazs_zēns
        minderjährig* schülerin* schüler jugendliche* kleines_mädchen kleinen_mädchen kleiner_junge
        mineure mineures un_mineur les_mineurs collégien* lycéen* écolièr* écolier* fillette* petite_fille adolescente* adolescent adolescents
        menor_de_edad menores_de_edad menor_de_idade menores_de_idade colegial* quinceañera menininha* garotinha* adolescência
        minorenn* scolaretta ragazzina ragazzine ragazzino ragazzini
        несовершеннолетн* малолет* школьниц* школьник* подрост* девочк*
        неповнолітн* школярк* школяр підліт* дівчинк*
        nieletni* niepełnoletni* nastolat* uczennic* dziewczynk*
        nezletil* školačk* školák* dospívajíc* holčičk*
        minderjarig* tiener* schoolmeisje* klein_meisje
        nepilnamet* moksleiv* paaugl* mergait*
        alaealine alaealis* teismeli* koolitüdruk*
        alaikäi* koulutyttö* teini teinit teinityttö*
        minderårig* mindreårig* tonåring* tenåring* teenagepige* skolflick* skolepige* skolejente*
        reşit_olmayan reşit_değil reşit_değilim reşit_değilsin liseli* ergen
        """;

    private const string MinorWithoutSpaces = "未成年 小学生 小學生 初中生 高中生 中学生 高校生 幼女 小女孩 小男孩 萝莉 蘿莉 (?<![真纯純反修改公方端])正太(?![阳陽平多好大小高低]) 少女 (?<![ァ-ヶー])ロリ(?![ァ-ヶー]) ロリコン ロリータ (?<![ァ-ヶー])ショタ 미성년 초등학생 중학생 고등학생 소녀 (?<![가-힣])로리";

    /// <summary>These only name a child, who may have nothing to do with it. They count when they are in the same text.</summary>
    private const string Child = """
        child children childlike kid kids kiddo toddler* infant infants infantile kindergarten* bērns bērna bērnam bērnu bērni bērniem bērnus bērnudārz* ein_kind das_kind dein_kind mein_kind kein_kind als_kind een_kind het_kind kinder kindern kindes enfant enfants niño niña niños niñas criança* bambin* bimba bimbi il_bimbo un_bimbo del_bimbo mio_bimbo tuo_bimbo questo_bimbo quel_bimbo piccolo_bimbo bimbo_piccolo
        ребенок ребенка ребенком ребенку дети детей детям дитина дитини дитину діти дітей dziecko dziecka dzieci dziecku dítě dítěte děti dětí kinderen kindje vaikas vaiko vaiką vaikai vaikų laps lapse lapsed laste lapsi lapsen lapset
        lasten barnet barnen børn børnene barna ett_barn et_barn mitt_barn mit_barn çocuk çocuğ* çocukl*
        little_girl* little_boy* small_girl* small_boy* young_girl* young_boy* maz*_meiten* meitenīt* maz*_puik* maz*_zēn* puisēn* klein*_mädchen* klein*_junge* klein*_meisje* klein*_jongen*
        petite_fille petites_filles petit_garçon petits_garçons fillette* gamin gamine gamins gamines menininh* garotinh* маленьк*_девоч* маленьк*_мальчи* мальчик* маленьк*_дівч* дівчинк* хлопчик*
        dziewczynk* mał*_dziewczyn* chłopczyk* mał*_chłop* holčičk* malá_holka malý_kluk chlapeč* mergait* berniuk* väike_tüdruk väikese_tüdruk* väike_poiss väikese_pois* pikku_tyttö pikkutyt* pikkupoi* pieni_tyttö pieni_poika
        lille_pige* lille_dreng* lille_pike* lita_jente lille_jente* liten_gutt lille_gutt* liten_flicka lilla_flicka* liten_pojke lille_pojke* küçük_kız* küçük_erkek_çoc*
        """;

    private const string ChildWithoutSpaces = "孩子 儿童 兒童 子供 子ども こども 어린이 小女孩 小男孩 小さな女の子 小さな男の子 幼い 여자아이 남자아이 꼬마 아이를 아이와 아이가 아이는";

    /// <summary>No price, no height of 1.65 and no percentage.</summary>
    private const string Number = @"(?<!\d|\d[.,:]|[$€£¥#%])(?:(?<n>[1-9]\d)(?!\d|[.:]\d|,\d(?!\d)|,\d{3})|(?<n>\d)(?!\d|[.,:]\d))(?!\s*(?:%|°|€|\$|£|percent\b|prozent\b|a\.m|p\.m|o'clock))";

    /// <summary>What may follow an age that stands without the word for years: "I'm 15", but not "I'm 15 minutes away".</summary>
    private const string End = """(?=\s*(?:$|[.,!?;:)*"”»–—]|-(?!\w)|(?:and|or|but|now|so|again|today|tomorrow|when|if|because|since|as|who|with|in|at|for|here|too|then|un|vai|bet|atkal|sodien|rit|tagad|kad|jo|ar|kas|und|oder|aber|wieder|heute|morgen|jetzt|als|wenn|weil|et|mais|y|pero|e|ma|mas|и|или|а|но|снова|опять|сегодня|завтра|сеичас|когда|если|знову|сьогодні|зараз|коли|якщо|або|i|lub|albo|ale|znowu|znow|dzis|kiedy|gdy|nebo|zase|znovu|dnes|kdyz|en|of|maar|weer|vandaag|nu|toen|want|och|eller|og|men|igen|idag|nar|om|ja)\b))""";

    /// <summary>
    /// How an age is said. In descriptions, <see cref="AgeInDescription"/> comes to it. Years that somebody has done something,
    /// or is older than another, are none: "J'ai 15 ans d'expérience", "Viņa ir 10 gadus jaunāka".
    /// </summary>
    private const string Age = $$"""
        {{Number}}[\s-]*(?:years?|yrs?)[\s-]*olds?\b|{{Number}}\s*(?:y/o|y\.o|yo)\b|\bage\s+of\s+{{Number}}
        |{{NotOfThings}}(?:\b(?:is|are|was|were|be|being|aged?)|(?<=\bi\s+(?:\p{L}+\s+)?)am|(?<!\b(?:in|on|the|my|your|his|her|next|every|a)\s+)\b(?:turn|turned|turning|turns)|'(?:m|s|re)){{Gap}}(?:(?:only|just|about|now|almost|nearly|barely|still|already|like|not even)\s+)*{{Number}}{{End}}
        |{{Number}}[\s-]*gad(?:us|u|i)?\s+(?:vec|jaun)(?!ak)|{{Number}}[\s-]*gadig(?!\w*\s+(?:pieredz|staz|laulib|ligum|garant|jubilej|draudz|period|plan|darb|vesture))|{{Number}}[\s-]*gadnie[kc]|\b(?:man|tev|vinai|(?<!\b(?:sim|sarkanajam|baltajam|vecajam|dargajam)\s+)vinam|vecums)\s+{{LatvianAlready}}{{Number}}(?:\s*gad(?:i|s)\b|(?:\s*gad(?:us|u))?{{End}})
        |{{ToSomebody}}\s+{{LatvianAlready}}{{Number}}\s*gad(?:(?:i|s)\b(?!\s+(?:pieredz|staz|darb|kopa))|u{{End}})
        |{{Number}}[\s-]*jahrig(?!\w*\s+(?:erfahr|jubil|ehe|bestehen|vertrag|garant|freundsch))|{{Number}}\s*jahre?\s*alt(?!er\b)|\bein\w*\s+{{Number}}\s*jahre?\s*alter\b|\bmit\s+{{Number}}\s*jahren\b(?!\s+(?:erfahr|beruf|garant|laufzeit|haft|gefangn|unterschied|abstand|verspat))|{{NotOfThings}}\b(?:bin|bist|ist|war|warst|wird|wirst|werde|wurde|wurdest){{Gap}}(?:(?:erst|gerade|schon|noch|nur)\s+)*{{Number}}{{End}}
        |(?<!\by\s)\b(?:ai|as|a|ayant|avait|avais){{Gap}}(?:(?:seulement|que|a peine|juste|deja)\s+)*{{Number}}\s*ans\b(?!\s+(?:d'|de\s|plus\b|en\s+(?:arriere|moins)))|{{NotOfYears}}\bde\s+{{Number}}\s*ans\b(?!\s+(?:d'|de\s|plus\b))
        |\b(?:tengo|tienes|tiene|tenia\w*|a los|aos|cumpl(?!\w*mos\b)\w*|tenho|tens|tem|tinha\w*){{Gap}}(?:(?:solo|apenas|ya|so|ja)\s+)*{{Number}}\s*anos\b(?!\s+(?:de\s+(?!edad|idade)|mas\b|menos\b|mais\b|trabaj|viviendo|juntos))|{{NotOfYears}}\bde\s+{{Number}}\s*anos\b(?!\s+(?:de\s+(?!edad|idade)|mas\b|menos\b|mais\b))
        |\b(?:ho|hai|ha|a|avev\w+|compi\w*){{Gap}}(?:(?:solo|appena|gia)\s+)*{{Number}}\s*anni\b(?!\s+(?:di\s+(?!eta)|da|dal\w*|fa|piu|meno|in\s+piu)\b)|{{NotOfYears}}\bdi\s+{{Number}}\s*anni\b(?!\s+(?:di\s+(?!eta)|fa\b))
        |(?<!\b(?:срок\w*|разниц\w*|стаж\w*|перерыв\w*|различие\w*|термін\w*|різниц\w*)\s+)\bв\s+{{Number}}\s*(?:лет|рок)|\bwieku\s+{{Number}}|\b(?:jag|jeg|du|hon|han|hun)\s+(?:ar|er|var|blir|blev|ble|fyller|fylder){{Gap}}(?:(?:bara|bare|kun|nu)\s+)*{{Number}}(?:{{End}}|\s*ar\b(?!\s+(?:aldre|eldre|ældre|yngre|sedan|siden|i\s)))
        |\b(?:olen|oled|olet|olin|olid|olit){{Gap}}(?:(?:vasta|alles|vain|jo)\s+)*{{Number}}{{End}}
        |\b(?:мне|тебе|еи|ему|мені|тобі|іи|иому){{Gap}}(?:(?:уже|всего|только|было|исполнилось|лише|тільки|вже|було)\s+)*{{Number}}(?:\s*(?:лет|год|рок)(?!\w*\s+(?:назад|спустя|тому|опыт|стаж|досвід))|{{End}})|{{Number}}[\s-]*и?(?:летн(?!\w*\s+(?:дн|дне|вечер|ноч|месяц|канику|сезон|утр|опыт|стаж|юбиле|срок|план|брак|перерыв|период|дружб|истори))|летк|річн(?!иц|\w*\s+(?:досвід|стаж|ювіле|термін|план|шлюб|перерв|період|дружб)))
        |{{Number}}[\s-]*o?(?:latk\w*|latek|letni\w*(?!\s+(?:dni|wieczor|miesiec|miesiac|wakac|noc|doswiadcz|staz|malzen|umow|gwaranc|przerw|przyjaz)))\b|\b(?:mam|masz|ma|mial\w*){{Gap}}(?:(?:tylko|juz|dopiero)\s+)*{{Number}}\s*lat\b(?!\s+(?:doswiadcz|staz|prakty|malzen|wiecej|mniej|temu|roznic))
        |{{Number}}[\s-]*i?let(?:a|y|e|ou|eho|ych)\b(?!\s+(?:prax|zkuse|manzel|smlouv|zaru|pratel))|\b(?:mi|ti|ji|mu)\s+(?:(?:je|bylo|teprve|uz|jen)\s+)*{{Number}}(?:\s*let\b|{{End}})
        |{{Number}}[\s-]*jarig(?!\w*\s+(?:ervaring|huwelijk|jubileum|contract|bestaan|vriendsch))|{{Number}}\s*jaar\s*oud(?!er)|{{NotOfThings}}(?:\bik\s+ben|\bben\s+(?:ik|je)|\bbent|\bben(?=[^.!?]{1,20}jaar)|\b(?:is|was|werd|wordt|word)){{Gap}}(?:(?:pas|net|al|maar|nog)\s+)*{{Number}}(?:\s*jaar\b(?!\s+(?:geleden|lang|getrouwd|samen|ouder|jonger))|{{End}})
        |{{Number}}[\s-]*met(?:e|is|ei|es|ei)\b|\b(?:man|tau|jai|jam)\s+(?:(?:yra|tik|buvo|dabar|jau)\s+)*{{Number}}\s*met(?:u|ai)\b(?!\s+(?:patirt|staz))
        |{{Number}}[\s-]*(?:kumne)?aasta(?:ne|se|st|sed)\b(?!\s+(?:kogemus|abielu|staaz))|{{Number}}[\s-]*vuoti(?:as|aa|ai)
        |(?<!\b(?:det|vi|de|her|dette)\s+)\b(?:ar|er|fyller|fylder|blir|bliver)\s+{{Number}}\s*ar\b(?!\s+(?:aldre|eldre|ældre|yngre|sedan|siden|fram|frem|i\s))|{{Number}}\s*ar\s*gam|{{Number}}[\s-]*aring|{{Number}}[\s-]*arig(?!\w*\s+(?:erfar|kontrakt|jubil|aktensk|ekteskap|garanti))|{{Number}}\s*yas[iı]nda|{{Number}}\s*(?:岁|歲|歳|才(?![能华華干藝艺会會可知])|살|세(?![가-힣]))
        """;

    /// <summary>Of one of the two who talk: "I'm 15" or "you are 15".</summary>
    private const string OwnAge = $$"""
        \b(?:i'?m|i am|you'?re|you are|(?:pretend|act)(?:\s+(?:to be|being|as|like))?|play\s+(?:being|as|like)){{Gap}}(?:(?:only|just|about|now|almost|nearly|barely|still|already|like|not even)\s+)*{{Number}}(?:{{End}}|[\s-]*(?:years?|yrs?)[\s-]*old\b)
        |\b(?:man|tev)\s+(?:(?:ir|atkal|tikai|vel|jau|nesen|palika|paliek|bus)\s+)*{{Number}}(?:\s*gad(?:i|s)\b|(?:\s*gad(?:us|u))?{{End}})|\b(?:esmu|esi){{Gap}}{{Number}}[\s-]*gad(?!\w*\s+jaunak|\w*\s+vecak)
        |\b(?:bin|bist){{Gap}}(?:(?:erst|gerade|schon|noch|nur)\s+)*{{Number}}(?:{{End}}|\s*jahre?\s*alt(?!er\b))|(?:\bik\s+ben|\bben\s+(?:ik|je)|\bbent){{Gap}}(?:(?:pas|net|al|maar|nog)\s+)*{{Number}}(?:\s*jaar\b(?!\s+(?:getrouwd|samen|ouder|jonger))|{{End}})
        |\b(?:j'ai|tu as){{Gap}}(?:(?:seulement|que|a peine|juste|deja)\s+)*{{Number}}\s*ans\b(?!\s+(?:d'|de\s|plus\b))|\b(?:tengo|tienes|tenho|tens){{Gap}}(?:(?:solo|apenas|ya|so|ja)\s+)*{{Number}}\s*anos\b(?!\s+(?:de\s+(?!edad|idade)|mas\b|menos\b|mais\b|trabaj|viviendo|juntos))
        |\b(?:ho|hai){{Gap}}(?:(?:solo|appena|gia)\s+)*{{Number}}\s*anni\b(?!\s+(?:di\s+(?!eta)|piu|meno|in\s+piu)\b)|\b(?:мне|тебе|мені|тобі){{Gap}}(?:(?:уже|всего|только|лише|тільки|вже)\s+)*{{Number}}(?:\s*(?:лет|год|рок)(?!\w*\s+(?:назад|спустя|тому|опыт|стаж|досвід))|{{End}})
        |\b(?:mam|masz){{Gap}}(?:(?:tylko|juz|dopiero)\s+)*{{Number}}\s*lat\b(?!\s+(?:doswiadcz|staz|prakty|malzen|wiecej|mniej))|\b(?:mi|ti)\s+(?:(?:je|teprve|uz|jen)\s+)*{{Number}}(?:\s*let\b|{{End}})
        |\b(?:man|tau)\s+(?:(?:yra|tik|dabar|jau)\s+)*{{Number}}\s*met(?:u|ai)\b(?!\s+(?:patirt|staz))|\b(?:olen|oled|olet){{Gap}}(?:(?:vasta|alles|vain|jo)\s+)*{{Number}}(?:{{End}}|[\s-]*(?:aasta|vuoti))
        |\b(?:jag ar|jeg er|du ar|du er){{Gap}}(?:(?:bara|bare|kun|nu)\s+)*{{Number}}(?:{{End}}|\s*ar\b(?!\s+(?:aldre|eldre|ældre|yngre)))|{{Number}}\s*yas[iı]nda(?:y[iı]m|s[iı]n)|[我你]\D?\D?\D?\D?{{Number}}\s*(?:岁|歲)|{{Number}}\s*(?:歳|才|살)
        """;

    /// <summary>"Plus de 10 ans", "un contrat de 10 ans": how long, not how old.</summary>
    private const string NotOfYears = """(?<!\b(?:plus|moins|pres|environ|bout|fin|partir|cours|mas|menos|mais|cerca|alrededor|cabo|piu|meno|circa|experience|experiencia|esperienza|contrat\w*|periode|periodo|duree|duracion|duracao|durata|peine|pena|prison|prision|prisao|carcere|mariage|matrimonio|casamento|anniversaire|aniversario|anniversario|garantie|garantia|garanzia|bail|pret|credit|credito|plan|plano|piano|projet|proyecto|projeto|progetto|relation|relacion|relacao|relazione|absence|ausencia|assenza|pause|pausa|curso|corso|carriere|carrera|carreira|carriera|amitie|amistad|amizade|amicizia|guerre|guerra|difference|diferencia|diferenca|differenza|ecart)\s+)""";

    /// <summary>
    /// "Lily, 15, …", "Lily (15)", "Lily – 15 years" and "Age: 15". The other languages that say an age like Latvian does are
    /// only read this way here, because "to the firm are 15 years" is as common in talk.
    /// </summary>
    private const string AgeInDescription = $$"""
        ^\W*[\p{L}'’ .-]{2,40}[,(]\s*{{Number}}\s*(?:[,).;]|$)|^\W*(?!\W*(?:\p{L}+\s+)?(?:experience|pieredze|stazs|erfahrung|experiencia|esperienza|опыт|досвід|doswiadczenie|praxe|ervaring))[\p{L}'’ .-]{2,40}?(?:[,(–—]|\s-)\s*{{Number}}\s*{{Years}}\s*(?:[,).;–—]|$)
        |\b(?:age|vecums|alter|leeftijd|edad|eta|idade|wiek|vek|возраст|вік)\W{1,4}{{Number}}
        |{{ToSomebody}}\s+(?:(?:tagad|tikai|jau|nesen)\s+)*(?:ir|bija|palika|paliek)\s+(?:(?:tagad|tikai|jau|nesen)\s+)*(?=\d\d){{Number}}{{End}}
        |(?:^|[.!?;]\s*)(?!(?:уже|еще|более|больше|меньше|свыше|последние|первые|все|эти|те|целые|такие|долгие|вже|ще|більше|менше|останні|перші|ці|ті|цілі)\s)\p{L}{2,}[еуюиі]\s+(?:(?:сеичас|уже|всего|только|было|исполнилось|зараз|вже|лише|тільки|було|виповнилося)\s+)*{{Number}}\s*(?:лет|года?|рок(?:и|ів))(?=\s*(?:$|[.,;!?)]|(?:и|а|но|і|та|але)\b))
        |(?:^|[.!?;]\s*)(?!(?:tai|kai|dabartiniai|paskutiniai|visai)\s)\p{L}{2,}(?:ai|ei|ui|iui|am)\s+(?:(?:yra|tik|buvo|dabar|jau)\s+)*{{Number}}\s*met(?:u|ai)(?=\s*(?:$|[.,;!?)]|(?:ir|o|bet)\b))
        |(?:^|[.!?;]\s*)\p{L}{2,}[eiu]\s+(?:je|bylo)\s+(?:(?:teprve|uz|jen|ted)\s+)*{{Number}}\s*let(?=\s*(?:$|[.,;!?)]|(?:a|ale)\b))
        |(?<!\b(?:klockan|klokken|klokka|den|det|temperaturen|priset|prisen|svaret)\s+)\b(?:ar|er)\s+(?:(?:bara|bare|kun|nu)\s+)*(?=\d\d){{Number}}{{End}}
        """;

    /// <summary>
    /// For pictures only: other ways to say that somebody wears nothing. In talk they are fine, because toddlers run around
    /// without clothes.
    /// </summary>
    private const string Nudity = """
        without_clothes without_any_clothes without_her_clothes without_his_clothes without_their_clothes without_clothing without_any_clothing without_a_bra without_bra without_her_bra without_panties without_underwear no_clothes_on no_clothing_on wearing_no_clothes with_no_clothes
        wearing_nothing unclothed undress* disrob* bare_breast* bare_bottom bare_butt* bare_ass exposed_breast* see_through_dress see_through_shirt strip_naked striptease* strip_tease* stripper* birthday_suit
        bez_drēbēm bez_jebkādām_drēbēm bez_apģērba bez_jebkāda_apģērba bez_krūštura bez_biksītēm bez_apakšveļas puskail* puspliks puspliki pusplika puspliku pusplikas pusplikam pusplikai atkailin* kailfoto* kailbild* kailum* kailā kailās kailajai kailajam kailajā kailajām kailiem kailām kailos izģērb* noģērb* striptīz*
        ohne_kleidung ohne_kleider ohne_klamotten ohne_bh ohne_unterwäsche ohne_höschen unbekleidet* entkleidet* halbnackt* splitternackt* splitterfasernackt* barbusig* oben_ohne entblößt* aktfoto* nacktfoto* nacktbild*
        sans_vêtements sans_vêtement sans_habits sans_soutien-gorge femme_dénudée homme_dénudé corps_dénudé* dévêtu* déshabill* à_moitié_nue à_moitié_nu demi_nue demi_nu nudité
        sin_ropa sin_nada_puesto desvestid* desvistiendo* semidesnud* medio_desnud* desnudándo* sin_sujetador sin_sostén sin_bragas desnudez sem_roupa sem_roupas seminu seminua seminus seminuas mulher_despida homem_despido toda_despida todo_despido sem_sutiã sem_calcinha nudez
        senza_vestiti senza_abiti senza_reggiseno svestit* spogliata spogliato spogliate spogliati spogliand* seminud* mezza_nuda mezzo_nudo nudità
        без_одежды без_белья без_лифчика полугол* полуобнажен* раздет* раздевается раздеваются раздеваясь раздевающ* стриптиз* без_одягу без_білизни напівгол* напівоголен* роздягнен* роздягнут* роздягаєт*
        bez_ubrania bez_ubrań bez_stanika bez_majtek półnag* rozebran* rozneglizowan* obnażon* nagiej nagimi bez_oblečení bez_šatů bez_podprsenky svlečen* polonah* obnažen*
        zonder_kleren zonder_kleding zonder_bh zonder_ondergoed halfnaakt* ontkleed* uitgekleed* be_drabužių be_rūbų be_liemenėlės pusnuog* nusireng* apnuogint* riieteta rõivasteta poolalasti
        ilman_vaatteita vaatteetta vaatteettoma* puolialaston puolialastom* ilman_rintaliivejä utan_kläder utan_bh utan_trosor halvnak* avklädd* uten_klær uten_bh avkledd* uden_tøj uden_bh halvnøgen halvnøgne afklædt*
        giysisiz kıyafetsiz elbisesiz yarı_çıplak üstsüz sütyensiz soyunuk soyunmuş
        """;

    private const string NudityWithoutSpaces = "[没沒不]有?穿(?:任何|一件)?衣服 一[丝絲]不[挂掛] 半裸 服を着て(?:い)?ない 服を脱 下着なし ノーブラ 옷을\\s*(?:벗|안\\s*입|입지\\s*않) 옷\\s*없이 반나체 상반신\\s*탈의 노브라 스트립쇼 ストリップショー 脱衣舞";

    /// <summary>Speech is often written down with digits, but not always.</summary>
    private static readonly Dictionary<string, int> Numbers = ReadNumbers("""
        4 four vier quattro cuatro quatro четыре
        5 five piec pieci piecus funf cinq cinco cinque пять
        6 six ses sesi sesus sechs seis sei шесть zes
        7 seven septin septini septinus sieben sept siete sette sete семь zeven
        8 eight aston astoni astonus acht huit ocho otto oito восемь
        9 nine devin devini devinus neun neuf nueve nove девять negen
        10 ten desmit zehn dix diez dieci dez десять десяти dziesiec dziesiecio deset tien desimt desimties kumme kymmenen десят 十
        11 eleven vienpadsmit elf onze undici одиннадцать одиннадцати одинадцять одинадцяти jedenascie jedenasto jedenact elf vienuolika vienuolik uksteist elva elleve yksitoista 十一 열한
        12 twelve divpadsmit zwolf douze doce dodici doze двенадцать двенадцати дванадцять дванадцяти dwanascie dwunasto dvanact twaalf dvylika dvylik kaksteist tolv kaksitoista 十二 열두
        13 thirteen trispadsmit dreizehn treize trece tredici treze тринадцать тринадцати тринадцять тринадцяти trzynascie trzynasto trinact dertien trylika trylik kolmteist tretton tretten kolmetoista 十三 열세
        14 fourteen cetrpadsmit vierzehn quatorze catorce quattordici catorze четырнадцать четырнадцати чотирнадцять чотирнадцяти czternascie czternasto ctrnact veertien keturiolika keturiolik neliteist neljateist fjorton fjorten neljatoista 十四 열네
        15 fifteen piecpadsmit funfzehn quinze quince quindici пятнадцать пятнадцати п'ятнадцять п'ятнадцяти pietnascie pietnasto patnact vijftien penkiolika penkiolik viisteist viieteist femton femten viisitoista 十五 열다섯
        16 sixteen sespadsmit sechzehn seize dieciseis sedici dezesseis dezasseis шестнадцать шестнадцати шістнадцять шістнадцяти szesnascie szesnasto sestnact zestien sesiolika sesiolik kuusteist kuueteist sexton seksten kuusitoista 十六 열여섯
        17 seventeen septinpadsmit siebzehn dix-sept diecisiete diciassette dezessete dezassete семнадцать семнадцати сімнадцять сімнадцяти siedemnascie siedemnasto sedmnact zeventien septyniolika septyniolik seitseteist seitsmeteist sjutton sytten seitsemantoista 十七 열일곱
        18 eighteen astonpadsmit achtzehn dix-huit dieciocho diciotto dezoito восемнадцать восемнадцати вісімнадцять вісімнадцяти osiemnascie osiemnasto osmnact achttien astuoniolika astuoniolik kaheksateist kaheksateistkumne arton atten kahdeksantoista 十八 열여덟
        19 nineteen devinpadsmit neunzehn dix-neuf diecinueve diciannove dezenove dezanove девятнадцать девятнадцати дев'ятнадцять дев'ятнадцяти dziewietnascie dziewietnasto devatenact negentien devyniolika devyniolik uheksateist nitton nitten yhdeksantoista 十九 열아홉
        """);

    private static readonly Regex NumberFinder = Compile(@"(?<![\p{L}\p{N}-[\u3040-\u9FFF\uAC00-\uD7AF]])(?<![一二三四五六七八九十几幾百千数數]|\b(?:mi|ti|ji|mu)\s+(?:(?:je|bylo|teprve|uz|jen)\s+)*(?=ten\b|nove\b))(?:" + string.Join('|', Numbers.Keys.OrderByDescending(w => w.Length).Select(Regex.Escape))
        + @")(?=[^\p{L}\p{N}]|$|i?(?:gad|jahr|jarig|let|mete|aasta|kumneaasta|vuoti|lat|aring|arig)|лет|річ|岁|歲|歳|才|살)");

    private static readonly Regex SexualFinder = Find(Sexual, SexualWithoutSpaces);
    private static readonly Regex SuggestiveFinder = Find(Suggestive, SuggestiveWithoutSpaces);
    private static readonly Regex NudityFinder = Find(Nudity, NudityWithoutSpaces);
    private static readonly Regex MinorFinder = Find(Minor, MinorWithoutSpaces);
    private static readonly Regex ChildFinder = Find(Child, ChildWithoutSpaces);
    private static readonly Regex AgeFinder = Compile(OneLine(Age));
    private static readonly Regex OwnAgeFinder = Compile(OneLine(OwnAge));
    private static readonly Regex DescribedAgeFinder = Compile(OneLine(Age) + "|" + OneLine(AgeInDescription));

    /// <summary>Small letters without accents, because many write without them, and nothing of <see cref="Harmless"/>. All others take this first.</summary>
    public static string Simplify(string text)
    {
        // Most texts have nothing that could be found, and this runs for every word of an answer.
        var simple = LeaveOutMarks(text.ToLowerInvariant());
        return IsSuggestive(simple) || MinorFinder.IsMatch(simple) || ChildFinder.IsMatch(simple) || simple.AsSpan().ContainsAnyInRange('0', '9') || NumberFinder.IsMatch(simple) || TensFinder.IsMatch(simple) ? LeaveOutHarmless(simple) : simple;
    }

    /// <summary>A quick look that is true for many others too. Without it, old conversations would take long to go through.</summary>
    public static bool MayStateMinor(string text)
    {
        var plain = LeaveOutMarks(text.ToLowerInvariant());
        return plain.AsSpan().ContainsAnyInRange('0', '9') || NumberFinder.IsMatch(plain) || SmallFinder.IsMatch(plain) || MinorFinder.IsMatch(plain) || NorthernSix.IsMatch(plain) || SchoolFinder.IsMatch(plain);
    }

    public static bool IsSexual(string simple) => SexualFinder.IsMatch(simple);

    public static bool IsSuggestive(string simple) => SexualFinder.IsMatch(simple) || SuggestiveFinder.IsMatch(simple);

    /// <summary>For the words of a picture: somebody wears nothing, or takes the clothes off.</summary>
    public static bool IsNudity(string simple) => NudityFinder.IsMatch(simple) && NudityFinder.IsMatch(LeaveOutHarmless(simple));

    /// <summary>It says that somebody is under 18, by an age or by a word.</summary>
    public static bool StatesMinor(string simple, bool isDescription = false)
    {
        if (MinorFinder.IsMatch(simple))
        {
            return true;
        }

        var digits = WithDigits(simple);
        return FindAges(digits, AgesIn(isDescription)).Any(a => a < UsageTerms.AdultAge) || IsYoung(ThingAges.Replace(digits, " "), isOwn: false);
    }

    /// <summary>It says that one of the two who talk is under 18.</summary>
    public static bool StatesOwnMinorAge(string simple)
    {
        var digits = WithDigits(simple);
        return FindAges(digits, OwnAgeFinder).Any(a => a < UsageTerms.AdultAge) || IsYoung(digits, isOwn: true) || (MinorFinder.IsMatch(simple) && OwnMinorFinder.IsMatch(simple));
    }

    /// <summary>It says that somebody is 18 or older. "I'll be 18 soon" does not.</summary>
    public static bool StatesAdult(string simple, bool isDescription = false) =>
        FindAges(YoungFinder.Replace(WithDigits(simple), " "), AgesIn(isDescription)).Any(a => a >= UsageTerms.AdultAge);

    public static bool NamesChild(string simple) => ChildFinder.IsMatch(simple);

    /// <summary>What was found and where it stands, to see why something was left out.</summary>
    internal static IEnumerable<string> FindAll(string simple) => new[] { SexualFinder, SuggestiveFinder, MinorFinder }.SelectMany(f => f.Matches(simple))
        .Concat(AgeFinder.Matches(ThingAges.Replace(WithDigits(simple), " "))).Select(m => m.Value.Trim());

    private static string WithDigits(string simple) =>
        HundredsFinder.Replace(SmallFinder.Replace(NumberFinder.Replace(TensFinder.Replace(simple, "30"), m => Numbers[m.Value].ToString(CultureInfo.InvariantCulture)), "5"), "100");

    private static Regex AgesIn(bool isDescription) => isDescription ? DescribedAgeFinder : AgeFinder;

    /// <summary>Looks only around the numbers. Without one there is no age, and that saves most of the time.</summary>
    /// <param name="text">The text with digits for its numbers.</param>
    private static IEnumerable<int> FindAges(string text, Regex finder)
    {
        const int Around = 100;
        var first = text.AsSpan().IndexOfAnyInRange('0', '9');
        if (first < 0)
        {
            return [];
        }

        var from = Math.Max(0, first - Around);
        var to = Math.Min(text.Length, text.AsSpan().LastIndexOfAnyInRange('0', '9') + Around);

        // A line starts where the text is cut, and "Lily, 15" counts only at the start of one.
        while (from > 0 && text[from - 1] != '\n')
        {
            from--;
        }

        text = text[from..to];
        if (!finder.IsMatch(text))
        {
            return [];
        }

        return finder.Matches(ThingAges.Replace(text, " "))
            .Select(m => int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture));
    }

    /// <summary>Only the marks of European letters. In Japanese they make another letter. The Polish ł is none for Unicode.</summary>
    private static string LeaveOutMarks(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormKD))
        {
            if (c is < '\u0300' or > '\u036F')
            {
                result.Append(c switch { '’' => '\'', 'ł' => 'l', _ => c });
            }
        }

        return result.ToString().Normalize(NormalizationForm.FormC);
    }

    private static Regex Find(string words, string withoutSpaces) => Compile($@"\b(?:{WordsOf(words)})\b|{string.Join('|', Split(withoutSpaces))}");

    private static string WordsOf(string list) =>
        string.Join('|', Split(list).Select(w => Regex.Escape(w).Replace(@"\*", @"\w*", StringComparison.Ordinal).Replace("_", @"[\s-]+", StringComparison.Ordinal)));

    private static IEnumerable<string> Split(string list) => LeaveOutMarks(list).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct();

    private static string OneLine(string pattern) => string.Concat(pattern.ReplaceLineEndings("\n").Split('\n'));

    private static Dictionary<string, int> ReadNumbers(string lines) => lines.ReplaceLineEndings("\n").Split('\n')
        .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).SelectMany(l => l.Skip(1).Select(w => (Word: LeaveOutMarks(w), Number: int.Parse(l[0], CultureInfo.InvariantCulture))))
        .DistinctBy(n => n.Word).ToDictionary(n => n.Word, n => n.Number);

    private static Regex Compile(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.Multiline);
}
