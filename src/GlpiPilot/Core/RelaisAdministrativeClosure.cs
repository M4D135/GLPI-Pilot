using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>A completed ticket can identify an earlier incident without recording how to fix it.</summary>
internal static class RelaisAdministrativeClosure
{
    private static readonly Regex Procedure = new(@"\b(comment|solution|procedure|remede|remplacer|remplace|reglage|corriger|correctif|manipulation|quelle manip|redemarr\w*|prescrit\w*|conseill\w*|quelle suite|quelle action|quelle intervention|quelle etape|quel geste)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Record = new(@"\b(?:(?:retrouv\w*|je cherche)(?:-moi)? (?:un|le|les|des|ce|ces) (?:ticket|incident|dossier)s?|(?:quels?|quelles?) (?:ticket|incident|dossier)s?|(?:quel (?:est|etait) le |quel )statut|(?:est-il|a-t-il) (?:ete )?(?:clos|cloture|ferme|resolu)|(?:quand|pourquoi|qui)\b.{0,50}\b(?:clos|clotur\w*|ferm\w*))\b", RegexOptions.CultureInvariant);
    private static readonly Regex Token = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant);
    private static readonly Regex NamedTicket = new(@"\b(ticket|dossier) [\w@#.-]{1,32} (est (?:clos|cloture|ferme|resolu))\b", RegexOptions.CultureInvariant);
    private const string Reopening = @"(?:(?:ouvrir|rouvrir|reprendre) (?:un |une |le |la |ce |cette )?(?:nouveau |nouvelle )?(?:ticket|dossier|demande)"
        + @"|(?:faire|creer|deposer|soumettre) (?:une nouvelle demande|un nouveau ticket))";
    private static readonly Regex Reopen = new(@"\b" + Reopening + @"\b", RegexOptions.CultureInvariant);
    private static readonly Regex ReopenInvitation = new(
        @"(?:\A|(?<=[.!;\r\n]))[ \t]*si (?:le|votre) probleme (?:persiste|perdure)(?:\s*[,;:]\s*|\s+)"
        + @"(?:merci (?:de |d )(?:bien vouloir )?|nous vous invitons a |vous pouvez )?" + Reopening
        + @"(?=[ \t]*(?:[.!;\r\n]|\z))", RegexOptions.CultureInvariant);
    // Only skip a leading GLPI date and short author field with a clear end. A sentence may follow on the same line.
    private const string AuthorWord = @"[\p{L}\[\(][\p{L}\p{N}.'’_@()\[\]-]{0,39}";
    private static readonly Regex SolutionHeader = new(
        @"\Asolution *[·•] *(?:\d{4}-\d{2}-\d{2}|\d{1,2}[/.-]\d{1,2}[/.-]\d{4})(?:[ t](?:a )?\d{1,2}:\d{2}(?::\d{2})?)?"
        + @" *[·•] *" + AuthorWord + "(?: " + AuthorWord + @"){0,3} *(?::|[·•]|\r?\n)", RegexOptions.CultureInvariant);
    private static readonly Regex NoReply = new(@"\b(?:sans|aucune?|(?:absence|faute|pas(?: eu| recu)?) de) (?:reponses?|retours?)\b", RegexOptions.CultureInvariant);
    // The channel used to assist someone and a generic success statement do not
    // tell us what was done. Recognise whole phrases, never isolated words like
    // "poste", "main" or "distance" that could occur in a technical instruction.
    private static readonly Regex Contact = new(
        @"\b(?:(?:conversation|entretien|echange|appel) telephonique"
        + @"|(?:prise (?:en|de) main|intervention) a distance(?: sur (?:le|votre|son|ce) poste(?: de travail)?)?)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Outcome = new(
        @"\b(?:probleme|incident|souci|dysfonctionnement) (?:(?:est|etant|a (?:bien )?ete) )?(?:bien |desormais |maintenant )?(?:resolu|regle)\b",
        RegexOptions.CultureInvariant);
    // A standalone label can omit the ticket noun. Match the entire label, never a fragment of a technical observation.
    private const string Silence = @"(?:sans|faute de|en l absence de) (?:reponse|retour)(?: du demandeur| de l utilisateur| de votre part)?";
    private const string CaseName = @"(?:(?:le|la|ce|cette|votre) )?(?:ticket|dossier|incident|demande)";
    private const string Disposition = @"(?:sans suite|administrati(?:f|ve)|pour doublon|a la demande (?:du demandeur|de l utilisateur)|" + Silence + ")";
    private static readonly Regex ShortClosure = new(
        @"\A(?:bonjour )?(?:(?:" + CaseName + @" (?:est |a ete )?)?(?:clos|close|cloturee?|fermee?|fermeture) " + Disposition
        + @"|" + Silence + @" nous (?:cloturons|fermons) " + CaseName + @")"
        + @"(?: apres (?:une|deux|trois|plusieurs|[1-9]) relances?)?\z", RegexOptions.CultureInvariant);
    private static readonly Regex Signature = new(@"\bdepartement (?:de la )?production informatiques?\b", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Courtesy = new("bonjour bonsoir merci bien bonne fin journee soiree egalement aussi salutation salutations sinceres meilleures cordialement madame monsieur personne equipe le la les de du des centre service services support assistance bureau departement guichet informatique informatiques technique techniques techniciens correspondant correspondants".Split(' '), StringComparer.Ordinal);
    // Keep consent and greetings separate from the technical vocabulary. A line break or
    // punctuation between the agreement, the closing sentence and the sign-off is immaterial.
    private static readonly Regex Consent = new(
        @"\b(?:(?:votre|son) (?:accord|validation|confirmation)|(?:accord|validation|confirmation) (?:du demandeur|de la demandeuse|de l utilisateur|de l utilisatrice|du client)|comme convenu|suite a notre echange(?: telephonique)?)\b",
        RegexOptions.CultureInvariant);
    private static readonly Regex ShortConsentClosure = new(
        @"\b(?:(?:clos|close|cloturee?|fermee?|fermeture) (?:avec|apres|suite a|sur) (?:l |la )?accord|accord (?:pour (?:la )?cloture|de cloture))\b",
        RegexOptions.CultureInvariant);
    private static readonly Regex Salutation = new(
        @"\A(?:(?:je vous souhaite|nous vous souhaitons|en vous souhaitant) (?:une? )?)?(?:(?:egalement|aussi) )?"
        + @"(?:tres )?(?:bon|bonne|agreable) (?:fin de )?(?:journee|soiree|apres midi|week end|weekend)"
        + @"(?: a vous| a toute l equipe)?(?: aussi| egalement)?\z",
        RegexOptions.CultureInvariant);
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
        allons aussi clore desormais egalement fermeture j ai present presente procede confirmation
        annule annulee annulation autre autres cliente delai demandeuse doublon doublons inactivite lors responsable utilisateur utilisatrice
        """).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
    private static readonly Regex Closed = new(
        @"\b(?:(?:ticket|dossier|incident|demande) (?:a (?:donc )?ete |est |sera )?(?:donc |desormais )?(?:clos|close|cloture[er]?|ferme[er]?|resolue?)"
        + @"|(?:clos|clore|clotur(?:e|er|ons)|ferm(?:e|er|ons|eture)) (?:donc )?(?:de )?(?:(?:ce|cette|votre|notre|le|la|du) )?(?:presente? )?(?:ticket|dossier|demande|incident))\b",
        RegexOptions.CultureInvariant);

    // GLPI often writes a closure without naming the ticket: "Clôture automatique : …", "Fermeture.", "Doublon d'une autre
    // demande". Another object, as in "fermeture du client", is a symptom. These phrases only make a clause administrative:
    // every other word must still belong to the closed vocabulary, so a documented action keeps the whole solution eligible.
    private const string Noun = @"(?:ticket|dossier|demande|incident)s?";
    private const string Closing = @"(?:clos|close|cloturee?|fermee?|annulee?|fermeture|annulation)";
    private static readonly Regex MannerOfClosure = new(@"\b(" + Closing + @"|cloturons|fermons)"
        + @"(?: (?:automatique(?:ment)?|administrati(?:f|ve|vement)|definitive(?:ment)?|d office|en masse|par (?:defaut|lot|le systeme)))+\b", RegexOptions.CultureInvariant);
    private static readonly Regex BareClosure = new(@"\A(?:" + Closing + "(?: (?:du|de la|de ce|de cette|de votre) " + Noun + ")?"
        + @"(?= (?:sans|faute|pour|suite|apres|en l absence|absence|aucune?|doublon|depuis|aujourdhui)\b|\z)"
        + "|" + CaseName + @" (?:est |a ete )?(?:annulee?|(?:un |en )?doublon)\b|(?:un |en )?doublon\b)", RegexOptions.CultureInvariant);
    // Reasons whose words are ambiguous one by one. "Deux relances du service" or "30 jours" alone may be technical facts.
    private static readonly Regex Reason = new(@"\b(?:"
        + @"(?:(?:apres|malgre) )?(?:\d{1,3}|une?|deux|trois|quatre|cinq|six|dix|plusieurs|nos) relances?(?= (?:sans|aupres|de l utilisat|du demandeur|de la demandeuse|nous|le|la|ce|votre)\b|\z)"
        + @"|relances? (?:restees? )?sans (?:reponse|retour|suite)"
        + @"|(?:depuis|apres|sous)(?: plus de)? (?:\d{1,3}|une?|deux|trois|quatre|cinq|six|dix|quinze|vingt|trente) (?:jours?|semaines?|mois)(?: (?:ouvres?|calendaires?))?"
        + @"(?= (?:d inactivite|sans (?:reponse|retour)|nous)\b|\z)"
        + @"|(?:deja )?(?:traitee?|suivie?|signalee?) (?:dans|sur|via|avec) (?:le|la|l|un|une)(?: autre)? " + Noun
        + @"|(?:revue|tri|nettoyage|purge|archivage)(?: (?:periodique|mensuel(?:le)?|annuel(?:le)?|hebdomadaire|trimestriel(?:le)?|semestriel(?:le)?))? (?:des|de|du)"
        + "(?: (?:anciens|anciennes|vieux|vieilles))? " + Noun + "(?: (?:anciens?|anciennes?|obsoletes?|inacti(?:fs?|ves?)|en attente))?"
        + "|ne s est (?:pas|plus|jamais) manifestee?|ne (?:repond|donne) (?:pas|plus)(?: suite)?|n a (?:pas|plus|jamais) (?:repondu|donne suite)|injoignable"
        + @"|sans (?:action|traitement|objet|diagnostic))\b", RegexOptions.CultureInvariant);
    // "Résolu." or "OK" as the entire text: a state without a method.
    private static readonly Regex BareResult = new(
        @"\A(?:c est |tout est )?(?:resolue?|reglee?|terminee?|traitee?|fait|ok|ras|rien a signaler|sans objet|sans suite)\z", RegexOptions.CultureInvariant);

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
        return Closed.IsMatch(normalized) || IsShortClosure(normalized) || WithConsent(normalized) || Phrases(normalized).Any(p => BareClosure.IsMatch(p));
    }

    /// <summary>A step that only closes the ticket. A short "OK" stays a step of a procedure.</summary>
    internal static bool ClosingStep(string step) => Only(step) && !WithoutMethod(Phrases(Normalize(step)));

    private static List<string> Phrases(string normalized) =>
        Regex.Replace(normalized, @"\baujourd['’]hui\b", "aujourdhui", RegexOptions.CultureInvariant)
            .Split(['.', '!', '?', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(clause => MannerOfClosure.Replace(Signature.Replace(string.Join(' ', Token.Matches(clause).Select(m => m.Value)), "departement informatique"), "$1"))
            .ToList();

    private static bool WithoutMethod(List<string> phrases) => BareResult.IsMatch(string.Join(' ',
        phrases.Where(line => line.Length > 0 && !Salutation.IsMatch(line) && !line.Split(' ').All(Courtesy.Contains))));

    private static bool WithConsent(string text) => text.Contains("accord", StringComparison.Ordinal) &&
        ShortConsentClosure.IsMatch(Consent.Replace(string.Join(' ', Token.Matches(text).Select(m => m.Value)), "accord"));

    private static bool IsShortClosure(string text)
    {
        if (!text.Contains("clo", StringComparison.Ordinal) && !text.Contains("ferm", StringComparison.Ordinal)) return false;
        // A short label often has a separate greeting or signature. Ignore only
        // entire courtesy lines, never a technical detail appended to the label.
        var phrases = RelaisHistoryProof.Sentences(text)
            .Select(line => Signature.Replace(string.Join(' ', Token.Matches(line).Select(m => m.Value)), "departement informatique"))
            .Where(line => !Salutation.IsMatch(line) && !line.Split(' ').All(Courtesy.Contains));
        return ShortClosure.IsMatch(string.Join(' ', phrases));
    }

    internal static bool Only(RelaisSolutionRow row) => Only(string.Concat(row.Parts.Select(p => p.Excerpt)));

    // For assessment only. Never change the native body, citation or digest. Do
    // not remove a conditional technical instruction or a report of a real failure.
    internal static string WithoutReopenInvitation(string text)
    {
        if (!text.Contains("persiste", StringComparison.OrdinalIgnoreCase) &&
            !text.Contains("perdure", StringComparison.OrdinalIgnoreCase)) return text;
        var plain = TicketLibraryResolutionService.RelaisNormalize(text).Replace('’', ' ').Replace('\'', ' ');
        return ReopenInvitation.Replace(plain, " ");
    }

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
        var phrases = Phrases(normalized);
        // A result without a method must not be used as a remedy, but it does not
        // prove a ticket was closed either. Keep States() specific to closure.
        if (WithoutMethod(phrases)) return true;
        if (!Closed.IsMatch(normalized) && !WithConsent(normalized) && !Outcome.IsMatch(normalized)
            && !phrases.Any(p => BareClosure.IsMatch(p) || Closed.IsMatch(p))) return false;
        foreach (var clause in phrases)
        {
            var phrase = clause;
            if (Salutation.IsMatch(phrase)) continue;
            var contact = Contact.IsMatch(phrase);
            if (contact) phrase = Contact.Replace(phrase, "intervention");
            var outcome = Outcome.IsMatch(phrase);
            if (outcome) phrase = Outcome.Replace(phrase, "probleme resolu");
            var consent = Consent.IsMatch(phrase);
            if (consent) phrase = Consent.Replace(phrase, "accord");
            var reopening = Reopen.IsMatch(phrase);
            var reason = BareClosure.IsMatch(phrase) || Reason.IsMatch(phrase);
            var administrative = contact || outcome || consent || reason || Closed.IsMatch(phrase) || ShortConsentClosure.IsMatch(phrase) || reopening || NoReply.IsMatch(phrase)
                || phrase is "si le probleme perdure" or "si le probleme persiste" or "si votre probleme perdure" or "si votre probleme persiste";
            if (reason) phrase = Reason.Replace(phrase, "demande");
            var words = (reopening ? Reopen.Replace(phrase, "demande") : phrase).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!words.All(administrative ? Administrative.Contains : Courtesy.Contains)) return false;
        }
        return true;
    }
}
