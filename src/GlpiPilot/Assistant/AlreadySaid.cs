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
        TellsWho = new(@"\btout le (?:monde|service|bureau|site|batiment|etage|plateau|groupe)\b|\btoute l'(?:equipe|entreprise|agence)\b|\btoute la (?:salle|direction|boite)\b|\btous les (?:" + People + @"|autres)\b|\baucun (?:poste|pc|collegue|utilisateur|agent)\b"
            + @"|\b(?:mes|nos|les|des|plusieurs|deux|trois|quatre|d'autres|\d+) (?:autres )?(?:collegues|voisins|utilisateurs|agents|personnes|postes)\b.{0,40}\b(?:aussi|pareil|meme|pas|plus|marche\w*|ca va|normal\w*|ont|sont|n'ont|touches?|bloques?|concernes?)\b"
            + @"|\b(?:chez|pour) (?:mes|les|mon|ma|nos|tous|toutes) (?:les )?(?:collegues?|voisine?s?|autres)\b|\b(?:mon|ma) (?:collegue|voisine?)\b.{0,30}\b(?:aussi|pareil|meme (?:probleme|souci|erreur|chose)|n'a (?:pas|aucun)|ca marche|y arrive|marche)\b"
            + @"|\bje suis (?:le |la )?seule?\b|\b(?:que|seulement|uniquement|juste) (?:chez |sur |pour )?(?:moi|mon (?:poste|pc|ordinateur|compte)|ce poste)\b|\b(?:nous sommes|on est) (?:tous|plusieurs|\d+)\b|\bun seul (?:poste|utilisateur|agent)\b|\bpersonne (?:n'|ne |dans)", Options),
        AsksWhen = new(@"\bdepuis (?:quand|combien)|\bquand (?:est-ce qu[e']|cela|ca|c'|ce|le|la|l'|les|avez)|\ba quel(?:le)? (?:moment|heure|date)\b|\ba partir de quand\b|\bquel(?:le)? (?:jour|heure|date|moment)\b", Options),
        TellsWhen = new(@"\bdepuis (?:hier|avant-hier|ce|cette|que|notre|midi|tout a l'heure|peu|longtemps|toujours|quelques|plusieurs|une?\b|deux|trois|quatre|cinq|dix|\d|" + Days + "|" + Months + @"|les? (?:" + Days + @")|mon (?:retour|arrivee)"
            + @"|la (?:semaine|mise|migration|derniere|rentree|maj|coupure|panne|reprise|reunion)|le (?:\d|debut|changement|retour|week|demenagement|dernier|matin|passage|remplacement|redemarrage)|l'(?:installation|arrivee|ajout|update|orage|ouverture))"
            + @"|\b(?:ce matin|cet apres-midi|cette nuit|cette semaine|hier|avant-hier|aujourd'hui|a l'instant|tout a l'heure|la semaine derniere|il y a (?:\d+|une?|deux|trois|quelques|peu)|" + Days + @"|a chaque (?:demarrage|ouverture|fois|connexion|impression)|au demarrage"
            + @"|toutes les \w+|tous les (?:matins|jours|soirs)|(?:vers|a) \d{1,2} ?h)\b", Options),
        AsksShown = new(@"\b(?:un|une|aucun) (?:message|code|texte|erreur)\b.{0,40}\b(?:affiche\w*|apparait|voyez|donne|dit|indique)|\bquels? (?:est|sont) (?:le|l'|les) ?(?:message|code|erreur|texte|numero d'erreur)|\bque (?:dit|disent|voyez)|\b(?:message|code) (?:d'erreur )?(?:exact|precis|affiche)", Options),
        TellsShown = new(@"\b0x[0-9a-f]{4,}\b|\berr_\w+|\b(?:erreur|error|codes?)(?: d'erreur| http| stop)? ?:? ?(?:[a-z]{1,4}-?)?\d{2,}\b|""[^""]{3,}""|(?<![a-z])'[^']{4,}'(?![a-z])|\b(?:aucun|pas de|sans|pas d') ?(?:message|code|erreur)"
            + @"|\bmessages? (?:qui |me |nous )?(?:dit|disant|indique|indiquant|affiche|est)\b|\bca (?:me |m')?(?:dit|affiche|marque)\b|\b(?:il|elle|ecran|copieur|imprimante|application|logiciel|page|pc|poste|teams|outlook|excel|windows) (?:me |m'|nous )?(?:affiche|dit|indique|marque)\b", Options),
        AsksModel = new(@"\bquel(?:le)?s? (?:est |sont )?(?:le |la |les |votre |l')?(?:modele|marque|reference)\b|\bmodele exact\b", Options),
        TellsModel = new(@"\b(?:hp|dell|lenovo|epson|canon|xerox|brother|samsung|iphone|ipad|zebra|ricoh|konica|kyocera|lexmark|jabra|plantronics|poly|logitech|asus|acer|toshiba|surface|thinkpad|latitude|elitebook|probook|optiplex|laserjet|officejet|yealink|cisco|fortinet|honeywell|datalogic)\b", Options);
    private static readonly (Regex Asked, Regex Told)[] Topics = [(AsksWho, TellsWho), (AsksWhen, TellsWhen), (AsksShown, TellsShown), (AsksModel, TellsModel)];

    // « Quel câble ? » wants a word that no rule can look for.
    private static readonly Regex Open = new(@"\b(?:quel(?:le)?s?|quand|combien|comment|pourquoi|ou se|qui|lequel|laquelle|qu'|que (?:dit|disent|se passe|voyez|faites))\b", Options);
    private static readonly Regex HowTo = new(@"^(?:(?:bonjour|bonsoir|salut|hello)[ ,.!:]*)?(?:comment (?!se fait)|peut-on |est-il possible |est-ce possible |ou (?:trouver|puis-je|est-ce que je)|(?:quelle est )?la procedure )", Options);
    private static readonly Regex Thing = new(@"\b(?:ecran|imprimante|copieur|scanner|clavier|souris|telephone|mobile|portable|tablette|casque|micro|camera|badge|cle|disque|wifi|reseau|vpn|mail|messagerie|agenda|calendrier|dossier"
        + @"|fichier|tableau|document|session|compte|mot de passe|navigateur|site|page)s?\b", Options);
    private static readonly Regex Asking = new(@"\best-ce qu(?:e |')", Options), Or = new(@",? ou (?:bien |plutot |alors |est-ce )?", Options);
    // « Le câble est-il branché » : what is spoken of, the verb, and what is asked of it.
    private static readonly Regex Turned = new(@"^(.*?)\b(\w+?)(?:-t)?-(?:il|elle|ils|elles|on|vous|ce)\b(.*)$", Options);
    // « Aussi sur un autre poste » asks for more than what is told. So does « seulement ».
    private static readonly Regex Further = new(@"\b(?:aussi|egalement|autres?|ailleurs|encore|deja|meme)\b", Options), Only = new(@"\b(?:uniquement|seulement|exclusivement|juste)\b", Options);
    private static readonly HashSet<string> Plain = new("est sont etait a ont reste restent semble semblent parait avez etes sera".Split(' '), StringComparer.Ordinal);
    // Words of any trouble: they settle nothing.
    private static readonly HashSet<string> Loose = Roots("problème panne incident souci cas situation défaut concerner toucher survenir apparaître produire agir arriver provenir venir persister présenter trouver rester continuer bien vraiment actuellement"
        + " physiquement correctement normalement précisément exactement moment façon type genre affecter lier présent afficher message erreur provient vient survient reste poste");
    // Two words for one thing, or the two ends of one state: a message that says one of them answers for both.
    private static readonly Dictionary<string, string> Same = new[]
    {
        "allumer éteindre", "brancher débrancher rebrancher secteur", "connecter déconnecter reconnecter", "ouvrir fermer", "activer désactiver actif inactif", "plein vide saturé rempli", "ancien vieux vieil vieille âgé", "bloquer verrouiller",
        "débloquer déverrouiller", "lent lenteur ralenti rame", "câble filaire ethernet", "rouleau galet", "expiré périmé", "mail courriel messagerie", "télétravail domicile maison", "installer désinstaller", "marcher fonctionner", "portable laptop",
        "grisé gris", "fixe permanent", "clignoter clignotant", "sortir sors", "partir pars"
    }.Select(group => Roots(group).ToList()).SelectMany(roots => roots.Select(root => (root, roots[0]))).DistinctBy(pair => pair.root).ToDictionary(pair => pair.root, pair => pair.Item2, StringComparer.Ordinal);
    private static readonly Regex Word = new(@"[\p{L}\p{N}]+", Options);

    private readonly string _written, _message, _words;
    private readonly HashSet<string> _roots, _asked;
    private readonly Attempts _attempts;

    /// <param name="asked">The question that ended the answer before: it was read, and answered or left aside.</param>
    internal AlreadySaid(string message, Attempts attempts, string asked = "")
    {
        (_written, _message, _attempts, _asked) = (message, Flat(message), attempts, Roots(asked));
        _words = Spaced(_message);
        var roots = Roots(_message);
        // « Réinstallé » says that it was installed.
        roots.UnionWith(roots.Where(root => root.Length >= 7 && root.StartsWith("re", StringComparison.Ordinal)).Select(root => root[2..]).ToList());
        _roots = Known(roots);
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
        var topics = Topics.Where(topic => topic.Asked.IsMatch(asked)).ToList();
        if (topics.Count > 0) return topics.All(topic => topic.Told.IsMatch(_message));
        if (Open.IsMatch(asked)) return false;
        var options = Or.Split(asked);
        var turned = Turned.Match(options[0]);
        if (options.Length > 1) return !Further.IsMatch(asked) && Chosen(options, turned);
        return turned.Success && (Done(turned) || !Further.IsMatch(asked) && !Only.IsMatch(asked) && State(turned));
    }

    private bool Repeats(string question) => _asked.Count > 0 && Roots(question).SetEquals(_asked);

    /// <summary>What is worth asking when nothing is known of this problem: only what the message does not tell. Nothing for « comment faire », which tells no
    /// trouble, once the thing is named.</summary>
    internal string Missing()
    {
        if (HowTo.IsMatch(_message)) return Thing.IsMatch(_message) || ExactTerms.Names(_written).Count > 0 ? "" : "Dans quel logiciel, ou sur quel appareil ?";
        var asked = new List<string>();
        if (!TellsShown.IsMatch(_message)) asked.Add("quel est le message exact affiché");
        if (!TellsWhen.IsMatch(_message)) asked.Add("depuis quand");
        if (asked.Count < 2 && !TellsWho.IsMatch(_message)) asked.Add("d’autres personnes sont-elles touchées");
        if (asked.Count == 0) return "";
        var question = char.ToUpperInvariant(asked[0][0]) + string.Join(", et ", asked)[1..] + " ?";
        return Repeats(question) ? "" : question;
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

    private bool Says(string option) => Meant(option) is { Count: > 0 } roots && (roots.IsSubsetOf(_roots) || Quotes(option));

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
        return about.Count > 0 ? 2 * about.Count(_roots.Contains) >= about.Count : said.Count > 1;
    }
}
