using System.Globalization;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>A request to find incident records, including open ones, is answered from their symptoms.</summary>
internal static class RelaisIncidentIntent
{
    internal sealed record Request(string Text, IReadOnlyList<int> StatusCodes);

    private const string State = @"resolus? (?:ou|et) (?:clos|clotures?)|(?:encore )?ouverts?|non resolus?|en cours(?: \(?(?:attribues?|planifies?)\)?)?|en attente|nouveaux?|nouveau|attribues?|planifies?|resolus?|clos|clotures?";
    private static readonly Regex TrailingState = new(@"(?:,?\s+(?:(?:qui sont|de statut|avec le statut|au statut|uniquement|seulement)\s+)?)(?<etat>" + State + @")\s*[?!.]*$", RegexOptions.CultureInvariant);
    private static readonly Regex OtherFilters = new(@"\b(?:technicien\w*|groupes?|assignes? (?:a|au)|attribues? (?:a|au)|demandeurs?|beneficiaires?|priorites?|categories?|dates?|depuis|hier|aujourd['’]hui|semaine|mois|(?:avant|apres|entre) le (?:\d|lundi|mardi|mercredi|jeudi|vendredi|samedi|dimanche)\w*|20\d{2})\b", RegexOptions.CultureInvariant);

    private static readonly Regex Listing = new(
        @"^(?:(?:dans\s+)?quel(?:le)?s?\s+|(?:(?:je\s+(?:cherche|recherche)|(?:peux-tu\s+|pouvez-vous\s+)?(?:retrouve[rz]?|trouve[rz]?|cherche[rz]?|liste[rz]?|montre[rz]?)(?:-moi)?|je\s+(?:veux|souhaite)\s+(?:retrouver|chercher|lister))\s+(?:(?:tous?\s+)?(?:les?|la|des|une?|d['’]anciens)\s+)))" +
        @"(?:tickets?|incidents?|dossiers?|depannages?|signalements?|demandes?)\b(?:\s+(?<etat>" + State + @"))?\s*(?<sujet>.*)$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);
    private const string Noun = @"(?:tickets?|incidents?|dossiers?|demandes?|signalements?)";
    // Whether a ticket exists, which one it is, whether it was opened or reported, or a request to find it.
    private const string Exists = @"(?:est-ce qu['’]il y a|est-ce qu['’]il existe|s['’]il y a|s['’]il existe|y a[- ]t[- ]il|y-a-t-il|il y a|existe[- ]t[- ]il|il existe|avez-vous|vous avez|as-tu|tu as|on a|connaissez-vous|connais-tu|trouvez-vous|voyez-vous)\s+(?:deja\s+)?(?:eu\s+)?(?:un|une|des|d['’]autres|plusieurs|quelques)\s+" + Noun;
    private const string Which = @"(?:(?:dans|sous|avec|pour|a)\s+)?(?:quel(?:le)?s?|lequel|laquelle|lesquel(?:le)?s)\s+(?:(?:de ces|des)\s+)?" + Noun;
    private const string Opened = @"(?:est-ce qu['’]\s*)?(?:un|une|des)\s+" + Noun + @"\s+(?:a|ont)(?:[- ]t[- ](?:il|elle|ils|elles))?\s+(?:deja\s+)?ete\s+(?:ouvert|cree|fait|saisi|enregistre|declare|depose|signale)\w*";
    private const string Reported = @"(?:(?:est-ce qu['’]\s*)?(?:quelqu['’]un|un agent|un collegue|d['’]autres(?:\s+\p{L}+)?|on)\s+(?:l['’]\s*)?(?:a|ont)(?:[- ]t[- ](?:il|elle|ils|elles|on))?\s+(?:deja\s+)?(?:ouvert|cree|fait|saisi|depose|signale|remonte|declare)\w*(?:\s+(?:un|une|des|le|la|ce|cette)\s+" + Noun + @")?"
        + @"|(?:est-ce qu['’]\s*)?(?:(?:ca|cela|ce probleme|ce souci)\s+)?(?:a|ont)(?:[- ]t[- ](?:il|elle|ils|elles))?\s+(?:deja\s+)?ete\s+(?:signale|remonte|declare)\w*)";
    private const string Find = @"(?:peux-tu\s+|pouvez-vous\s+|pourriez-vous\s+|merci de\s+)?(?:me\s+)?(?:retrouve[rz]?|trouve[rz]?|cherche[rz]?|recherche[rz]?|donne[rz]?|indique[rz]?|montre[rz]?)(?:-le|-la|-les|-moi)?\s+(?:moi\s+)?(?:ce|cet|cette|ces|le|la|les|un|une|des)\s+(?:(?:numero|reference)\s+(?:du|de la|des)\s+)?" + Noun;
    // What may follow the request: the state asked for, and words pointing back to the description.
    private const string After = @"(?:\s+(?<etat>" + State + @"))?(?:\s+(?:a ce sujet|la[- ]dessus|sur ce sujet|sur ce point|sur ce probleme|pour (?:ca|cela)|qui en parle\w*|qui (?:le|la|les|en) (?:mentionne|decri|parle|trait)\w*|correspondant\w*|qui (?:y )?correspond\w*|similaires?|semblables?|de ce (?:type|genre)|comme (?:ca|celui-ci|celle-ci)|en parle\w*|parle\w* de (?:ca|cela)|(?:le|la|les|en) (?:mentionne|decri|trait)\w*|mentionne\w*|correspond\w*|concerne\w* (?:ca|cela)|traite\w* de (?:ca|cela)|s['’]y rapporte\w*|y fait reference|fait reference a (?:ca|cela)|(?:est-ce|c['’]est)\s+(?:signale|decrit|mentionne|consigne)\w*|(?:est|a ete|ont ete|sont)\s+(?:deja\s+)?(?:ouvert|cree|signale|enregistre)\w*|deja|encore|actuellement|en ce moment|svp|s['’]il (?:te|vous) plait))*";
    // « Un agent signale … : y a-t-il un ticket à ce sujet ? » The request closes the sentence; the subject precedes it.
    private static readonly Regex Narrated = new(@"^(?:(?:bonjour|bonsoir|salut)\b[\s,!.]*)?(?<sujet>.{8,}?)\s*[:;,.?!]+\s*(?<ask>(?:" + Exists + "|" + Which + "|" + Opened + "|" + Reported + "|" + Find + ")" + After + @")\s*[?!.]*$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);
    // « Y a-t-il un ticket sur … ? », « Quelqu’un a-t-il déjà signalé que … ? » The request opens the sentence.
    private static readonly Regex Asked = new(@"^(?:(?:bonjour|bonsoir|salut)\b[\s,!.]*)?(?:(?:je\s+(?:voudrais|veux|souhaite|souhaiterais|aimerais)\s+savoir|(?:pouvez-vous|peux-tu|pourriez-vous|pourrais-tu)\s+(?:me\s+)?(?:dire|indiquer|confirmer)|dites-moi|dis-moi)\s+)?(?<ask>(?:" + Exists + "|" + Opened + "|" + Reported + ")" + After
        + @")\s*,?\s*(?:(?:pour|sur|concernant|au sujet d(?:e|u|es)|a propos d(?:e|u|es)|lie(?:e|s|es)? a(?:u|ux)?|relati(?:f|fs|ve|ves) a(?:u|ux)?|que|qu['’]|qui (?:parle|concerne|mentionne|decri)\w*(?:\s+d(?:e|u|es))?)\s*)?(?<sujet>\S.{2,})$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);
    private static readonly Regex Statement = new(@"^(?:il y a|il existe|vous avez|tu as|on a)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Procedure = new(@"\b(?:comment|que faire|quoi faire|que dois-je faire|que faut-il faire|marche a suivre|procedure|quelle solution|une solution|la solution|des solutions|pourquoi|resoudre|corriger|reparer|depanner)\b", RegexOptions.CultureInvariant);
    private static readonly Regex People = new(@"\b(?:technicien\w*|groupes?|assignes? (?:a|au)|attribues? (?:a|au)|priorites?|categories?)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Settled = new(@"^(?:resolus?|clos|clotures?)(?:\s|$)", RegexOptions.CultureInvariant);
    // « Un agent signale que … », « Un collègue a un vieux téléphone … » name who reports or owns it, not what to search for.
    private static readonly Regex Reporter = new(@"^(?:(?:un|une|l['’]|le|la|mon|ma|notre|nos|les|des)\s*)?(?:nouv(?:eau|el|elle|eaux|elles)\s+)?(?:agents?|utilisat(?:eur|rice)s?|collegues?|personnes?|usagers?|clients?|arrivant\w*|stagiaires?)\b(?:\s+[\p{L}'’-]+){0,3}?\s+(?:(?:signal\w*|indiqu\w*|dit|disent|expliqu\w*|rapport\w*|ecri\w*|precis\w*)\s+(?:que\s+|qu['’]\s*)|(?:a|ont)\s+(?=(?:un|une|des|son|sa|ses|leur|leurs)\b))",
        RegexOptions.CultureInvariant);
    private static readonly Regex Lead = new(@"^(?:(?:qui|decrivent|mentionnent|concernent|parlent|portent|rapportent|ou|sur|relatifs?|lies?|concernant|portant|au sujet|le sujet|un probleme|le probleme|des problemes|d['’]un probleme|de la|de|du|des|une|un|les|le|la|au|aux|a)\b[\s'’:-]*)+",
        RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Vague = new(("""
        a aidez aide aider ai alors appareil au aujourd hui avez bloque bloquee bloques bloquent blocage bug ca ce cela cette ça
        c chez comment d de des dois du encore erreur est et faire fais faut fonctionne ici il impossible j je juste la le les
        m ma marche me meme mon ne nouveau nouvelle on panne pas peux peut plus probleme quoi rien s se souci soucis svp t toujours
        tu un une va veut vous y
        """).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
    private static readonly HashSet<string> Symptom = new("bloque bloquee bloques bloquent blocage bug erreur fonctionne impossible marche panne probleme souci soucis".Split(' '));
    private static readonly HashSet<string> Filler = new("incident incidents dossier dossiers ticket tickets depannage depannages probleme gens obliger oblige obligeait restait restaient meme apres avoir survenu survenus utilisaient leur leurs son ses notre nos vos votre mes mon ma sa elles ils nous rien deja".Split(' '));

    internal static RelaisLocalAnswer? Clarification(string question, bool hasContext)
    {
        if (hasContext || RelaisMessage.NamesTicket(question)) return null;
        var reading = RelaisMessage.Read(question);
        if (reading.Kind == RelaisMessage.Social) return null;
        var text = TicketLibraryResolutionService.RelaisNormalize(reading.Query.Length > 0 ? reading.Query : question);
        var words = Regex.Matches(text, @"[\p{L}\p{N}]+").Select(match => match.Value).ToList();
        if (!words.Any(Symptom.Contains) || !words.All(Vague.Contains)) return null;
        return new("describe", RelaisPrompts.Vague, [])
        {
            Talk = "describe", Thread = RelaisThread.After(null, RelaisPrompts.VagueSubject, question, RelaisPrompts.Vague, [])
        };
    }

    internal static Request? Query(string question)
    {
        if (RelaisMessage.NamesTicket(question) || RelaisConversationEvidence.Requested(question)) return null;
        var whole = TicketLibraryResolutionService.RelaisNormalize(question).Trim();
        // When and how the incident happened belong to the description that precedes the request, not to the filters of a listing.
        var narrated = Narrated.Match(whole);
        if (narrated.Success && Asks(whole, narrated.Groups["ask"].Value))
            return OtherFilters.IsMatch(narrated.Groups["ask"].Value) || People.IsMatch(narrated.Groups["sujet"].Value) ? null
                : Build(question, narrated.Groups["sujet"].Value, narrated.Groups["etat"].Value, true);
        var text = TicketLibraryResolutionService.RelaisNormalize(RelaisMessage.Read(question).Query);
        var match = Listing.Match(text);
        if (match.Success) return OtherFilters.IsMatch(text) ? null : Build(question, match.Groups["sujet"].Value, match.Groups["etat"].Value, false);
        var asked = Asked.Match(whole);
        return asked.Success && Asks(whole, asked.Groups["ask"].Value) && !OtherFilters.IsMatch(whole)
            ? Build(question, asked.Groups["sujet"].Value, asked.Groups["etat"].Value, true) : null;
    }

    // A question on how to fix keeps its resolution path; « il y a un ticket » without a question mark is a remark.
    private static bool Asks(string whole, string ask) => !Procedure.IsMatch(whole) && (whole.EndsWith('?') || !Statement.IsMatch(ask));

    private static Request? Build(string question, string tail, string state, bool worded)
    {
        var trailing = TrailingState.Match(tail);
        if (trailing.Success)
        {
            var suffix = trailing.Groups["etat"].Value;
            // "Le port ouvert" describes equipment. An isolated singular adjective needs an explicit status marker.
            if (suffix is not ("ouvert" or "resolu" or "cloture") || trailing.Length > suffix.Length + 2)
            {
                if (state.Length > 0 && state != suffix) return null;
                state = suffix;
                tail = tail[..trailing.Index];
            }
        }
        // Solved tickets asked for in these words are searched for their solution.
        if (worded && Settled.IsMatch(state)) return null;
        var subject = Lead.Replace(Reporter.Replace(Lead.Replace(tail.Trim(), ""), ""), "").Trim(' ', '?', '!', '.', ',', ':', ';');
        if (subject.Length > 2 && subject[0] == 'l' && subject[1] is '\'' or '’')
        {
            var at = CultureInfo.InvariantCulture.CompareInfo.IndexOf(question, subject, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
            // Keep a proper name such as L'Isle; only strip an article preceding a common noun.
            if (at >= 0 && char.IsLower(question, at + 2)) subject = subject[2..];
        }
        int[] codes = state switch
        {
            "" => [], "en cours" => [2,3], "en attente" => [4], "clos" or "cloture" or "clotures" => [6],
            "resolu" or "resolus" => [5], "nouveau" or "nouveaux" => [1],
            _ when state.Contains("attribue", StringComparison.Ordinal) => [2],
            _ when state.Contains("planifie", StringComparison.Ordinal) => [3],
            _ when state.Contains(" ou ", StringComparison.Ordinal) || state.Contains(" et ", StringComparison.Ordinal) => [5,6],
            _ => [1,2,3,4]
        };
        return new(subject, codes);
    }

    internal static async Task<RelaisLocalAnswer> FindAsync(TicketLibraryStore store, string installation, Request request,
        string question, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(installation) || RelaisChatPolicy.Current?.Audience == "user")
            return new("empty", "Sélectionnez une bibliothèque technique autorisée pour rechercher des incidents.", []);
        var terms = TicketLibraryResolutionService.RelaisQueryTerms(request.Text)
            .Where(t => !Filler.Contains(TicketLibraryResolutionService.RelaisNormalize(t.Text))).ToList();
        if (terms.Count == 0) return new("describe", "Quel symptôme, logiciel ou appareil souhaitez-vous rechercher dans les tickets ?", []);
        var keys = terms.Select(t => RelaisIncidentDescriptions.Key(t.Key)).ToHashSet(StringComparer.Ordinal);
        var subjects = terms.Where(t => t.Subject).Select(t => RelaisIncidentDescriptions.Key(t.Key)).ToHashSet(StringComparer.Ordinal);
        var events = terms.Where(t => RelaisIncidentDescriptions.IsEvent(t.Key)).Select(t => RelaisIncidentDescriptions.Key(t.Key)).ToHashSet(StringComparer.Ordinal);
        var patterns = terms.Select(RelaisIncidentDescriptions.Match).Where(p => p.Length > 0).Distinct().ToList();
        var candidates = await store.IncidentCandidateKeysAsync(installation, patterns, request.StatusCodes, ct).ConfigureAwait(false);
        // Family matches broaden recall. Among equally well supported descriptions, keep the full-text
        // rank of the user's own words instead of letting the ticket identifier decide.
        var literal = await store.SearchAsync(new() { Installation = installation, Text = string.Join(" ", terms.Select(t => t.Text)), Limit = 10 }, ct).ConfigureAwait(false);
        var literalRanks = literal.Rows.Select((row, index) => (row.Key, index)).ToDictionary(x => x.Key, x => x.index, StringComparer.Ordinal);
        var matches = new List<(int Coverage, int Subjects, int InPassage, RelaisTicketMention Mention)>();
        foreach (var key in candidates.Union(literalRanks.Keys, StringComparer.Ordinal))
        {
            var doc = await store.GetAsync(key, ct).ConfigureAwait(false);
            if (doc is null || doc.Installation != installation || !TicketLibraryRules.IsContentConfirmed(doc) || !doc.DetailComplete) continue;
            if (request.StatusCodes.Count > 0 && (doc.Seed.StatusCode is not int code || !request.StatusCodes.Contains(code))) continue;
            var title = RelaisIncidentDescriptions.Best(doc.Seed.Title, keys);
            var body = RelaisIncidentDescriptions.Best(RelaisTicketView.Description(doc), keys);
            var observed = body.Keys.Union(title.Keys).ToHashSet(StringComparer.Ordinal);
            var named = observed.Count(subjects.Contains);
            if (observed.Count == 0 || subjects.Count > 0 && named == 0 || events.Count > 0 && !body.Keys.Overlaps(events)) continue;
            var passage = body.Keys.Count > 0 ? new RelaisMentionPassage("Description du ticket", body.Text)
                : new RelaisMentionPassage("Titre du ticket", title.Text);
            var mention = new RelaisTicketMention(doc.Key, doc.Seed.Ticket, doc.Seed.Title, doc.Seed.LastModifiedAt) { Passages = [passage] };
            matches.Add((observed.Count, named, body.Keys.Count, mention));
        }
        var ranked = matches.OrderByDescending(m => m.Coverage).ThenByDescending(m => m.Subjects).ThenByDescending(m => m.InPassage)
            .ThenBy(m => literalRanks.GetValueOrDefault(m.Mention.Key, int.MaxValue)).ToList();
        var best = ranked.FirstOrDefault();
        var kept = ranked.TakeWhile(m => m.Coverage == best.Coverage && m.Subjects == best.Subjects && m.InPassage == best.InPassage)
            .Select(m => m.Mention).ToList();
        var message = kept.Count == 0 ? "Je n’ai pas trouvé de description correspondante dans les résultats examinés."
            : "Voici les tickets retrouvés dans la bibliothèque. Les passages ci-dessous décrivent les incidents signalés.";
        return new("incidents",message,[])
        {
            Similar=kept.Take(5).ToList(),SimilarCount=kept.Count,Examined=candidates.Count,
            Thread=RelaisThread.After(null,request.Text,question,message,[])
        };
    }
}
