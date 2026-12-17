using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>A completed ticket can identify an earlier incident without recording how to fix it.</summary>
internal static class RelaisAdministrativeClosure
{
    private static readonly Regex Procedure = new(@"\b(comment|solution|procedure|remede|remplacer|remplace|reglage|corriger|correctif|manipulation|quelle manip|redemarr\w*|prescrit\w*|conseill\w*|quelle suite|quelle action|quelle intervention|quelle etape|quel geste)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Record = new(@"\b(?:(?:retrouv\w*|je cherche)(?:-moi)? (?:un|le|les|des|ce|ces) (?:ticket|incident|dossier)s?|(?:quels?|quelles?) (?:ticket|incident|dossier)s?|(?:quel (?:est|etait) le |quel )statut|(?:est-il|a-t-il) (?:ete )?(?:clos|cloture|ferme|resolu)|(?:quand|pourquoi|qui)\b.{0,50}\b(?:clos|clotur\w*|ferm\w*))\b", RegexOptions.CultureInvariant);
    private static readonly Regex Token = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant);
    private static readonly Regex NamedTicket = new(@"\b(ticket|dossier) [\w@#.-]{1,32} (est (?:clos|cloture|ferme|resolu))\b", RegexOptions.CultureInvariant);
    private static readonly Regex Reopen = new(@"\b(?:ouvrir|rouvrir|reprendre) (?:un |une |le |la |ce |cette )?(?:nouveau |nouvelle )?(?:ticket|dossier|demande)\b", RegexOptions.CultureInvariant);
    // Only skip a leading GLPI date and short author field with a clear end. A sentence may follow on the same line.
    private const string AuthorWord = @"[\p{L}\[\(][\p{L}\p{N}.'’_@()\[\]-]{0,39}";
    private static readonly Regex SolutionHeader = new(
        @"\Asolution *[·•] *(?:\d{4}-\d{2}-\d{2}|\d{1,2}[/.-]\d{1,2}[/.-]\d{4})(?:[ t](?:a )?\d{1,2}:\d{2}(?::\d{2})?)?"
        + @" *[·•] *" + AuthorWord + "(?: " + AuthorWord + @"){0,3} *(?::|[·•]|\r?\n)", RegexOptions.CultureInvariant);
    private static readonly Regex NoReply = new(@"\b(?:sans|aucune?|(?:absence|faute|pas(?: eu| recu)?) de) (?:reponses?|retours?)\b", RegexOptions.CultureInvariant);
    // A standalone label can omit the ticket noun. Match the entire label, never a fragment of a technical observation.
    private const string Silence = @"(?:sans|faute de|en l absence de) (?:reponse|retour)(?: du demandeur| de votre part)?";
    private const string CaseName = @"(?:(?:le|la|ce|cette|votre) )?(?:ticket|dossier|incident|demande)";
    private static readonly Regex ShortClosure = new(
        @"\A(?:(?:" + CaseName + @" (?:est |a ete )?)?(?:clos|close|cloturee?|fermee?) " + Silence
        + @"|" + Silence + @" nous (?:cloturons|fermons) " + CaseName + @")"
        + @"(?: apres (?:une|deux|trois|plusieurs|[1-9]) relances?)?\z", RegexOptions.CultureInvariant);
    private static readonly Regex Signature = new(@"\bdepartement (?:de la )?production informatiques?\b", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Courtesy = new("bonjour bonsoir merci bien bonne fin journee soiree salutation salutations sinceres meilleures cordialement madame monsieur personne equipe le la les de du des centre service services support assistance bureau departement guichet informatique informatiques technique techniques techniciens correspondant correspondants".Split(' '), StringComparer.Ordinal);
    // Closed vocabulary: a single unrecognised detail, command or action keeps the entire solution eligible.
    private static readonly HashSet<string> Administrative = new(("""
        a absence accord accordons administratif administrative apres assistance au aucun aucune aujourdhui aux
        avec avez avons besoin bien bon bonjour bonne bureau c ce ceci cela centre ces cet cette chere chers ci
        client clos cloture cloturee cloturer cloturons comme concernant conclusion cordialement d dans de
        demande demandes demandeur departement des donc dossier dossiers du e effet en equipe est et etant ete faute
        ferme fermee fermons fin gestion guichet il incident indiquant informatique intervention intervenue jour
        journee l la le les leur m madame merci monsieur n ne necessaire necessaires ni non nos notre nous
        nouveau nouvel nouvelle numero numerote on p par part pas personne pole pour precedent precedente precisant probleme
        rappel rappelant re reference references remercier remercions reponse reponses resolu resolue retour
        retours s sa salutation salutations sans se service services si signalement son soucis sous suite suivi
        support sur t technicien techniciens technique ticket tickets toutefois un une validation votre vous
        ayant complementaire complementaires eu informations information invite invitons hesitez je perdure persiste
        permettons pouvez procedons recu renseignements vouloir
        """).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
    private static readonly Regex Closed = new(@"\b(?:(?:ticket|dossier|incident|demande) (?:a ete |est |sera )?(?:clos|cloture[er]?|ferme[er]?|resolu[e]?)|(?:clotur(?:e|er|ons)|ferm(?:e|er|ons)) (?:donc )?(?:de )?(?:(?:ce|cette|votre|notre|le|la|du) )?(?:ticket|dossier|demande|incident))\b", RegexOptions.CultureInvariant);

    internal static bool RequestsProcedure(string question)
    {
        var normalized = TicketLibraryResolutionService.RelaisNormalize(question);
        return Procedure.IsMatch(normalized) && !Record.IsMatch(normalized)
            && !(RelaisMessage.NamesTicket(question) && RelaisAttribution.AsksForRecordedOutcome(question));
    }

    internal static List<RelaisCase> Evidence(IEnumerable<RelaisCase> cases)
    {
        var kept = new List<RelaisCase>();
        foreach (var group in cases)
        {
            var members = group.Also.Prepend(group.Ticket).Where(t => t.Best is { } solution && !Only(solution)).ToList();
            if (members.Count > 0) kept.Add(new(members[0], members.Skip(1).ToList(), group.Precise && members[0] == group.Ticket));
        }
        return kept;
    }

    /// <summary>The entry itself records that the ticket was closed or resolved.</summary>
    internal static bool States(string text)
    {
        var normalized = Normalize(text);
        return Closed.IsMatch(normalized) || IsShortClosure(normalized);
    }

    private static bool IsShortClosure(string text) =>
        (text.Contains("reponse", StringComparison.Ordinal) || text.Contains("retour", StringComparison.Ordinal))
        && ShortClosure.IsMatch(string.Join(' ', Token.Matches(text).Select(m => m.Value)));

    internal static bool Only(RelaisSolutionRow row) => Only(string.Concat(row.Parts.Select(p => p.Excerpt)));

    private static string Normalize(string text)
    {
        var normalized = Regex.Replace(TicketLibraryResolutionService.RelaisNormalize(text), @"[^\S\r\n]+", " ", RegexOptions.CultureInvariant);
        normalized = NamedTicket.Replace(SolutionHeader.Replace(normalized, ""), "$1 $2");
        // Preserve numbers and codes everywhere except a ticket reference. They can be technical facts.
        return Regex.Replace(normalized, @"\b(?:ticket|dossier|demande|reference|numero de (?:ce|cette|la|notre) \[?\p{L}+\]?)\s*#?\s*\d+\b", "ticket", RegexOptions.CultureInvariant);
    }

    internal static bool Only(string text)
    {
        var normalized = Normalize(text);
        if (IsShortClosure(normalized)) return true;
        if (!Closed.IsMatch(normalized)) return false;
        normalized = Regex.Replace(normalized, @"\baujourd['’]hui\b", "aujourdhui", RegexOptions.CultureInvariant);
        foreach (var clause in normalized.Split(['.', '!', '?', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var phrase = Signature.Replace(string.Join(' ', Token.Matches(clause).Select(m => m.Value)), "departement informatique");
            var reopening = Reopen.IsMatch(phrase);
            var administrative = Closed.IsMatch(phrase) || reopening || NoReply.IsMatch(phrase)
                || phrase is "si le probleme perdure" or "si le probleme persiste";
            var words = (reopening ? Reopen.Replace(phrase, "demande") : phrase).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!words.All(administrative ? Administrative.Contains : Courtesy.Contains)) return false;
        }
        return true;
    }
}
