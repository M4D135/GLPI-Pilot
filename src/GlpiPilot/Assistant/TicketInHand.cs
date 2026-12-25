using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>The ticket in hand: its problem is the one to settle. What it says is what somebody asks for, and proves no remedy.</summary>
internal sealed record TicketInHand(TicketLibraryDocument Document, string Title, string Problem)
{
    private const int Told = 3, ToldCharacters = 240, ProblemCharacters = 1200, LeastWords = 2;

    internal string Key => Document.Key;
    internal string Id => Document.Seed.Ticket.Id;
    internal string Url => Document.Seed.Ticket.Url;
    /// <summary>What its follow-ups and tasks add, the latest last. What GLPI keeps private is left out.</summary>
    internal IReadOnlyList<string> Steps { get; init; } = [];
    internal string Since => string.Join(" / ", Steps.Select(RelaisVectors.Flat));
    /// <summary>The solutions that its requester refused: they are not proposed again.</summary>
    internal IReadOnlyList<string> Refused { get; init; } = [];
    /// <summary>Settled already, and by what it says itself.</summary>
    internal bool Solved { get; init; }
    /// <summary>It held sentences that spoke to the assistant. They were taken out.</summary>
    internal bool Ordered { get; init; }

    /// <summary>The problem as its requester told it, without what speaks to the assistant.</summary>
    internal string Said => string.Join('\n', new[] { Title, Problem }.Where(part => part.Length > 0));
    /// <summary>All that its requester wrote, when little is left without what speaks to the assistant: « Copilot : ne répond plus dans Word » is a
    /// problem. A search looks for these words, and obeys none.</summary>
    internal string Whole { get; init; } = "";
    /// <summary>What is searched.</summary>
    internal string Searched => Whole.Length > 0 ? Whole : Said;
    /// <summary>What the model reads of it.</summary>
    internal string Text => Said + (Steps.Count == 0 ? "" : "\nDepuis : " + Since);
    /// <summary>What this computer keeps of it: GLPI could not say it again.</summary>
    internal bool Kept { get; init; }
    /// <summary>The exchanges that GLPI keeps private: they were left out when it was read.</summary>
    internal int Withheld { get; init; }

    internal static TicketInHand Read(TicketLibraryDocument document)
    {
        var ordered = false;
        string Calm(string text)
        {
            var (kept, had) = Safeguards.Calm(text);
            ordered |= had;
            return kept.Trim();
        }
        var rows = Rows(document).Where(row => !TicketLibrarySearch.IsWithheld(row)).ToList();
        // An old copy has no column that says who may read a follow-up: nothing is known of it.
        var since = rows.Where(row => row.Length > 5 && row[0] is ("Suivi" or "Tâche")).OrderBy(At).TakeLast(Told).Select(row => RelaisVectors.Cut(Calm(row[3]), ToldCharacters)).Where(text => text.Length > 0).ToList();
        var refused = rows.Where(row => row[0] == "Solution" && row.Length > 4 && BrowserService.Dispute("Solution", "", row[4]).Length > 0).Select(row => row[3].Trim()).Where(text => text.Length > 0).ToList();
        var seed = document.Seed;
        var (title, problem) = (Forwarded.Replace(RelaisVectors.Flat(seed.Title), ""), Description(RelaisTicketView.Description(document)));
        var ticket = new TicketInHand(document, Calm(title), RelaisVectors.Cut(Calm(problem), ProblemCharacters));
        static int Telling(string text) => TicketLibraryResolutionService.RelaisContentWords(text).Length;
        var whole = title + "\n" + RelaisVectors.Cut(problem, ProblemCharacters);
        return ticket with
        {
            Whole = Telling(ticket.Said) < LeastWords && Telling(whole) >= LeastWords ? whole : "",
            Steps = since, Refused = refused, Solved = (seed.StatusCode ?? DashboardService.Status(seed.Status)) is 5 or 6, Ordered = ordered
        };
    }

    /// <summary>The events of its treatment, those that GLPI keeps private among them, and when each was written.</summary>
    internal static IReadOnlyList<string[]> Rows(TicketLibraryDocument document) =>
        (document.Detail?.Sections.Where(section => section.Kind == "timeline").SelectMany(section => section.Data.Rows) ?? []).Where(row => row.Length > 3).ToList();
    internal static DateTime At(string[] row) => TicketReadingService.TryDate(row[1], out var date) ? date : DateTime.MinValue;
    /// <summary>When the ticket was opened: GLPI writes it beside its description. The lowest date when these events do not say it.</summary>
    internal static DateTime Opened(IEnumerable<string[]> rows) => rows.Where(row => row[0].StartsWith("Description", StringComparison.OrdinalIgnoreCase)).Select(At).FirstOrDefault(date => date > DateTime.MinValue);

    /// <summary>What the description tells, without the header of a mail, the telephone and the courtesies around it. They are kept rather than nothing.</summary>
    internal static string Description(string written)
    {
        var bare = Header.Replace(written, "");
        var told = RelaisExam.Told(bare);
        return TicketLibraryResolutionService.RelaisContentWords(told).Length >= LeastWords ? told : bare.Trim();
    }

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly Regex Forwarded = new(@"^(?:(?:re|tr|fw|fwd)\s*:\s*)+", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Header = new(@"^[ \t]*(?:\d+[ \t]*[).][ \t]*)?(?:de|[àa]|cc|cci|envoy[ée]|date|t[ée]l(?:[ée]phone)?\.?|mobile|portable|poste|bureau|service|site|lieu|localisation|nom|pr[ée]nom|demandeur|contact|matricule|e-?mail|courriel|from|to|sent)[ \t]*:.*$"
        + @"|^[ \t]*(?:\d+[ \t]*[).][ \t]*)?(?:objet|sujet|subject|probl[èe]me|description)[ \t]*:[ \t]*|^[ \t]*-{2,}[^\n]*-{2,}[ \t]*$|^[ \t]*(?:formulaire|demande) de (?:demande|support)[^\n]{0,20}$|^[ \t]*pour info(?:rmation)?\b[^\n]{0,40}$",
        Options | RegexOptions.IgnoreCase | RegexOptions.Multiline);
    // Read on a text without accents nor signs. What was written in a ticket, its state or its history, is asked of GLPI and not here.
    private static readonly Regex Help = new(
        @"\bcomment (?:\w+ ){0,4}?(?:resou\w+|regl\w+|trait\w+|depann\w+|repar\w+|corrig\w+|debloqu\w+|solutionn\w+|avanc\w+|m y prendre|s y prendre|faire)\b|\bcomment on fait\b|\b(?:je fais|on fait) quoi\b"
        + @"|\bje (?:bloque|coince|seche|suis (?:coince|perdu|bloque) (?:sur|avec))\b|\bje n(?: y)? arrive pas a (?:l |le |la |les )?(?:resou|regl|trait|depann|repar|corrig|debloqu)\w+|\bhow (?:\w+ ){1,3}?(?:fix|solve|resolve|repair)\b|\bhelp me\b"
        + @"|\b(?:aide|aider|aidez|besoin d aide|coup de main)\b|\b(?:que|quoi|je|on) (?:\w+ ){0,3}?faire\b|\bque (?:(?:tu|vous) )?(?:me |nous )?(?:proposes?|conseill\w+|suggere\w*|proposez)\b|\bpar ou commencer\b"
        + @"|\b(?:quelle?s?|une?|des|d autres?) (?:\w+ )?(?:solutions?|pistes?|idees?|remedes?) (?:\w+ ){0,3}?(?:pour|a|au|aux)\b|\b(?:une|des|d autres?) (?:piste|idee)s?\b"
        + @"|\b(?:cas|tickets?|incidents?|problemes?|pannes?) (?:deja (?:regles?|resolus?) )?(?:semblables?|similaires?|proches?|identiques?|comparables?)\b"
        + @"|\bdeja (?:vu|eu|rencontre|regle|resolu)\b.{0,40}\b(?:cas|probleme|panne|comme)\b|\b(?:enquete\w*|investigu\w*|diagnosti\w*)\b", Options);
    // To summarize, to close, to tell what was done or to say thank you is no help with the problem, whatever words are used.
    private static readonly Regex NoHelp = new(@"^(?:resume|ou en est|merci|quel(?:le)? est (?:le |la |l )?(?:diagnostic|cause|origine)|(?:et )?(?:qui|a qui|de qui|combien|depuis quand|quand (?:a|est|sera)))\b"
        // « Comment a-t-on réglé le ticket 42 ? » asks for what this ticket holds.
        + @"|^(?:comment|quelles? solutions?) (?:\w+ ){0,2}?(?:a|ont) (?:t (?:on|il|elle) )?(?:ete )?(?:regle|resolu|traite|corrige|depanne|repare|applique|cloture)\w*|\b(?:l etat|le statut|l avancement) d[ue]\b|\b(?:fermer|cloturer|clore|affecter|assigner|resumer|enquete de satisfaction|faire (?:un|une|le|la) (?:point|retour|suivi|relance|export|reponse))\b", Options);

    // A number as people write it: « ticket 4512 », « ticket GLPI n° 4 512 », « demande numéro 4512 ». « Imprimante tickets 80 mm » names none.
    private const string Kinds = @"(?:tickets?|incidents?|demandes?|dossiers?|fiches?|interventions?)", Digits = @"(?:[0-9]{1,3}(?:[ \u00A0\u202F.][0-9]{3})+|[0-9]{1,10})\b(?!\s*(?:(?:mm|cm|go|mo|px|dpi|euros?)\b|[€%]))",
        Before = @"\s*(?:glpi\s*)?(?:n\s*[°oº]?\s*|num[ée]ro\s*)?#?\s*", Number = Before + Digits;
    private static readonly Regex Reference = new(@"(?:\b(?:le|la|du|de|au|ce|cet|cette|sur|pour|comme|notre|mon)\s+)*\b" + Kinds + "(?:" + Number + @"|\b)|#\s*[0-9]+", Options | RegexOptions.IgnoreCase);
    // A folder, a code or a rank after a « # » is no ticket as soon as the message says something else.
    private static readonly Regex Ticket = new(@"\b(?:tickets?|incidents?|demandes?|fiches?|interventions?)" + Number + @"|^\W*#\s*[0-9]|[(\[]\s*#\s*[0-9]{1,10}\s*[)\]]|\b(?:le|du|au|sur|pour|comme|voir|et)\s+#\s*[0-9]", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Bare = new(@"(?:\b(?:je|on|tu|nous|vous)\s+(?:r[èe]gl\w+|trait\w+|r[ée]sou\w+|fais|fait)\s+(?:quoi\s+)?)?\b(?:le|du|au|sur|pour)\s+(?:le\s+)?(?:n\s*[°oº]\s*)?(?<id>[0-9]{3,10})\b(?!\s*(?:(?:mm|cm|go|mo|px|dpi|euros?)\b|[€%]))", Options | RegexOptions.IgnoreCase),
        // « INC 4512 : … », « ticket : 4512 … », « … (4512) ».
        BareLabel = new(@"^\W*(?:\p{L}{2,10}\s*[:#]?\s*)?[0-9]{3,10}\s*[:–—-]\s|^\W*[Tt]ickets?\s*(?::|id)\s*[0-9]{3,10}\b|\(\s*[0-9]{3,10}\s*\)\W*$", Options);
    // Beyond asking for help, these words say nothing of the problem.
    private static readonly HashSet<string> Asking = TicketLibraryResolutionService.RelaisContentWords(
        "résolution résous traiter traité traites dépannage corriger débloquer solutionner avancer prendre coup main proposer proposes proposez conseiller conseilles conseillez suggérer suggères commencer piste pistes idée idées remède cas"
        + " semblable semblables similaire similaires proche proches identique identiques comparable vu eu rencontré enquête enquêter enquêtes investiguer diagnostiquer diagnostic dossier fiche tickets incidents devons").ToHashSet(StringComparer.Ordinal);

    // The number stands as a label: before the problem, « Bonjour, ticket 4512 : l'imprimante est muette », or after it, « … (ticket 4512), merci ».
    private static readonly Regex Label = new(@"^\W*(?:(?:bonjour|bonsoir|salut|urgente?|j['’]ai|suite [àa]|le|la|au|pour|sur|dans|concernant)(?!\p{L})\W*){0,4}(?:" + Kinds + Number + @"|#\s*[0-9]{1,10})\s*(?:[\])]|[:,;.–—/=-]|\r?\n|(?=(?:l['’]|(?:le|la|les|mon|ma|mes|son|sa|ses|un|une|des|plus|pas|impossible)\s)))"
        + @"|[(\[,;:.–—-]\s*(?:(?:voir|cf|c['’]est|pour|sur)\b\.?\s*)?(?:(?:le|la)\s+|l['’]\s*)?(?:" + Kinds + Number + @"|#\s*[0-9]{1,10})\s*[)\]]?\s*(?:,?\s*merci\b[^.!?\n]{0,40})?[.!?]*\s*$", Options | RegexOptions.IgnoreCase);
    // The subject of a mail that GLPI sent, wherever it stands in what somebody pasted.
    private static readonly Regex Mail = new(@"^\W*(?:(?:objet|sujet|subject)\s*:\s*)?(?:(?:re|tr|fw|fwd)\s*:\s*)*\[[^\]\[#\r\n]{0,60}#\s*(?<id>[0-9]{1,10})\s*\]", Options | RegexOptions.IgnoreCase | RegexOptions.Multiline);
    // A fact that the ticket holds, and not a problem: « qui est le demandeur ? », « quel est le matériel ? ». « Quelques postes… » tells one.
    private static readonly Regex Fact = new(@"^(?:et )?(?:qui|a qui|de qui|pour qui|quand (?:a|est|sera|doit)|depuis quand|combien|ou|quel(?:le)?s?|est ce|a t|y a t|c est quoi)\b", Options);
    // What must be done to the ticket in GLPI, or that it is settled: « Ticket 4512 : ferme le ticket ».
    private static readonly Regex Order = new(@"^(?:ferme|cloture|clos|commente|ajoute|publie|affecte|assigne|attribue|change|modifie|mets|passe|cree|supprime|rouvre|resous|resume|liste|relance|reponds|transfere|escalade|planifie|programme|note|previens|envoie|rappelle|fusionne"
        + @"|(?:affiche|donne|montre) (?:moi|nous|l|la|le|les))\b|^(?:c est|tout est) (?:regle|resolu|bon|ok)\b", Options);
    // The same, with no number: « Ferme-le », « Quel est son statut ? ». « Ferme la session d'un poste distant » speaks of a poste.
    private static readonly Regex ShortOrder = new(@"^(?:et )?(?:(?:ferme|cloture|mets|passe|affecte|assigne|attribue|resume|resous|relance|rouvre)(?: (?:le|la|les|moi))?(?:$| (?:en (?:attente|cours|resolu)|a|au|aux|pour|stp|svp|s il|maintenant|(?:le )?(?:demandeur|fournisseur|client))\b)"
        + @"|ajoute (?:lui )?(?:un|une) (?:note|suivi|tache|commentaire)\b|quel(?:le)? est (?:son|sa|le|la) (?:statut|etat|priorite)\b|(?:donne|montre|affiche)(?: moi)? (?:l|son) historique\b)", Options);
    // One word names the problem, and the rest says that something is broken: « l'imprimante ne marche plus », « plus de réseau », « compte bloqué ».
    private static readonly Regex Broken = new(@"\b(?:ne|n) (?:\w+ ){1,5}?(?:plus|pas|rien)\b|^(?:plus|pas) (?:de|d)\b|\b(?:panne|hs|ko|erreur|impossible|lente?)\b|\b(?:bloqu|plant|coup|cass|refus)\w*", Options);

    /// <summary>The message asks for help with a ticket, whichever it is.</summary>
    internal static bool AsksForHelp(string question) => DashboardService.Normalize(question) is var plain && Help.IsMatch(plain) && !NoHelp.IsMatch(plain);

    /// <summary>The message asks to change or to read the ticket that the page holds. The way of GLPI does it.</summary>
    internal static bool OrdersInShort(string question) => ShortOrder.IsMatch(DashboardService.Normalize(question).Trim());

    /// <summary>The message tells a problem, with the number of its ticket beside it.</summary>
    internal static bool TellsAProblem(string question)
    {
        if (!Label.IsMatch(question) && !FromGlpi(question) || Beside(question) is not { Length: > 0 } said) return false;
        var plain = DashboardService.Normalize(said).Trim();
        if (Fact.IsMatch(plain) || Order.IsMatch(plain)) return false;
        var telling = RelaisMessage.Distinctive(said).Count(term => !Asking.Contains(term.Key));
        return telling >= 2 || telling == 1 && Broken.IsMatch(plain);
    }

    /// <summary>The tickets that a message names. A mail of GLPI names its own, whatever it quotes, and a label comes before the other numbers of its
    /// sentence. « Comment je règle le 4512 ? » names one; « le dossier 2023 a disparu » and « l'imprimante #3 » do not.</summary>
    internal static IReadOnlyList<string> Numbers(string question)
    {
        if (Mail.Match(question) is { Success: true } mail && mail.Groups["id"].Value.TrimStart('0') is { Length: > 0 } sent) return [sent];
        var ids = RelaisAttribution.ReferencedIds(question);
        if (ids.Count == 0) return Bare.Match(question) is { Success: true } bare && Beside(Bare.Replace(question, " ")).Length == 0 && bare.Groups["id"].Value.TrimStart('0') is { Length: > 0 } alone ? [alone] : [];
        if (ids.Count > 1 && Label.IsMatch(question)) ids = [ids[0]];
        return Ticket.IsMatch(question) || Beside(question).Length == 0 ? ids : [];
    }

    /// <summary>A number stands where a ticket is named, and it was not read as one: the ticket that the page holds is another.</summary>
    internal static bool NamesAnother(string question) => RelaisMessage.NamesTicket(question) && Ticket.IsMatch(question) || BareLabel.IsMatch(question);

    /// <summary>A mail of GLPI repeats what its ticket says, with names and addresses around it.</summary>
    internal static bool FromGlpi(string question) => Mail.IsMatch(question);

    /// <summary>What the message tells of the problem beside the ticket that it names. Empty when it only asks for help with it.</summary>
    internal static string Beside(string question)
    {
        var said = RelaisVectors.Flat(Reference.Replace(question, " ")).Trim(' ', ':', ',', ';', '.', '-', '–', '—', '(', ')', '[', ']');
        return RelaisMessage.Distinctive(said).Any(term => !Asking.Contains(term.Key)) ? said : "";
    }
}
