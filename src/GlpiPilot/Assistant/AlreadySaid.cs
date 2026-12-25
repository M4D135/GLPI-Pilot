using System.Text.RegularExpressions;

namespace GlpiPilot.Assistant;

/// <summary>What a message already says, so that an answer does not end by asking it again: « le câble est-il branché ? » under « le câble est branché » tells the
/// person that nobody read them. Only the words of the message settle a question. When in doubt, it is asked.</summary>
internal sealed class AlreadySaid
{
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private const string Days = "lundi|mardi|mercredi|jeudi|vendredi|samedi|dimanche", Months = "janvier|fevrier|mars|avril|mai|juin|juillet|aout|septembre|octobre|novembre|decembre";
    private const string People = "personnes?|collegues?|postes?|utilisateurs?|agents?|pc|ordinateurs?";

    /// <summary>What is asked most often, and the words with which a message tells it by itself. Read on a plain text: lower case, no accent.</summary>
    private static readonly Regex
        AsksWho = new(@"\bautres? (?:" + People + @"|bureaux)\b|\bcollegues?\b|\bvoisins?\b|\bplusieurs (?:" + People + @")\b|\btout le (?:monde|service|bureau|site|batiment)\b|\btoute l'(?:equipe|entreprise)\b"
            + @"|\btous les (?:" + People + @")\b|\bseule?s? (?:a|concerne|touche|dans)\b|\b(?:seulement|uniquement) (?:vous|votre|ce)\b|\bun seul (?:poste|utilisateur|agent)\b|\bspecifique a (?:ce|votre)\b|\bcombien de (?:" + People + @")\b", Options),
        TellsWho = new(@"\btout le (?:monde|service|bureau|site|batiment|etage|plateau|groupe|couloir)\b|\btoute l'(?:equipe|entreprise|agence)\b|\btoute la (?:salle|direction|boite)\b|\btous les (?:" + People + @"|autres)\b|\baucun (?:poste|pc|collegue|utilisateur|agent)\b"
            + @"|\b(?:mes|nos|les|des|plusieurs|deux|trois|quatre|d'autres|\d+) (?:autres )?(?:collegues|voisins|utilisateurs|agents|personnes|postes)\b.{0,40}\b(?:aussi|pareil|meme|pas|plus|marche\w*|ca va|normal\w*|ont|sont|n'ont|touches?|bloques?|concernes?)\b"
            + @"|\b(?:chez|pour) (?:mes|les|mon|ma|nos|tous|toutes) (?:les )?(?:collegues?|voisine?s?|autres)\b|\b(?:mon|ma) (?:collegue|voisine?)\b.{0,30}\b(?:aussi|pareil|a l[ea]s? memes?|meme (?:probleme|souci|erreur|chose)|n'a (?:pas|aucun)|ca marche|y arrive|marche)\b"
            + @"|\b(?:je suis (?:le |la )?|moi )seule?\b|\b(?:seulement|uniquement|juste) (?:chez |sur |pour )?(?:moi|mon (?:poste|pc|ordinateur|compte|telephone)|ce poste)\b|\bque (?:moi\b|(?:chez|sur|pour) (?:moi|mon|ce)\b)"
            + @"|\b(?:nous sommes|on est) (?:tous|plusieurs|\d+)\b|\bun seul (?:poste|utilisateur|agent)\b|\bpersonne (?:n'|ne |dans|d'autre)|\bles autres (?:\w+ )?(?:marchent|fonctionnent|y arrivent|n'ont|\w+ent (?:bien|normalement|encore|aussi))\b", Options),
        AsksSince = new(@"\bdepuis (?:quand|combien)\b(?: de temps)?|\ba partir de quand\b|\bquel(?:le)? (?:jour|date)\b", Options),
        TellsSince = new(@"\bdepuis (?:hier|avant-hier|ce|cette|que|notre|midi|tout a l'heure|peu|longtemps|toujours|quelques|plusieurs|une?\b|deux|trois|quatre|cinq|dix|\d|" + Days + "|" + Months + @"|les? (?:" + Days + @")|mon (?:retour|arrivee)"
            + @"|la (?:semaine|mise|migration|derniere|rentree|maj|coupure|panne|reprise|reunion)|le (?:\d|debut|changement|retour|week|demenagement|dernier|matin|passage|remplacement|redemarrage)|l'(?:installation|arrivee|ajout|update|orage|ouverture))"
            + @"|\b(?:ce matin|cet apres-midi|cette nuit|cette semaine|hier|avant-hier|aujourd'hui|a l'instant|tout a l'heure|la semaine derniere|il y a (?:\d+|une?|deux|trois|quelques|peu)|(?:cela|ca) fait (?:\d+|une?|deux|trois|quatre|cinq|quelques|plusieurs|bien|longtemps)|" + Days + @")\b", Options),
        AsksWhen = new(@"(?<!depuis )(?<!partir de )\bquand (?:est-ce qu[e']|cela|ca|c'|ce|le|la|l'|les|avez)|\ba quel(?:le)? (?:moment|heure)\b|\bquel(?:le)? (?:heure|moment)\b", Options),
        TellsWhen = new(@"\b(?:a )?chaque \w+|\bau (?:demarrage|reveil|bout d)|\btoutes les \w+|\btous les (?:matins|jours|soirs|" + Days + @")|(?<!reunion )(?<!rendez-vous )(?<!rdv )(?<!visio )(?<!formation )\b(?:vers|a) \d{1,2} ?(?:h|heures?)\b"
            + @"|\b(?:quand|lorsque|des que|au moment ou) (?:je|on|il|elle|nous|le|la|les)\b|\b(?:lorsqu|des qu|quand j)'", Options),
        AsksShown = new(@"\b(?:un|une|aucun) (?:message|code|texte|erreur)\b.{0,40}\b(?:affiche\w*|apparait|voyez|donne|dit|indique)|\bquel(?:le)?s? (?:message|code|erreur)s?\b|\bquels? (?:est|sont) (?:le|l'|les) ?(?:message|code|erreur|texte|numero d'erreur)|\bque (?:dit|disent|voyez)|\b(?:message|code) (?:d'erreur )?(?:exact|precis|affiche)", Options),
        TellsShown = new(@"\b0x[0-9a-f]{4,}\b|\berr_\w+|\b(?:erreur|error|codes?)(?: d'erreur| http| stop| affiche| est)* ?:? ?(?:[a-z]{1,4}-?)?\d{2,}\b|""[^""]*\w{2} \w{2}[^""]*""|(?<![a-z])'[^']*\w{2} \w{2}[^']*'(?![a-z])|\b(?:aucun|pas de|sans|pas d') ?(?:message|code|erreur)"
            + @"|\bmessages? (?:qui |me |nous )?(?:dit|disant|indique|indiquant|affiche|est)\b|\b(?:ca|il|elle|ecran|copieur|imprimante|application|logiciel|page|pc|poste|teams|outlook|excel|windows) (?:me |m'|nous )?(?:affiche|dit|indique|marque)\b"
            // « Il affiche un message d'erreur » does not say which one.
            + @"(?! (?:quelque chose|n'importe|rien|bien|(?:(?:un|une|des|le|les|ce|cette|toujours|encore|plein de) )*(?:messages?|erreurs?|codes?|trucs?)(?: d'erreurs?| bizarres?| etranges?| inconnue?s?)*(?: (?:et|quand|a|au|depuis|mais|lorsque|en|sur|dans|pour|des)\b| *[.,;!?]| *$)))", Options),
        AsksModel = new(@"\bquel(?:le)?s? (?:est |sont )?(?:le |la |les |votre |l')?(?:modele|marque|reference)\b|\bmodele exact\b", Options),
        TellsModel = new(@"\b(?:hp|dell|lenovo|epson|canon|xerox|brother|samsung|iphone|ipad|zebra|ricoh|konica|kyocera|lexmark|jabra|plantronics|poly|logitech|asus|acer|toshiba|surface|thinkpad|latitude|elitebook|probook|optiplex|laserjet|officejet|yealink|cisco|fortinet|honeywell|datalogic)\b", Options);

    // « Je ne sais pas s'il est éteint » tells nothing, nor does what was not looked at.
    private static readonly Regex Doubt = new(@"(?:\b(?:(?:sais|sait|savons) (?:pas|plus)|j'ignore|(?:pas|plus) (?:sure|certaine?|sur (?:que|si|de))|aucune idee|me demande|peut-etre)\b|\bn'ai pas (?:note|verifie|regarde|vu|essaye|teste)\b)[^.;,!?]*", Options);
    // « Ce n'est pas le câble » : named, and put aside.
    private static readonly Regex Denied = new(@"\b(?:c'est pas|ce n'est pas|et non|et pas|au lieu d|plutot que|contrairement a)\b[^.;,!?]*", Options);

    // « Quel câble ? » wants a word that no rule can look for.
    private static readonly Regex Open = new(@"\b(?:quel(?:le)?s?|quand|combien|comment|pourquoi|ou se|qui|lequel|laquelle|qu'|que (?:dit|disent|se passe|voyez|faites))\b", Options);
    private static readonly Regex HowTo = new(@"^(?:(?:bonjour|bonsoir|salut|hello)[ ,.!:]*)?(?:comment (?!se fait)|peut-on |est-il possible |est-ce possible |ou (?:trouver|puis-je|est-ce que je)|(?:quelle est )?la procedure )", Options);
    // « Je voudrais retrouver mes documents » tells no trouble either.
    private static readonly Regex Wish = new(@"\b(?:je (?:voudrais|veux|souhaite\w*|cherche a|cherche comment)|j'aimerais|besoin d'aide pour|pouvez-vous|peux-tu)\b", Options),
        Trouble = new(@"\b(?:erreurs?|problemes?|soucis?|bugs?|impossible|refuse\w*|bloque\w*|plante\w*|fige\w*|panne|lente?s?|coupe\w*|disparu\w*|pourquoi|s'(?:eteint|arrete|ferme|bloque)|pas|plus|rien|aucune?|jamais)\b", Options);
    // « Erreur d'authentification » : something is shown, and its exact words are what helps. « Supprimé par erreur » shows nothing.
    private static readonly Regex Shows = new(@"(?<!\bpar )\berreurs?\b|\b(?:un|le|ce|meme) message (?:qui )?(?:s'affiche|apparait|revient)\b", Options);
    private static readonly Regex Thing = new(@"\b(?:ecran|imprimante|copieur|scanner|clavier|souris|telephone|mobile|portable|tablette|casque|micro|camera|badge|cle|disque|wifi|reseau|vpn|mail|messagerie|agenda|calendrier|dossier"
        + @"|fichier|tableau|document|session|compte|mot de passe|navigateur|site|page)s?\b", Options);
    private static readonly Regex Asking = new(@"\best-ce qu(?:e |')", Options), Or = new(@",? ou (?:bien |plutot |alors |est-ce )?", Options);
    // « Le câble est-il branché » : what is spoken of, the verb, and what is asked of it.
    private static readonly Regex Turned = new(@"^(.*?)\b(\w+?)(?:-t)?-(?:il|elle|ils|elles|on|vous|ce)\b(.*)$", Options);
    // « Aussi sur un autre poste » asks for more than what is told. So does « seulement ».
    private static readonly Regex Further = new(@"\b(?:aussi|egalement|autres?|ailleurs|encore|deja|meme)\b", Options), Only = new(@"\b(?:uniquement|seulement|exclusivement|juste)\b", Options);
    // « Le problème vient-il de l'écran ou du câble ? » : to name the screen that stays black tells no cause.
    private static readonly Regex Cause = new(@"\b(?:vient|viennent|provien\w+|causee?s?|due?s? a|liee?s? a)\b", Options);
    private static readonly HashSet<string> Plain = new("est sont etait a ont reste restent semble semblent parait avez etes sera".Split(' '), StringComparer.Ordinal);
    // Words of any trouble: they settle nothing.
    private static readonly HashSet<string> Loose = Roots("problème panne incident souci cas situation défaut concerner toucher survenir apparaître produire agir arriver provenir venir persister présenter trouver rester continuer bien vraiment actuellement"
        + " physiquement correctement normalement précisément exactement moment façon type genre affecter lier présent afficher message erreur provient vient survient reste poste");
    // Around a date, or around the number of people, these tell of the trouble itself: any other word asks for something else.
    private static readonly HashSet<string> Around = Roots("apparu survenu produit commencer commencé débuter observer constater remarquer rencontrer spécifique généraliser généralisé général limiter limité isoler isolé unique commun également"
        + " bureau service site étage équipe entreprise collègue personne utilisateur agent collaborateur ordinateur temps voyez");
    // Two words for one thing, or the two ends of one state: a message that says one of them answers for both.
    private static readonly Dictionary<string, string> Same = new[]
    {
        "allumer éteindre", "brancher débrancher rebrancher secteur", "connecter déconnecter reconnecter", "ouvrir fermer", "activer désactiver actif inactif", "plein vide saturé rempli", "ancien vieux vieil vieille âgé", "bloquer verrouiller",
        "débloquer déverrouiller", "lent lenteur ralenti rame", "câble filaire ethernet", "rouleau galet", "expiré périmé", "mail courriel messagerie", "télétravail domicile maison", "installer désinstaller", "marcher fonctionner", "portable laptop",
        "grisé gris", "fixe permanent", "clignoter clignotant", "sortir sors", "partir pars"
    }.Select(group => Roots(group).ToList()).SelectMany(roots => roots.Select(root => (root, roots[0]))).DistinctBy(pair => pair.root).ToDictionary(pair => pair.root, pair => pair.Item2, StringComparer.Ordinal);
    private static readonly Regex Word = new(@"[\p{L}\p{N}]+", Options);

    private readonly string _written, _message, _words, _before;
    private readonly HashSet<string> _roots, _held, _asked;
    private readonly Attempts _attempts;

    /// <param name="asked">The question that ended the answer before: it was read, and answered or left aside.</param>
    internal AlreadySaid(string message, Attempts attempts, string asked = "")
    {
        (_written, _message, _attempts, _asked, _before) = (message, Doubt.Replace(Flat(message), " "), attempts, Roots(asked), Flat(asked));
        var held = Denied.Replace(_message, " ");
        (_roots, _held, _words) = (Said(_message), Said(held), Spaced(held));
    }

    private static HashSet<string> Said(string text)
    {
        var roots = Roots(text);
        // « Réinstallé » says that it was installed.
        roots.UnionWith(roots.Where(root => root.Length >= 7 && root.StartsWith("re", StringComparison.Ordinal)).Select(root => root[2..]).ToList());
        return Known(roots);
    }

    private static HashSet<string> Roots(string text) => WordRoots.In(text);
    private static HashSet<string> Known(IEnumerable<string> roots) => roots.Select(root => Same.GetValueOrDefault(root, root)).ToHashSet(StringComparer.Ordinal);
    private static string Flat(string text) => WordRoots.Plain(text).Replace("wi-fi", "wifi", StringComparison.Ordinal).Replace("e-mail", "mail", StringComparison.Ordinal);
    private static string Spaced(string text) => " " + string.Join(' ', Word.Matches(text).Select(word => word.Value)) + " ";

    /// <summary>The message settles this question.</summary>
    internal bool Answers(string question)
    {
        if (Repeats(question)) return true;
        var asked = Asking.Replace(Flat(question).TrimEnd('?', ' '), "");
        var topics = new List<bool>();
        if (AsksWho.IsMatch(asked)) topics.Add((TellsWho.IsMatch(_message) || Before(AsksWho)) && OfTrouble(AsksWho, asked));
        if (AsksSince.IsMatch(asked)) topics.Add((TellsSince.IsMatch(_message) || Before(AsksSince)) && OfTrouble(AsksSince, asked));
        if (AsksWhen.IsMatch(asked)) topics.Add((TellsWhen.IsMatch(_message) || TellsSince.IsMatch(_message)) && OfTrouble(AsksWhen, asked));
        if (AsksShown.IsMatch(asked)) topics.Add(TellsShown.IsMatch(_message) || Before(AsksShown));
        if (AsksModel.IsMatch(asked)) topics.Add(TellsModel.IsMatch(_message));
        if (topics.Count > 0) return topics.TrueForAll(told => told);
        if (Open.IsMatch(asked)) return false;
        var options = Or.Split(asked);
        var turned = Turned.Match(options[0]);
        if (options.Length > 1) return !Further.IsMatch(asked) && !Cause.IsMatch(asked) && Chosen(options, turned);
        return turned.Success && (Done(turned) || !Further.IsMatch(asked) && !Only.IsMatch(asked) && State(turned));
    }

    /// <summary>« Quand avez-vous changé le mot de passe ? » asks for another date than that of the trouble.</summary>
    private bool OfTrouble(Regex topic, string asked)
    {
        var about = Meant(topic.Replace(asked, " "));
        about.ExceptWith(Around);
        return 2 * about.Count(_roots.Contains) >= about.Count;
    }

    private bool Repeats(string question) => _asked.Count > 0 && Roots(question).SetEquals(_asked);

    /// <summary>The answer before asked it of this trouble, alone or with something else.</summary>
    private bool Before(Regex topic) => topic.IsMatch(_before) && (topic == AsksShown || OfTrouble(topic, _before));

    /// <summary>What is worth asking when nothing is known of this problem: only what the message does not tell. Nothing for « comment faire », which tells no
    /// trouble, once the thing is named.</summary>
    internal string Missing()
    {
        if (HowTo.IsMatch(_message) || Wish.IsMatch(_message) && !Trouble.IsMatch(_message)) return Thing.IsMatch(_message) || ExactTerms.Names(_written).Count > 0 ? "" : "Dans quel logiciel, ou sur quel appareil ?";
        var asked = new List<string>();
        if (!TellsShown.IsMatch(_message) && !Before(AsksShown)) asked.Add(Shows.IsMatch(_message) ? "quel est le message exact affiché" : "quel message s’affiche, s’il y en a un");
        if (!TellsSince.IsMatch(_message) && !Before(AsksSince)) asked.Add("depuis quand");
        if (asked.Count < 2 && !TellsWho.IsMatch(_message) && !Before(AsksWho)) asked.Add("d’autres personnes sont-elles touchées");
        return asked.Count == 0 ? "" : char.ToUpperInvariant(asked[0][0]) + string.Join(", et ", asked)[1..] + " ?";
    }

    /// <summary>« En Wi-Fi ou en câble ? » : the message says one, and one only.</summary>
    private bool Chosen(string[] options, Match turned)
    {
        var first = turned.Success && Meant(turned.Groups[3].Value).Count > 0 ? turned.Groups[3].Value : options[0];
        var said = first.Split(',').Where(option => option.Trim().Length > 0).Concat(options.Skip(1)).Where(Says).ToList();
        return said.Count == 1 && !Only.IsMatch(said[0]);
    }

    private static HashSet<string> Meant(string text)
    {
        var roots = Roots(text);
        roots.ExceptWith(Loose);
        return Known(roots);
    }

    private bool Says(string option) => Meant(option) is { Count: > 0 } roots && (roots.IsSubsetOf(_held) || Quotes(option));

    /// <summary>« Toutes les 5 minutes », word for word.</summary>
    private bool Quotes(string option)
    {
        var words = Word.Matches(option).Select(word => word.Value).ToList();
        return Enumerable.Range(0, Math.Max(0, words.Count - 2)).Select(start => words.GetRange(start, 3))
            .Any(run => run.Any(word => word.Any(char.IsDigit) || word.Length > 3 && Roots(word).Count > 0) && _words.Contains(" " + string.Join(' ', run) + " ", StringComparison.Ordinal));
    }

    /// <summary>« Avez-vous redémarré le poste ? », « le pilote a-t-il été réinstallé ? » : the message tells that it was done.</summary>
    private bool Done(Match turned)
    {
        var asked = turned.Groups[2].Value is "avez" or "etes";
        return (asked || turned.Groups[3].Value.Contains(" ete ", StringComparison.Ordinal)) && _attempts.Covers(turned.Groups[3].Value + (asked ? "" : " " + turned.Groups[1].Value));
    }

    /// <summary>« Le câble est-il branché ? » : the message says this of this thing.</summary>
    private bool State(Match turned)
    {
        var (verb, about, said) = (turned.Groups[2].Value, Meant(turned.Groups[1].Value), Meant(turned.Groups[3].Value));
        if (!Plain.Contains(verb)) said.UnionWith(Meant(verb));
        if (said.Count == 0 || !said.IsSubsetOf(_roots)) return false;
        return about.Count > 0 ? 2 * about.Count(_roots.Contains) >= about.Count : said.Count > 1 || Roots(turned.Groups[1].Value) is { Count: > 0 } named && named.All(_roots.Contains);
    }
}
