using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>One ticket as this audience is allowed to see it. An observation without a solution has an empty Solution.</summary>
internal sealed record RelaisAttributionItem(string Key, string TicketId, string Title, string Problem, string Solution)
{
    internal string? Confirmation { get; init; }
    internal static RelaisAttributionItem Of(RelaisTicketView ticket, bool publicOnly) => new(ticket.Document.Key,
        publicOnly ? "" : ticket.Document.Seed.Ticket.Id, publicOnly ? "" : ticket.Document.Seed.Title,
        publicOnly ? "" : RelaisTicketView.Description(ticket.Document), ticket.Excerpt);
}
internal sealed record RelaisAttributionChoice(IReadOnlyList<int> Evidence, IReadOnlyList<int> Nearby, bool Exclusive, string Unconfirmed, bool Grounded)
{
    /// <summary>The tickets the message rules out: no part of the answer, in any mode. The rest of the search is unchanged.</summary>
    internal IReadOnlyList<int> Excluded { get; init; } = [];
}

internal static class RelaisAttribution
{
    // « ticket 4 512 » is the ticket 4512, and not the ticket 4. « ticket 4512, 3 postes sont touchés » names one ticket.
    private const string TicketId = @"(?<id>[0-9]{1,3}(?:[ \u00A0\u202F.][0-9]{3})+|[0-9]{1,20})\b";
    private static readonly Regex TicketIds = new(@"(?:\b(?:tickets?|dossiers?|incidents?|demandes?|fiches?|interventions?)\s*(?:glpi\s*)?(?:n[o°º]?\s*|numero\s*)?\s*#?\s*|#)" + TicketId + @"(?:\s*(?:,|et|ou)\s*#?\s*(?![0-9]{1,2}\s+[a-z]{4,})" + TicketId + ")*", RegexOptions.CultureInvariant);
    private static readonly Regex QualifiedCode = new(@"\b(?:codes?(?:\s+d['’]erreurs?)?|erreurs?)\s*(?:n[o°º]\s*)?[:=]?\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex ExcludedReference = new(@"\b(?:pas|ni|sauf|hormis|hors|except[ée]?|exclu(?:re|s|e|es|ant|ons|ez|ent)?)\s+(?:(?:de|du|des|le|la|les|ce|cet|ces|pour|au|aux)\s+)*$", RegexOptions.CultureInvariant);
    private const string Omission = @"(?:oubli\w*|ignor\w*|ecart\w*|exclu\w*|omet\w*)";
    // Only a negation of the use of a ticket rules it out: « ne cite pas », « ce n’est pas », « je ne parle pas du ticket 42 ». « Ne ferme
    // surtout pas le ticket 42 » forbids an action and « je ne trouve pas le ticket 42 » asks for it: both still speak of that ticket.
    private const string Use = @"(?:(?:utilis|emplo|cit|mentionn|evoqu|parl|reparl|montr|affich|propos|donn|inclu|consider|reten|retien|repren|prend|pren|compt|demand|redemand|concern|pens|cherch|regard|souhait|voul|veu|ouvr|compar)\w*|sers|sert|servez|lis|lit|lisez|lire|est|etait|etaient|sont|sera|agit|agissait|vise)";
    private const string Handling = @"(?:ferm|clos|clotur|rouvr|supprim|modifi|chang|touch|comment|affect|assign|attribu|valid|annul|archiv|trait|trouv|retrouv|vois|voit|voyez|compren|connai)\w*";
    private static readonly Regex KeptReference = new(@"\b(?:" + Omission + @"\s+(?:surtout\s+)?pas|(?:pas|sans)\s+" + Omission
        + @"|n['’]est-(?:ce|il|elle)\s+pas"
        + @"|n(?:e\s+|['’])(?:(?:me|te|se|nous|vous|lui|leur|les?|la|y|en)\s+|[mtsl]['’])*(?!" + Use + @"\b)\p{L}+(?:-\p{L}+)*\s+(?:(?:surtout|donc|toujours)\s+)?pas"
        + @"|" + Handling + @"\s+(?:surtout\s+)?pas)\s+(?:(?:de|du|des|le|la|les|ce|cet|ces|pour|au|aux)\s+)*$", RegexOptions.CultureInvariant);
    private static readonly Regex OtherNumbers = new(@"(?<![\p{L}\p{N}])(?:[0-9]{1,3}(?:\.[0-9]{1,3}){3}|[0-9]{1,2}(?:\s*[/.-]\s*)[0-9]{1,2}(?:\s*[/.-]\s*)[0-9]{2,4}|[0-9]{4}(?:\s*[/.-]\s*)[0-9]{1,2}(?:\s*[/.-]\s*)[0-9]{1,2}|[0-9]{2}(?:[\s.-]+[0-9]{2}){4}|[0-9]{3}[\s.-]+[0-9]{3}[\s.-]+[0-9]{4})(?![\p{L}\p{N}])", RegexOptions.CultureInvariant);
    private static readonly Regex SameTicket = new(@"\b(?:(?:ce|cet)\s+(?:meme\s+)?(?:ticket|dossier|incident)\b|(?:du|le|au) meme (?:ticket|dossier|incident)|(?:ticket|dossier|incident)\s+(?:precedent|cite|mentionne|ci-dessus))", RegexOptions.CultureInvariant);
    private static readonly Regex Qualified = new(@"\b(?:apres|une fois|suite a|a la suite de|a l.issue de|lorsque|quand)\b", RegexOptions.CultureInvariant);
    private static readonly Regex NextStep = new(@"\b(?:suite|etape|geste|conseill\w*|ensuite|prochaine?\s+action|que\s+faire|que\s+faut.il)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Duration = new(@"\b(?:quel(?:le)?\s+(?:delai|duree|mecanisme)|combien de temps|pendant combien|sous quel delai)\b", RegexOptions.CultureInvariant);
    private static readonly Regex TimeEvidence = new(@"\b(?:synchronis\w*|propag\w*|replic\w*|traitement differe|en arriere.plan|instantan\w*|immediat\w*|attendre|attente|prend\w*\s+(?:du|un peu de)\s+temps|peut\s+prendre|\d+\s*(?:s|min|h|secondes?|minutes?|heures?|jours?))\b", RegexOptions.CultureInvariant);
    private static readonly Regex QuantityAsked = new(@"\b(?:combien de (?:secondes|minutes|heures|jours)|(?:delai|duree) (?:exact\w*|precis\w*|chiffr\w*))\b", RegexOptions.CultureInvariant);
    private static readonly Regex Quantity = new(@"\b(?:\d+(?:[,.]\d+)?|une?|deux|trois|quatre|cinq|dix|quinze|trente)\s*(?:s|min|h|secondes?|minutes?|heures?|jours?)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Action = new(@"\b(?<action>(?:mis(?:e?s?)?|mettre)\s+a\s+jour|actualis\w*|remplac\w*|chang\w*|redemarr\w*|relanc\w*|reinitialis\w*|reinstall\w*|desinstall\w*|install\w*|supprim\w*|ajout\w*|branch\w*|debranch\w*|desactiv\w*|activ\w*|associ\w*|rattach\w*|nettoy\w*|restaur\w*)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Confirms = new(@"\b(?:confirm\w*|prescrit\w*|recommand\w*|attest\w*|effectivement|a.t.il|a.t.elle|indiqu\w*\s+(?:avoir|que)|a ete|ont ete|a.remplace|a.redemarre)\b", RegexOptions.CultureInvariant);
    private static readonly Regex ReservedConsequence = new(@"\b(?:sans (?:pour autant )?(?:presumer|supposer|deduire|conclure|affirmer|garantir|prejuger)|independamment de (?:la question|savoir))\b", RegexOptions.CultureInvariant);
    private static readonly Regex OpenOperation = new(@"\b(?:quelle (?:operation|action|intervention|manipulation)|quel geste)\b", RegexOptions.CultureInvariant);
    private static readonly Regex DoneOperation = new(@"\b(?:ce qui a ete (?:fait|realise|effectue|entrepris)|qu.est.ce qui a ete (?:fait|realise|effectue))\b", RegexOptions.CultureInvariant);
    // « Comment le dossier a-t-il été clos ? » asks for the closure written in the entry, not for a repair.
    private static readonly Regex ClosureAsked = new(@"\b(?:comment|de quelle (?:maniere|facon)|dans quelles? (?:conditions?|circonstances?)|pourquoi)\b[^?]{0,60}\b(?:clos|close|clotur\w*|ferme\w*)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Reported = new(@"\b(?:consign\w*|document\w*|not[ée]\w*|mentionn\w*|enregistr\w*|rapport\w*|effectue\w*|realis\w*|solution)\b", RegexOptions.CultureInvariant);
    private static readonly Regex RequestsInstruction = new(@"\b(?:quelle manipulation|quel geste (?:prescrit|recommand|conseill)\w*|(?:consign|instruction|procedur|etap)e?s? (?:a suivre|a appliquer)|(?:prescri|preconi|conseill|recommand)\w*)\b", RegexOptions.CultureInvariant);
    private static readonly Regex RequiresExecution = new(@"\b(?:(?:effectu|realis|appliqu|accompli|execut|entrepri)\w*|(?:a|ont|avait|avaient)[ -](?:t[ -])?(?:ils?|elles?) (?:bien )?fait|faite?s?)\b", RegexOptions.CultureInvariant);
    private static readonly Regex WrittenInstruction = new(@"^(?:(?:ne |n['’])?(?:(?!assez\b)[\p{L}]{3,}ez|faites)\b|(?:il faut|vous devez|il convient de)\s+\p{L}+(?:er|ir|re)\b)", RegexOptions.CultureInvariant);
    private static readonly Regex OpenOutcome = new(@"\b(?:quel (?:resultat|bilan)|quelle (?:issue|conclusion))\b", RegexOptions.CultureInvariant);
    private static readonly Regex AsksForCause = new(@"\b(?:caus\w*|permis|provoqu\w*|origine|grace a|pourquoi|comment|a pu|aurait)\b", RegexOptions.CultureInvariant);
    private static readonly Regex PossibleOutcome = new(@"\b(?:si|sous reserve|a condition|suppos\w*|sembl\w*|peut.etre|pourrait|aurait)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Outcome = new(@"\b(?:(?:ticket|dossier|incident|probleme|panne|dysfonctionnement)\b[^.;!?\n]{0,80}?\b(?:est|a ete) (?:bien )?(?:resolu\w*|corrig\w*|repar\w*)|(?:service|fonctionnement|acces) (?:est|a ete) (?:bien )?retabli|fonctionne (?:de nouveau|a nouveau))\b", RegexOptions.CultureInvariant);
    private static readonly Regex NominalUpdate = new(@"\b(?:la|une|cette|sa|de|les|des)\s+$", RegexOptions.CultureInvariant);
    private static readonly Regex DoneAfter = new(@"^\s*(?:(?:de|du|des|d['’]|sur)\s*(?:[\p{L}\p{N}'’-]+\s*){1,5})?(?:(?:a|ont|avait|avaient)\s+(?:bien\s+|deja\s+)?ete\s+|(?:est|sont)\s+)?(?:bien\s+|deja\s+)?(?:effectue\w*|realise\w*|termine\w*|acheve\w*)\b", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex DoneBefore = new(@"\b(?:a|ont|avait|avaient)(?:\s+bien|\s+deja)?\s+(?:ete\s+|(?:effectue|realise|termine|acheve)\s+(?:la|le|une?|sa|son|les)\s+)?$", RegexOptions.CultureInvariant);
    private static readonly Regex Proposed = new(@"\b(?:il faut|necessaire|a prevoir|a effectuer|recommand\w*|devr\w*|propos\w*|prevu\w*|preconis\w*|planifi\w*|a faire|a verifier|a confirmer)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Unperformed = new(@"\b(?:pas|jamais|aucune?s?|absence (?:de|d['’])|sans succes|surtout pas|inutile|inutil\w*|interdit\w*|non effectue\w*|annul\w*|envisag\w*|hypothe\w*|pourrait|aurait pu|si besoin)\b", RegexOptions.CultureInvariant);
    private static readonly Regex RequestedObjectEnd = new(@"[,;:.!?]|\b(?:est|sont|a ete|pour|selon|et|car|apres|avant|dans le (?:ticket|dossier)|en vue de|afin)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Clauses = new(@"[.;!?\n]|\b(?:mais|puis|tandis que|alors que)\b", RegexOptions.CultureInvariant);
    private static readonly Regex SeparateOperation = new(@",|\b(?:et|avec|sans)\s+(?=(?:la|le|les|une?|aucune?s?|mon|ma|son|sa|notre|leur|cette|ce)\b)", RegexOptions.CultureInvariant);
    private static readonly Regex Words = new(@"[\p{L}\p{N}]+(?:[-_][\p{L}\p{N}]+)*", RegexOptions.CultureInvariant);
    internal static readonly Regex Alternatives = new(
        @"\b(?:compar(?:e[rz]?|ons|aisons?|ati(?:fs?|ves?))|versus|alternatives?|(?:plusieurs|différents?|différentes?|tous les|toutes les|autres)\s+(?:cas|sources|tickets|solutions|pistes|méthodes|procédures))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> EmptyObject = new(("quel quelle quels quelles quoi comment pourquoi technicien techniciens technicienne agent agents ticket tickets incident dossier " +
        "prescrit prescrite prescrire confirme confirment confirmation selon indique effectue fait faut fait-il ici avoir ensuite exactement exact etape suite meme cette ce cet").Split(' '), StringComparer.Ordinal);

    private static readonly Regex Elliptical = new(@"(?:^|\b)(?:le detail|les details|plus de details|toujours pareil|toujours le meme probleme|(?:ca|cela) n.a pas suffi|une autre (?:solution|piste)|une alternative|autre chose|ca ne marche (?:toujours )?pas|et maintenant|et ensuite)\s*[?.!]*$", RegexOptions.CultureInvariant);

    private static readonly Regex Comparative = new(@"^(?:et\s+)?(?:lequel|laquelle|lesquels|lesquelles)\s+(?:des\s+(?:deux|trois|quatre|cinq|six|sept|huit|neuf|dix|\d+)|de\s+ces\s+(?:tickets|dossiers|incidents|solutions))[ \t]*[?!]*[ \t]*(?:\r?\n|$)", RegexOptions.CultureInvariant);
    private static bool ComparesCited(string question, IReadOnlyList<string> keys) =>
        Comparative.IsMatch(Normalize(question)) && keys.Where(RelaisAnswer.IsTicket).Distinct(StringComparer.Ordinal).Take(2).Count() == 2;

    internal static string ForThread(string question, RelaisThread? thread)
    {
        if (thread is null || thread.IsOpen || ReferencedIds(question).Count > 0) return question;
        var comparison = ComparesCited(question, thread.Cited);
        if (!comparison && !Elliptical.IsMatch(Normalize(question))) return question;
        // Only the operator's earlier issue supplies the missing subject. A previous model answer is never evidence.
        var subject = thread.Root.Length > 0 ? thread.Root : thread.Question;
        return question + (comparison ? "\n" : " ") + WithoutReferences(subject);
    }

    private sealed record Reference(string Id, int Start, int Length, bool Excluded);

    private static List<Reference> References(string question)
    {
        var text = Normalize(question);
        var numbers = OtherNumbers.Matches(text);
        var references = new List<Reference>();
        foreach (Match mention in TicketIds.Matches(text))
        {
            if (mention.Value[0] == '#' && QualifiedCode.IsMatch(text[..mention.Index])) continue;
            var before = text[..mention.Index];
            // Negating an omission keeps the reference positive.
            var excluded = ExcludedReference.IsMatch(before) && !KeptReference.IsMatch(before);
            var start = mention.Index;
            foreach (Capture capture in mention.Groups["id"].Captures)
            {
                var end = capture.Index + capture.Length;
                // A list separator does not turn the beginning of another numeric value into a ticket.
                if (!numbers.Any(number => capture.Index < number.Index + number.Length && end > number.Index)
                    && string.Concat(capture.Value.Where(char.IsAsciiDigit)).TrimStart('0') is { Length: > 0 } id)
                    references.Add(new(id, start, end - start, excluded));
                start = end;
            }
        }
        return references;
    }

    private static string WithoutReferences(string question)
    {
        var text = Normalize(question).ToCharArray();
        foreach (var reference in References(question)) Array.Fill(text, ' ', reference.Start, reference.Length);
        return new(text);
    }

    // A reference can also say which ticket must be left out.
    internal static bool HasReference(string question) => References(question).Count > 0;

    internal static IReadOnlyList<string> ReferencedIds(string question)
    {
        var references = References(question);
        var excluded = references.Where(r => r.Excluded).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        return references.Where(r => !r.Excluded && !excluded.Contains(r.Id)).Select(r => r.Id).Distinct(StringComparer.Ordinal).ToList();
    }

    internal static bool ContinuesTicket(string question) => SameTicket.IsMatch(Normalize(question));

    // « Et l’accès a-t-il été rétabli ensuite ? », « Il a reçu son matériel finalement ? » : a question on what followed the exchange
    // before, naming no ticket. Another subject, other tickets or a failure leave that exchange.
    private static readonly Regex Following = new(@"^(?:et|mais|puis|ensuite|apres (?:ca|cela)|du coup|donc|finalement|au final|entre-temps)\b|\b(?:finalement|au final|du coup|entre-temps|depuis (?:ca|cela)|ensuite)\b|^(?:c['’]est|tout est|ca y est)\s+(?:bien\s+)?(?:regle|fait|bon|resolu|repare|termine|ok|fini|arrange)\b", RegexOptions.CultureInvariant);
    // « Y a encore un souci, je fais quoi ? » states a failure before it asks; « Y a-t-il encore un souci ? » asks what became of the ticket.
    private static readonly Regex Elsewhere = new(@"^(?:(?:et|mais|bon|non|la|ben|euh)[\s,]+)*(?:il\s+)?y\s?a\s+(?:encore|toujours)\b[^?]*[,;:.]|^(?:et|mais)\s+(?:sinon|autrement)\b|\b(?:autres?(?!\s+(?:sens|cote|bout|direction|extremite)\b)|ailleurs|nouveau ticket|nouvelle demande)\b|\bne (?:marche|fonctionne|passe)\w*\s+(?:toujours\s+)?(?:pas|plus)\b|\bn.a (?:pas|rien) (?:suffi|marche|fonctionne|change)\b|\b(?:toujours (?:pareil|le meme)|sans succes|pas mieux)\b", RegexOptions.CultureInvariant);

    // What a follow-up may ask about the same ticket without naming it: whether it is settled, for whom, since when.
    private static readonly HashSet<string> Settling = ("bon bonne ok regle reglee fait faite termine terminee fini finie resolu resolue repare reparee arrange arrangee "
        + "cote part ordre rentre rentree revenu revenue normal normale normalement fonctionnel fonctionnelle "
        + "tout toute tous personne utilisateur utilisatrice agent demandeur demandeuse collegue beneficiaire concerne concernee situation suite "
        + "maintenant depuis encore toujours bien finalement ensuite statut etat avancement nouvelles reponse traite traitee pris prise charge cours effectue effectuee "
        + "desormais dorenavant actuellement present enfin alors donc deja hier aujourd hui matin soir jour jours semaine super merci parfait genial top cool bravo voila tiens allez dites dis bah ben bref ah oh eh hein euh hum ouf zut mince okay oui non accord daccord marche fonctionne fonctionnent remarche refonctionne operationnel operationnelle retabli retablie debloque debloquee repond acces recu recue livre livree installe installee servi servie satisfait satisfaite content contente clos close ferme fermee cloture cloturee valide validee confirme confirmee probleme souci demande dossier ticket affaire intervention retour point employe employee salarie salariee stagiaire usager usagere client cliente requerant requerante interesse interessee monsieur madame ca cela")
        .Split(' ').Select(TicketLibraryResolutionService.RelaisCanonical).ToHashSet(StringComparer.Ordinal);
    private static readonly Regex Inverted = new(@"^(?:est-ce|\p{L}+(?:-t)?-(?:il|elle|ils|elles|on|vous|tu|je|nous))$", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Elided = new(["qu", "lorsqu", "puisqu", "jusqu"], StringComparer.Ordinal);

    // A question right after one on a named ticket stays on it unless it brings in something of its own: a new word that an article or a
    // preposition makes a thing (« l’imprimante », « sur Teams »), one that opens the question, or a request for a procedure. Elsewhere
    // a new word says what became of the ticket (« est-elle désormais régularisée », « a-t-il pu se reconnecter »), and « son » is
    // said of the person of that ticket.
    private static readonly HashSet<string> Introduces = ("le la les l un une des du de d au aux en ce cet cette ces mon ma mes ton ta tes notre nos votre vos quel quelle quels quelles "
        + "chaque plusieurs aucun aucune meme memes sur sous dans avec sans pour par chez vers entre contre cote concernant concerne que qu si quand dossier ticket probleme souci demande affaire intervention")
        .Split(' ').ToHashSet(StringComparer.Ordinal);
    // Filtered adjectives and numerals keep the determiner or possessive before them (« la nouvelle imprimante », « son nouveau casque »).
    private static readonly HashSet<string> Qualifies = ("nouveau nouvel nouvelle nouveaux nouvelles ancien ancienne anciens anciennes vieux vieil vieille "
        + "petit petite petits petites grand grande grands grandes gros grosse bon bonne bons bonnes mauvais mauvaise seul seule seuls seules "
        + "premier premiere premiers premieres deuxieme deuxiemes second seconde seconds secondes troisieme troisiemes dernier derniere derniers dernieres "
        + "prochain prochaine prochains prochaines double doubles simple simples propre propres vrai vraie vrais vraies deux trois quatre cinq six sept huit neuf dix")
        .Split(' ').Select(TicketLibraryResolutionService.RelaisCanonical).ToHashSet(StringComparer.Ordinal);
    private static readonly Regex Asking = new(
        @"^(?:(?:et|mais|alors|donc|puis|du coup)\s+)*(?:(?!(?:comment|pourquoi)\s+(?:est-ce\s+qu['’]\s*)?(?:(?:il|elle|ils|elles)\b|(?:[ns]['’]\s*)?\p{L}+(?:-t)?-(?:il|elle|ils|elles)\b))(?:comment|pourquoi|ou|que|quoi)\b|(?:(?:peut|doit|pouvait|devait)-on|peux-tu|pouvez-vous|pouvons-nous|dois-tu|devez-vous|devons-nous|faut-il|il faut|(?:on|tu|vous|nous)\s+(?:peut|peux|pouvez|pouvons|doit|dois|devez|devons))\b)|\b(?:je|j)\b",
        RegexOptions.CultureInvariant);
    private static readonly Regex Tokens = new(@"\bmots?\s+de\s+passe\b|[\p{L}\p{N}]+(?:[-_][\p{L}\p{N}]+)*|[,;:.!?]", RegexOptions.CultureInvariant);
    // « De ton côté », « du côté de l’agent »: whose side it is, not a thing of its own, so the question stays on its ticket.
    private static readonly Regex OwnSide = new(@"\b(?:de|du)\s+(?:mon|ma|mes|ton|ta|tes|son|sa|ses|notre|nos|votre|vos|leur|leurs)\s+c[ôo]t[ée]\b|\bdu\s+c[ôo]t[ée]\s+de\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool BringsIn(string question, HashSet<string> foreign)
    {
        if (Asking.IsMatch(question)) return true;
        var previous = "";
        // « Et Outlook ? » opens with it; between two verbs, « et » introduces nothing.
        question = Regex.Replace(question, @"^(?:(?:et|ou|mais|alors|donc|puis|du coup)\s+)+", "", RegexOptions.CultureInvariant);
        foreach (Match token in Tokens.Matches(question))
        {
            // Read as one word, as the terms of a question are.
            var key = TicketLibraryResolutionService.RelaisCanonical(token.Value.Any(char.IsWhiteSpace) ? "mot-de-passe" : token.Value);
            if (foreign.Contains(key)
                && (previous.Length == 0 || !char.IsLetter(previous[0]) || Introduces.Contains(previous))) return true;
            if (!Qualifies.Contains(key) || token.Value == "nouveau" && previous is "de" or "a" or "vers")
                previous = token.Value;
        }
        return false;
    }

    /// <summary>« Est-ce que c’est bon pour la personne concernée ? » right after a question on a named ticket: each of its words asks
    /// whether the matter is settled or comes from that question, so it stays on that ticket.</summary>
    internal static bool StaysOn(string question, string previous)
    {
        // An accent typed apart from its letter reads like the same letter.
        (question, previous) = (question.Normalize(System.Text.NormalizationForm.FormC), previous.Normalize(System.Text.NormalizationForm.FormC));
        if (!Normalize(question).Trim().EndsWith('?') || Leaves(question)) return false;
        // The possessif is taken for a word of its own: « de votre côté » and « du côté de » say whose side it is, not a thing.
        var asked = OwnSide.Replace(question, " ").Trim();
        var before = TicketLibraryResolutionService.RelaisQueryTerms(previous).Select(t => t.Key).ToList();
        var words = TicketLibraryResolutionService.RelaisQueryTerms(asked)
            .Where(t => !Inverted.IsMatch(Normalize(t.Text)) && !Elided.Contains(Normalize(t.Text))).Select(t => t.Key).ToList();
        var foreign = words.Where(word => !Settling.Contains(word) && !before.Any(b => Shared(b, word))).ToList();
        if (foreign.Count == 0) return true;
        if (words.Count > 8) return false;
        // Without its accent, « à Lyon » would read as « a régularisé ».
        return !BringsIn(Normalize(asked.Replace("à ", "vers ", StringComparison.OrdinalIgnoreCase)).Trim(), foreign.ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>The message names a ticket, asks for others, or says that the answer did not help: it leaves the exchange before.</summary>
    internal static bool Leaves(string question) => ReferencedIds(question).Count > 0 || Elsewhere.IsMatch(Normalize(question).Trim());

    private static bool Shared(string a, string b)
    {
        if (a == b) return true;
        var length = Math.Min(6, Math.Min(a.Length, b.Length));
        return length >= 5 && string.CompareOrdinal(a, 0, b, 0, length) == 0;
    }

    internal static bool FollowsOn(string question) =>
        Following.IsMatch(Normalize(question).Trim()) && StaysOn(question, "");

    // These are normalised *terms*, not snippets or ticket titles that a particular installation happens to use.
    private static string Normalize(string text) => TicketLibraryResolutionService.RelaisNormalize(text);
    private static string Term(string key)
    {
        if (key.StartsWith("activat", StringComparison.Ordinal) || key == "activ") return "activ";
        if (key.StartsWith("synchronis", StringComparison.Ordinal)) return "synchronis";
        return key;
    }
    private static string[] Terms(string text) => TicketLibraryResolutionService.RelaisQueryTerms(text).Select(t => Term(t.Key)).ToArray();
    private static string[] BodyTerms(string text) => TicketLibraryResolutionService.RelaisContentWords(text).Select(Term).ToArray();
    private static string Family(string form) => form switch
    {
        _ when form.EndsWith("a jour", StringComparison.Ordinal) || form.StartsWith("actualis", StringComparison.Ordinal) => "actualiser",
        _ when form.StartsWith("remplac") || form.StartsWith("chang") => "remplacer",
        _ when form.StartsWith("redemarr") || form.StartsWith("relanc") => "redémarrer",
        _ when form.StartsWith("associ") || form.StartsWith("rattach") => "associer",
        _ => ActionStem(form)
    };
    private static readonly string[] ActionStems = ["reinitialis", "reinstall", "desinstall", "install", "supprim", "ajout", "branch", "debranch", "desactiv", "activ", "nettoy", "restaur"];
    private static string ActionStem(string form) => ActionStems.First(stem => form.StartsWith(stem, StringComparison.Ordinal));

    // For a presupposed action, co-occurrence in the whole ticket is not a relation. Check its own clause and object.
    private static string[] ObjectWords(string text) => Terms(text).Where(k => !EmptyObject.Contains(k) && k.Any(char.IsLetter)).ToArray();
    private static string[] ObjectAfter(string text, int start)
    {
        var tail = RequestedObjectEnd.Split(text[start..], 2)[0];
        return ObjectWords(tail);
    }
    // A short entry may reuse only terms from its title. For an explicitly requested ticket,
    // a completed operation written in its Solution can still be read and checked against the question.
    private static IEnumerable<string> OperationClauses(string solution) =>
        Clauses.Split(Normalize(solution)).SelectMany(clause => SeparateOperation.Split(clause));

    internal static bool RecordedOperation(string solution) => OperationClauses(solution).Any(clause =>
        !Unperformed.IsMatch(clause) && !Proposed.IsMatch(clause) && Action.Matches(clause).Any(action => CompletedAt(clause, action)));

    // A question about the entry itself does not assert a consequence explicitly left open.
    private static string MainQuestion(string text) => ReservedConsequence.Split(Normalize(text), 2)[0];
    internal static bool AsksForRecordedOutcome(string question)
    {
        var main = MainQuestion(question);
        return OpenOutcome.IsMatch(main) && !AsksForCause.IsMatch(main) && !Action.IsMatch(main);
    }

    internal static bool RecordedOutcome(string solution) => Regex.Matches(Normalize(solution), @"[^.!?;\n]+[.!?;]?")
        .Select(match => match.Value).Any(sentence => !sentence.EndsWith('?') && !PossibleOutcome.IsMatch(sentence)
            && !Unperformed.IsMatch(sentence) && !Proposed.IsMatch(sentence) && Outcome.IsMatch(sentence));

    private static bool CompletedAt(string clause, Match action) =>
        DoneAfter.IsMatch(clause[(action.Index + action.Length)..]) || DoneBefore.IsMatch(clause[..action.Index]);

    private static bool SupportsAction(string solution, string family, string[] target, bool completed)
    {
        foreach (var clause in OperationClauses(solution))
        {
            if (Unperformed.IsMatch(clause) || completed && Proposed.IsMatch(clause)) continue;
            var actions = Action.Matches(clause);
            for (int i = 0; i < actions.Count; i++)
            {
                var action = actions[i];
                if (Family(action.Value) != family) continue;
                if (family == "actualiser" && completed && !CompletedAt(clause, action)) continue;
                if (target.Length == 0) return true;
                var end = i + 1 == actions.Count ? clause.Length : actions[i + 1].Index;
                var direct = ObjectAfter(clause[..end], action.Index + action.Length);
                if (direct.FirstOrDefault() == target[0] && target.All(direct.Contains)) return true;
                // Passive or telegraphic form, e.g. « le ventilateur a été remplacé » or « ventilateur remplacé ».
                var previous = clause[(i == 0 ? 0 : actions[i - 1].Index + actions[i - 1].Length)..action.Index];
                var passive = Regex.Replace(previous, @"\b(?:a|ont|avait|avaient|est|sont|ete|bien|deja|finalement)\b", " ");
                var subject = Regex.Split(passive.Split(',')[^1], @"\b(?:du|de|des|pour|sur)\b")[0];
                if ((direct.Length == 0 || Regex.IsMatch(clause[(action.Index + action.Length)..end], @"^\s+par\b"))
                    && target.All(ObjectWords(subject).Contains)) return true;
            }
        }
        return false;
    }

    private sealed record Fit(int Index, int Coverage, int Pairs, bool Mechanism, bool Action);

    // A passive claim can name a whole compound subject. Only an unqualified complete source
    // sentence can satisfy this route; matching “la batterie” inside another noun phrase cannot.
    private static bool ExactPassiveStatement(string question, string solution)
    {
        var asked = Regex.Match(question, @"\b(?:que\s+|qu['’])(?<fact>[^;?!.]+\b(?:a|ont|avait|avaient) (?:bien )?ete \p{L}+[^;?!.]*)[?!.]*$");
        if (!asked.Success) return false;
        var text = Normalize(solution);
        if (Unperformed.IsMatch(text) || Proposed.IsMatch(text) || PossibleOutcome.IsMatch(text)) return false;
        static string Spacing(string value) => Regex.Replace(value.Trim().Replace('’', '\''), @"\s+", " ");
        var claim = Spacing(asked.Groups["fact"].Value);
        return Regex.Matches(text, @"[^.!?;\n]+[.!?;]?").Any(match => !match.Value.EndsWith('?')
            && Spacing(match.Value.TrimEnd('.', '!', ';')) == claim);
    }

    private static bool LiteralStatement(string question, string solution)
    {
        var asked = Regex.Match(question, @"\b(?:que\s+|qu['’])(?<fact>[^?;]+)");
        if (!asked.Success) return false;
        static string Phrase(string text) => " " + string.Join(' ', Words.Matches(Normalize(text)).Select(m => m.Value)) + " ";
        var fact = asked.Groups["fact"].Value;
        return Terms(fact).Length >= 2 && Phrase(solution).Contains(Phrase(fact), StringComparison.Ordinal);
    }

    private static readonly HashSet<string> General = BodyTerms("dossier ticket incident support agent technicien intervention étape suite action procédure problème réglage exact conseil précis appareil logiciel faire").ToHashSet(StringComparer.Ordinal);
    private static readonly HashSet<string> TimingWords = BodyTerms("délai durée mécanisme combien temps seconde minute heure jour laisser terminer attendre chiffré précis après").ToHashSet(StringComparer.Ordinal);
    private static bool Acronym(string form, string text) => form.Length >= RelaisThresholds.AcronymCharacters && char.IsUpper(form[0])
        && form.All(c => char.IsUpper(c) || char.IsDigit(c)) && text.Any(char.IsLower);

    // Drop a neighbour sharing only weak terms when another ticket covers the same terms and a more specific one.
    // Separate requested details and sources substantiating the same named component retain their attribution.
    private static RelaisAttributionChoice Ordinary(string question, IReadOnlyList<RelaisAttributionItem> items, IReadOnlyList<int> inScope,
        IReadOnlyList<int> available, IReadOnlyList<string> ids, bool continuation)
    {
        var forms = TicketLibraryResolutionService.RelaisForms(question);
        var keys = Terms(question).Where(k => !General.Contains(k)).ToHashSet(StringComparer.Ordinal);
        if (keys.Count == 0 || continuation && keys.Count < 2) return new(available, [], false, "", false);
        var asksForTitle = Regex.IsMatch(Normalize(question), @"\b(?:titre|intitule)\b");
        var matches = inScope.Select(i =>
        {
            var item = items[i];
            var visible = item.Title + "\n" + item.Problem + "\n" + item.Solution;
            var wording = TicketLibraryResolutionService.RelaisForms(visible);
            var shared = wording.Keys.Where(k => keys.Contains(Term(k))).ToHashSet(StringComparer.Ordinal);
            var body = BodyTerms(item.Problem + "\n" + item.Solution).Any(keys.Contains);
            var technical = shared.Any(k => forms.TryGetValue(k, out var surface) && (Acronym(surface, question) || Acronym(wording[k], visible)));
            var title = asksForTitle && keys.All(BodyTerms(item.Title).Contains);
            return (Index: i, Shared: shared, Body: body || title, Exact: ids.Contains(item.TicketId), Named: technical);
        }).ToList();
        var named = matches.Where(m => m.Named).ToList();
        var strong = matches.Where(m => m.Shared.Count >= 2).ToList();
        var keep = matches.Where(m => m.Exact || m.Shared.Count > 0 && (m.Named
            || !named.Any(a => m.Shared.IsSubsetOf(a.Shared)) && (m.Shared.Count > 1 || !strong.Any(a => m.Shared.IsProperSubsetOf(a.Shared))))).ToList();
        // One matching word in the title may identify a product, but cannot establish a multi-term incident or its remedy.
        return new(keep.Where(m => available.Contains(m.Index) && (m.Exact || m.Body || m.Shared.Count >= 2 || keys.Count <= 2 || m.Named))
            .Select(m => m.Index).ToList(),
            keep.Where(m => m.Body || m.Exact).Select(m => m.Index).ToList(), false, "", false);
    }

    internal static bool NeedsWiderRead(string question)
    {
        var q = Normalize(question);
        return Duration.IsMatch(q) || QuantityAsked.IsMatch(q) || NextStep.IsMatch(q) && (Qualified.IsMatch(q) || Action.IsMatch(q));
    }

    /// <summary>A word of the house and what it means ask for the same thing: what either wording supports is kept.</summary>
    internal static RelaisAttributionChoice Choose(string question, IReadOnlyList<string> previousTicketKeys, IReadOnlyList<RelaisAttributionItem> items, RelaisRecall? recall, bool broad = false)
    {
        var choice = Choose(question, previousTicketKeys, items, broad);
        foreach (var other in (recall?.Rewordings(question) ?? []).Select(said => Choose(said, previousTicketKeys, items, broad)))
            choice = choice with
            {
                Evidence = choice.Evidence.Union(other.Evidence).ToList(), Nearby = choice.Nearby.Union(other.Nearby).ToList(),
                Unconfirmed = choice.Unconfirmed.Length == 0 || other.Unconfirmed.Length == 0 ? "" : choice.Unconfirmed, Grounded = choice.Grounded || other.Grounded
            };
        return choice;
    }
    internal static RelaisAttributionChoice Choose(string question, IReadOnlyList<string> previousTicketKeys, IReadOnlyList<RelaisAttributionItem> items, bool broad = false)
    {
        var excluded = References(question).Where(r => r.Excluded).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        if (excluded.Count == 0) return Select(question, previousTicketKeys, items, broad);
        var left = Enumerable.Range(0, items.Count).Where(i => excluded.Contains(items[i].TicketId)).ToList();
        var indices = Enumerable.Range(0, items.Count).Except(left).ToList();
        var choice = Select(question, previousTicketKeys, indices.Select(i => items[i]).ToList(), broad);
        return choice with { Evidence = choice.Evidence.Select(i => indices[i]).ToList(), Nearby = choice.Nearby.Select(i => indices[i]).ToList(), Excluded = left };
    }

    private static RelaisAttributionChoice Select(string question, IReadOnlyList<string> previousTicketKeys, IReadOnlyList<RelaisAttributionItem> items, bool broad)
    {
        var normalized = Normalize(question);
        var ids = ReferencedIds(question);
        var comparison = ids.Count == 0 && ComparesCited(question, previousTicketKeys);
        // A parenthetical reference can be requested alongside a separately named subject.
        var exclusive = comparison || ids.Count > 0 && !Regex.IsMatch(normalized, @"\(\s*(?:ticket|dossier|incident)\s") || ids.Count == 0 && ContinuesTicket(question);
        var inScope = Enumerable.Range(0, items.Count).Where(i => !exclusive || (ids.Count > 0
            ? ids.Contains(items[i].TicketId) : previousTicketKeys.Contains(items[i].Key))).ToList();
        var fit = !exclusive && items.Count > 0 ? new RelaisRemedyFit(question) : null;
        var available = inScope.Where(i => !string.IsNullOrWhiteSpace(items[i].Solution) &&
            (fit is null || ids.Contains(items[i].TicketId) || !fit.Conflicts(items[i].Solution, items[i].Confirmation))).ToList();
        if (comparison) return new(available, inScope, true, available.Count == 0 ? "Je ne dispose pas de passage vérifié pour les tickets cités." : "", false);
        if ((broad || Alternatives.IsMatch(question)) && !exclusive) return new(available, inScope, false, "", false);

        if (exclusive)
        {
            var main = MainQuestion(question);
            if (ClosureAsked.IsMatch(main) && !Action.IsMatch(main))
            {
                var closing = available.Where(i => RelaisAdministrativeClosure.States(items[i].Solution)).ToList();
                return new(closing, inScope, true, closing.Count > 0 ? "" : inScope.Count == 0 ? "Je ne dispose pas de passage vérifié pour le dossier indiqué."
                    : "Le dossier indiqué ne précise pas comment il a été clos.", closing.Count > 0);
            }
            var asksOutcome = AsksForRecordedOutcome(main);
            var asksOperation = (OpenOperation.IsMatch(main) && Reported.IsMatch(main) || DoneOperation.IsMatch(main)) && !AsksForCause.IsMatch(main) && !Action.IsMatch(main);
            if (asksOutcome || asksOperation)
            {
                // A written instruction can answer what the operator was told to do, never whether they carried it out.
                var instruction = asksOperation && RequestsInstruction.IsMatch(main) && !RequiresExecution.IsMatch(main);
                var recorded = available.Where(i => asksOutcome ? RecordedOutcome(items[i].Solution) : RecordedOperation(items[i].Solution)
                    || instruction && !RelaisAdministrativeClosure.Only(items[i].Solution)
                        && OperationClauses(items[i].Solution).Any(clause => WrittenInstruction.IsMatch(clause.Trim()))).ToList();
                return new(recorded, inScope, true, recorded.Count > 0 ? "" : "Le dossier indiqué ne donne pas de passage qui établisse ce fait.", recorded.Count > 0);
            }
        }
        var action = Action.Match(normalized);
        var claim = exclusive && action.Success;
        var target = claim ? ObjectAfter(normalized, action.Index + action.Length) : [];
        if (claim && target.Length == 0 && Confirms.IsMatch(normalized)
            && !(action.Value.StartsWith("mise", StringComparison.Ordinal) && NominalUpdate.IsMatch(normalized[..action.Index])))
        {
            var before = Regex.Split(normalized[..action.Index], @"[,;:!?]").Last();
            var subject = Regex.Replace(before, @"\b(?:a-t-il|a-t-elle|ont-ils|ont-elles|a|ont|bien|deja|ete|est|sont)\b", " ");
            target = ObjectWords(subject);
        }
        // A request for the action itself (« que conseille ce ticket après l’ajout ? ») does not assert that the context action was the fix.
        var asksAction = claim && (Confirms.IsMatch(normalized) || Regex.IsMatch(normalized, @"\b(?:faut.il|faut|doit.on|doit|comment|quel(?:le)?\s+(?:logiciel|appareil|composant))\b"));
        if (asksAction)
        {
            var completed = Regex.IsMatch(normalized, @"\b(?:avoir|a.t.il|a.t.elle|a ete|ont ete|effectue)\b") && !Regex.IsMatch(normalized, @"\b(?:prescrit\w*|conseill\w*|recommand\w*)\b");
            var related = available.Where(i => !RelaisAdministrativeClosure.Only(items[i].Solution) && (SupportsAction(items[i].Solution, Family(action.Value), target, completed)
                || ExactPassiveStatement(normalized, items[i].Solution))).ToList();
            return new(related, inScope, true, related.Count == 0 ? "Je ne peux pas confirmer cette action à partir du dossier indiqué." : "", related.Count > 0);
        }
        if (exclusive && !action.Success && Confirms.IsMatch(normalized))
        {
            var literal = available.Where(i => LiteralStatement(normalized, items[i].Solution)).ToList();
            return new(literal, inScope, true, literal.Count == 0 ? "Je ne peux pas confirmer cette affirmation à partir du dossier indiqué." : "", literal.Count > 0);
        }
        if (exclusive) return new(available, inScope, true, available.Count == 0 ? "Je ne dispose pas de passage vérifié pour le dossier indiqué." : "", false);

        var quantified = QuantityAsked.IsMatch(normalized);
        var duration = Duration.IsMatch(normalized) || quantified;
        var conditional = NeedsWiderRead(question);
        if (!duration && !conditional) return Ordinary(question, items, inScope, available, ids, previousTicketKeys.Count > 0);
        var requested = Terms(question);
        var requestedSubjects = TicketLibraryResolutionService.RelaisQueryTerms(question).Where(t => t.Subject).Select(t => Term(t.Key)).ToHashSet(StringComparer.Ordinal);
        var domain = requested.Where(k => !General.Contains(k) && !TimingWords.Contains(k) && !Action.IsMatch(k)).ToHashSet(StringComparer.Ordinal);
        var pairs = requested.Zip(requested.Skip(1), (a,b) => (a,b)).ToHashSet();
        var fits = available.Where(i => !RelaisAdministrativeClosure.Only(items[i].Solution)).Select(i =>
        {
            var item = items[i];
            var solution = BodyTerms(item.Solution);
            var shared = requested.Intersect(solution).Count();
            // Count co-occurrences in one short phrase of the actual solution. A title alone cannot establish the action.
            var linked = new HashSet<(string, string)>();
            foreach (var sentence in Clauses.Split(Normalize(item.Solution)))
            {
                var terms = Words.Matches(sentence).SelectMany(m => BodyTerms(m.Value)).ToList();
                linked.UnionWith(terms.Zip(terms.Skip(1), (a,b) => (a,b)).Where(pairs.Contains));
            }
            var about = BodyTerms(item.Title + " " + item.Problem + " " + item.Solution);
            var inTopic = requestedSubjects.Count > 0 ? about.Any(requestedSubjects.Contains) : domain.Count > 0 && about.Any(domain.Contains);
            var solutionText = Normalize(item.Solution);
            return new Fit(i, shared, linked.Count, inTopic && (quantified ? Quantity.IsMatch(solutionText) : TimeEvidence.IsMatch(solutionText) || Quantity.IsMatch(solutionText)),
                Action.IsMatch(Normalize(item.Solution)) || Regex.IsMatch(Normalize(item.Solution), @"\b(?:il faut|necessaire|doit|permet|requis)\b"));
        }).ToList();
        var supported = duration ? fits.Where(f => f.Mechanism && (f.Coverage > 0 || Terms(items[f.Index].Title + " " + items[f.Index].Problem).Intersect(requested).Count() >= 2)).ToList()
            : fits.Where(f => f.Action && f.Pairs > 0 && f.Coverage >= 3).ToList();
        if (supported.Count == 0)
        {
            // A vague temporal expression is not itself a requirement for a particular action.
            var ordinary = Ordinary(question, items, inScope, available, ids, previousTicketKeys.Count > 0);
            return duration ? ordinary with { Evidence = [], Unconfirmed = quantified ? "Les passages disponibles ne donnent pas de durée chiffrée pour cette demande." : "" } : ordinary;
        }
        var best = supported.Max(f => f.Pairs);
        var idsKept = supported.Where(f => f.Pairs == best).OrderByDescending(f => f.Coverage).Select(f => f.Index).ToList();
        return new(idsKept, idsKept, false, "", true);
    }
}
