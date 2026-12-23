using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>What asks to have a ticket told: « Résume le ticket 42 », « 42, on en est où ? », « Qu'est-ce qui a déjà été fait sur ce ticket ? ». People ask it in too
/// many ways to list them: the words are listed. A sentence that holds these alone, and no other matter, asks what the ticket says. Read before any engine starts.</summary>
internal static class TicketAsked
{
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(1);
    /// <summary>A word that is not listed is let through beside « résumé » and the like. A participle counts with « a été » some words before it.</summary>
    private const int LongestOrder = 300, Strangers = 1, Near = 4;

    // Read on a text without accents nor signs.
    private const string Kind = "(?:tickets?|incidents?|demandes?|fiches?|interventions?)", Numbered = Kind + "(?: ticket)?(?: glpi)?(?: (?:nº?|no|numero|id))? ?(?<id>[0-9]+)",
        Polite = "(?:(?:bonjour|bonsoir|salut|hello|stp|svp|s il (?:te|vous) plait|ok|et|alors|bon|dis|du coup|maintenant|d abord) )*",
        Asked = "(?:(?:est ce que )?(?:peux tu|tu peux|pourrais tu|tu pourrais|pouvez vous|vous pouvez|pourriez vous|vous pourriez|tu sais|sais tu|vous savez|savez vous) |(?:aide|aidez) moi a |merci de |(?:je|on|j) (?:veux|veut|voudrais|voudrait|aimerais|aimerait|dois|doit) |(?:il|ce qu il) (?:me|nous) faut(?:drait)? |j ai besoin (?:de |d )?)?"
            + "(?:(?:dis|dites|dire|rappelle|rappeler|explique|expliquer|montre|montrer|donne|donner) (?:moi |nous )?|(?:me |nous )?(?:dire |rappeler |expliquer |faire savoir )?|savoir )",
        How = "(?: (?:moi|nous|vite|vite fait|rapidement|brievement|simplement|juste|un peu|stp|svp|en (?:une?|deux|trois|quatre|cinq|quelques|[0-9]+) (?:mots?|lignes?|phrases?|points?)|en (?:bref|gros)))*",
        Tell = "(?:(?:resume|recap|synthetise)\\w*|(?:fais|fait|faire|faites|donne|donner|donnez|sors|ecris|prepare|preparer)(?: (?:moi|nous))?(?: vite| rapidement)? (?:un|une|le|la) (?:\\w+ )?(?:resume|recap\\w*|synthese|point|topo|bilan)(?: \\w+)?|(?:(?:un|une|le) )?(?:\\w+ )?(?:resume|recap|recapitulatif|synthese|topo|point|bilan))",
        Where = "(?:ou (?:en (?:est|sont)(?: (?:t )?(?:on|il|elle))?|(?:on|ca|c) en est)|(?:on|ca|c) (?:en )?est ou|quoi de neuf|(?:du nouveau|des nouvelles))",
        Link = "(?: (?:de|du|d|des|sur|dans|pour|avec|au|a|concernant|a propos de))*", Article = "(?: (?:le|la|l|ce|cet|cette|mon|ma|notre))?", This = " (?:ce|cet|cette) " + Kind + "\\b";
    // « Résume le ticket 42, je dois rappeler le client »: the order is clear, whatever follows. « Explique-moi le 443 » asks about a port. Never RegexOptions.Compiled:
    // see TextRequest.
    private static readonly Regex Order = new("^" + Polite + "(?:" + Asked + "(?:" + Tell + "|" + Where + ")" + How + Link + "(?:" + Article + " " + Numbered + "|" + Article + "(?: (?:nº?|no|numero))? (?<id>[0-9]{3,10})\\b|" + This + ")"
        + "|(?:explique|raconte)r?" + How + Link + "(?:" + Article + " " + Numbered + "|" + This + "))", Options, Longest);
    private static readonly Regex Begins = new("^" + Polite + Asked + "(?:resume|recap|synthetise)\\w*\\b", Options, Longest), Courtesy = new("^" + Polite, Options, Longest), Meant = new("\\b(?:ce|cet|cette|le|la|l) " + Kind + "\\b", Options, Longest);
    private static readonly Regex Reference = new("(?:\\b(?:le|la|l|du|de|d|au|ce|cet|cette|sur|dans|pour|avec|mon|ma|notre) )*\\b" + Numbered, Options, Longest);
    private static readonly Regex Bare = new("(?:^(?:(?:le|la|du|sur le|pour le) )?|\\b(?:le|la|du|au|sur|n|no|numero) )(?<id>[0-9]{3,10})\\b", Options, Longest);
    // « 42 : on en est où ? »
    private static readonly Regex Label = new(@"^\W*(?:(?:le|la|sur le)\s+)?(?:n\s*[°oº]?\s*)?(?<id>[0-9]{1,10})\s*[:,–—-]\s", Options | RegexOptions.IgnoreCase, Longest);
    private static readonly Regex Hash = new(@"#\s*(?=[0-9])", Options, Longest), Sentences = new(@"[.?!;\n]+", Options, Longest);
    // Several tickets, or none in particular; a solution to find; something to add; what must be said to somebody else.
    private static readonly Regex Other = new("\\b(?:un|une|quel|quelle|mon|ma) (?:tickets?|incidents?|demandes?|fiches?)\\b|\\bsolutions? pour\\b|\\b(?:une|des|d autres?|aucune) (?:\\w+ )?solutions?\\b", Options, Longest);
    private static readonly Regex ToSomebody = new("\\b(?:dis|dites|dire|explique|expliquer|montre|montrer|donne|donner|rappelle|rappeler|indique|indiquer|precise|reponds|ecris) (?:(?:le|la|les|ca) )?(?:au|aux|a l|a la|a (?=[a-z]{4})|lui|leur)\\b|\\b(?:un|une) (?:\\w+ )?(?:suivi|commentaire|reponse|tache|solution|note)\\b", Options, Longest);
    // One more order, for GLPI or for the assistant, belongs to the way that can carry both, and so does a letter.
    private static readonly Regex Also = new(@"(?:^|[,;.:!?]\s*|\b(?:et|puis|ensuite|apr[èe]s)\s+)(?:(?:le|la|les|lui|leur|me|nous|tu peux|peux-tu)\s+){0,2}(?:ferm|cl[ôo]tur|r[ée]sou|ajout|affect|assign|attribu|met[st]|relanc|r[ée]pon[ds]|transf[èeé]r|escalad|rouvr|envo[iy]|pr[ée]vien|pr[ée]ven|supprim|chang|modifi|compar|list|cherch|trouv|tradui|valid|imprim|propos|conseil|r[ée]dig|cr[ée]e)\w*"
        + @"|\b(?:et|puis|ensuite|ainsi que)\s+(?:le|du|au|celui|ceux|les\s+autres)\s+(?:#\s*)?(?:ticket\s*)?[0-9]|\b(?:quoi|que)\s+faire\b|\bcomment\s+(?:le\s+|la\s+)?(?:r[ée]soudre|r[ée]gler|d[ée]panner|faire|proc[ée]der)\b|\b(?:en\s+pdf|e-?mail|mail|courriel|sms|lettre)\b|\b(?:un|par)\s+(?:\w+\s+)?message\b", Options | RegexOptions.IgnoreCase, Longest);

    // Turns of phrase, each brought back to one word.
    private static readonly (Regex Said, string Word)[] Turns = new (string Said, string Word)[]
    {
        ("\\bs il (?:te|vous) plait\\b", "stp"),
        ("\\b(?:fais|fait|faire|faites|refais)(?: moi| nous)? (?=(?:un|une|le|la) (?:\\w+ ){0,2}(?:resume|recap\\w*|synthese|point|topo|bilan|historique|deroule|fil|chronologie)\\b)", ""),
        ("\\b(?:qu est ce qu il|ce qu il|que|il|qu est ce qui|ce qui) reste(?: t il)?(?: quoi)? a faire\\b", "avancement"),
        ("\\breste t il (?:\\w+ )?(?:chose )?a faire\\b", "avancement"),
        ("\\bou (?:(?:on|tu|vous|nous|il|elle|ca|c|t) )*en (?:est|sont|etes|es|sommes)\\b|\\ben (?:est|sont|etes) (?:(?:on|vous|il|elle|la|reste|restes) )*ou\\b|\\best ou\\b", "avancement"),
        ("\\bqu est ce qu[ie]?\\b|\\bce qu[ie]?\\b", "quoi"),
        ("\\betats? des lieux\\b|\\bvue d ensemble\\b|\\bcomptes? rendus?\\b", "bilan"),
        ("\\b(?:fini|finit|finir|finissent) par (?:le |la |l )?(?:regler|resoudre|corriger|reparer|depanner|debloquer|fermer|cloturer)\\b", "fini"),
        ("\\bdu nouveau\\b|\\bquoi de neuf\\b|\\bdes nouvelles\\b", "avancement"),
        ("\\bderniers? messages?\\b", "echanges"),
        ("\\ben (?:(?:une?|deux|trois|quatre|cinq|quelques|[0-9]+) )+(?:mots?|lignes?|phrases?|points?)\\b", "bref"),
        ("\\bquoi (?:s y|se|s) passe\\b", "avancement"),
        ("\\b(a|avait|ont)( deja| bien)? demande\\b", "a signale"),
        ("\\b(?:c est|c etait|il y a|y a|y a t il) quoi\\b|\\bquoi (?:il |on |s |se )*(?:y a|y trouve|trouve|a|contient|dit)(?: t il)?(?= (?:dans|dedans|dessus|sur|le|la)\\b|$)|\\bque (?:dit|contient|raconte)\\b|\\b(?:dit|contient|raconte) quoi\\b|\\bde quoi (?:ca |il |elle )?(?:parle|s agit|traite)\\b|\\bparle de quoi\\b|\\bquel est le probleme\\b", "contenance"),
        ("^(?:que|qu) ", "quoi ")
    }.Select(turn => (new Regex(turn.Said, Options, Longest), turn.Word)).ToArray();
    private static HashSet<string> Words(string words) => words.Split(' ').ToHashSet(StringComparer.Ordinal);
    // What a summary is called, and what only a summary says; the events of a ticket; the rest of what it holds.
    private static readonly HashSet<string>
        Summary = Words("avancee avancees avancement bilan chronologie deroule deroulement fil historique parcours point progression recap recapitulatif recapitule recapituler "
            + "resume resumer resumes synthese synthetise synthetiser topo"),
        Events = Words("commentaire commentaires echange echanges etape etapes evenement evenements notes nouveautes reponse reponses retour retours suivi suivis"),
        Content = Words("action actions cause causes conclusion conclusions contenu contexte decision decisions denouement descriptif description diagnostic element elements "
            + "essai essais geste gestes info information informations infos intervention interventions issue journal manip manips manipulation manipulations motif "
            + "objet parle raconte raconter racontes raison resolution resultat resultats solution solutions sujet tache taches test tests trace traces"),
        Moved = Words("avance bouge evolue progresse"),
        // « Ce qui a été fait » asks; « fait » alone orders, or says that it is over.
        Performed = Words("ajoute arrete commence conclu constate convenu decide discute ecrit ecrite ecrits effectue effectuee effectuees enchaine entrepris essaye essayes fait "
            + "faite faites faits lance mis mise note notee observe passe prevu prevue propose proposee realise realisee realisees remarque repondu signale signalee "
            + "tente tentee tentes teste testes verifie"),
        Settled = Words("clos close cloture cloturee corrige corrigee debloque debloquee depanne depannee ferme fermee fini finie regle reglee repare reparee resolu resolue "
            + "solutionne termine terminee traite traitee"),
        Stuck = Words("attend attendent bloque bloquent cloche coince coincent manque manquent"),
        Auxiliary = Words("a as avaient avait avez aviez avons contenance est etait ete eu ont"),
        Asking = Words("comment laquelle lequel lesquelles lesquels ou quel quelle quelles quelque quels quoi"),
        People = Words("agent agents client collegue collegues dame demandeur equipe fournisseur gars gens mec monsieur personne prestataire salarie support technicien techniciens usager user utilisateur"),
        // They bring nothing in.
        Neutral = Words("a actuel actuelle actuellement affaire ai aimerais alors an annee apparemment appliquee appliquees apres as au aujourd autre autres aux avaient avait "
            + "avant avec avez aviez avis avons bah balance ben besoin bien bon bonjour bonsoir bref breve brievement c ca cas ce cela ces cet cette chaque cherche "
            + "chose choses clair comme comment complet complete comprendre concernant connaitre courant court courte creation d dans de debut decrire decris dedans "
            + "deja demande depart depuis dernier derniere dernierement dernieres derniers des dessus detail detaille detailler details dimanche dire direct "
            + "directement dis dit dites dois doit donc donne donner donnes donnez dossier du elle elles en encore ensuite entier entiere entre es essentiel est et "
            + "etaient etait etat ete etes eu eues euh exactement explique expliquer expliques faudrait faut fiche file fin final finalement general generale genre "
            + "global globale globalement gros grosso hein hello hier hui ici il ils important importante importantes importants incident indique indiquer instant j "
            + "je jeudi jour jours jusqu jusque juste l la laquelle le lequel les lesquelles lesquels leur ligne lire longtemps lu lui lundi m ma machin maintenant "
            + "mais mardi matin me meme menee menees merci mercredi mes modo moi moins mois moment mon montre montrer montres nos notamment notre nous nouveau ok on "
            + "ont origine ou oublie ouvert ouverte ouverture par perdu petit petite peu peut peux plait plus pour pourrais pourriez pouvez precis precise preciser "
            + "present presente presenter principal principale principalement principales principaux probleme propos qu quand que quel quelle quelles quelque quels "
            + "quoi rapide rapidement rappeler rappelle rappelles recemment recent recente recentes recents recu recue recus remets remettre resitue resituer reste "
            + "restes retrouver rien s sa sais sait salut samedi sans savez savoir se semaine ses si signalement simplement situer sommes son sont sors sortez stade "
            + "statut stp sur surtout svp t te telephone temps ticket tiens titre toi toujours tous tout toute toutes tres trop trouver truc trucs tu un une vendredi "
            + "veut veux visiblement vite voila voir vos votre voudrais voudrait vous vraiment vu y");
    private static readonly Regex ItWas = new("\\bt (?:il|elle)\\b|\\b(?:il|elle) (?:a|est) ", Options, Longest);
    private const string Holding = "contenance";

    /// <summary>The ticket to tell: the one that the message names, else the one that the page holds. Empty when the message asks for something else.</summary>
    internal static string Of(string question, string held)
    {
        // What stands between quotation marks was said by somebody else.
        if (question.Length > LongestOrder || question.AsSpan().IndexOfAny('«', '"', '“') >= 0) return "";
        try
        {
            var named = TicketInHand.Numbers(question);
            if (named.Count > 1 || Also.IsMatch(question)) return "";
            var number = named.Count == 1 ? named[0] : "";
            // A number that was not read names another ticket than the one of the page.
            if (TicketInHand.NamesAnother(question)) held = "";
            if (Order.Match(Plain(question)) is { Success: true } order)
            {
                var bare = Id(order);
                // « Résume le 4512 comme le ticket 12 » names two.
                return bare.Length > 0 && number.Length > 0 && bare != number ? "" : number.Length > 0 ? number : bare.Length > 0 ? bare : held;
            }
            var sentences = Sentences.Split(question).Select(Plain).Where(sentence => sentence.Length > 0).ToList();
            for (var index = 0; index < sentences.Count; index++)
            {
                var sentence = sentences[index];
                string rest, ticket;
                int least, strangers = Strangers;
                bool Named(string id) => number.Length == 0 || number == id;
                if (number.Length > 0 && Reference.IsMatch(sentence)) (rest, ticket, least) = (Reference.Replace(sentence, " "), number, 1);
                else if (index == 0 && Label.Match(question) is { Success: true } label && Named(Id(label))) (rest, ticket, least) = (sentence[(sentence.IndexOf(label.Groups["id"].Value, StringComparison.Ordinal) + label.Groups["id"].Length)..], Id(label), 2);
                else if (Bare.Match(sentence) is { Success: true } alone && Named(Id(alone))) (rest, ticket, least) = (sentence.Remove(alone.Index, alone.Length), Id(alone), 2);
                // Without a number, less is certain: the answer on the screen may be what the message speaks of.
                else if (number.Length == 0 && held.Length > 0 && index == 0 && !sentence.Any(char.IsAsciiDigit)) (rest, ticket, least, strangers) = (sentence, held, Meant.IsMatch(sentence) ? 1 : 3, 0);
                else continue;
                // « Plus de VPN, erreur de connexion. Test, ticket 42. » tells a problem before its number.
                if (Other.IsMatch(sentence) || sentences.Take(index).Sum(Foreign) > Strangers + 1) return "";
                rest = Tidy(rest);
                // « Ticket 42. On en est où ? »
                if (Courtesy.Replace(rest + " ", "").Trim().Length == 0 && index + 1 < sentences.Count) rest = sentences[index + 1];
                // « Le 4512 a été traité ? Comment ? »
                return least < 3 && Begins.IsMatch(rest) || Strength(rest, strangers) >= least || Strength(string.Join(' ', sentences.Skip(index + 1).Prepend(rest)), strangers) >= least ? ticket : "";
            }
            return "";
        }
        catch (RegexMatchTimeoutException) { return ""; }
    }

    // « #42 » is a ticket, whatever its length.
    private static string Plain(string text) => DashboardService.Normalize(Hash.Replace(text, " ticket "));
    private static string Id(Match match) => match.Groups["id"].Value.TrimStart('0');
    private static string Tidy(string text) => string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static int Foreign(string sentence) => sentence.Split(' ').Count(word => !new[] { Neutral, People, Stuck, Summary, Events, Content, Moved, Performed, Settled }.Any(words => words.Contains(word)));

    /// <summary>How surely a sentence asks what a ticket says: 0 when it brings in something else, 1 for « c'est quoi », 2 for what it holds, 3 for where it stands, 4 for a
    /// summary.</summary>
    private static int Strength(string sentence, int strangers)
    {
        if (ToSomebody.IsMatch(sentence)) return 0;
        foreach (var (said, word) in Turns) sentence = said.Replace(sentence, word);
        var words = sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var (strength, unknown, asks, people) = (0, 0, words.Any(Asking.Contains), false);
        for (var index = 0; index < words.Length; index++)
        {
            var word = words[index];
            if (Moved.Contains(word) || Performed.Contains(word) || Settled.Contains(word))
            {
                if (!words[Math.Max(0, index - Near)..index].Any(Auxiliary.Contains)) return 0;
                if (Moved.Contains(word)) strength = Math.Max(strength, 3);
                else if (asks) strength = Math.Max(strength, Performed.Contains(word) || ItWas.IsMatch(sentence) ? 3 : 2);
            }
            else if (word == Holding) strength = Math.Max(strength, 1);
            else if (Summary.Contains(word)) strength = 4;
            else if (Events.Contains(word)) strength = Math.Max(strength, 3);
            else if (Content.Contains(word) || asks && Stuck.Contains(word)) strength = Math.Max(strength, 2);
            else if (People.Contains(word)) people = true;
            else if (!Neutral.Contains(word) && !Stuck.Contains(word)) unknown++;
        }
        // « Les infos du demandeur » are about somebody; « ce que le demandeur a répondu » is in the ticket.
        return people && strength < 3 ? 0 : unknown == 0 || strength == 4 && unknown <= strangers ? strength : 0;
    }
}
