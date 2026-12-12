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
    // « Un agent signale … : retrouvez ce dossier. » The search request closes the sentence; the subject precedes it.
    private static readonly Regex TrailingFind = new(@"^(?<sujet>.{8,}?)\s*[:;,.]\s*(?:peux-tu\s+|pouvez-vous\s+|merci de\s+)?(?:retrouve[rz]?|trouve[rz]?|cherche[rz]?|recherche[rz]?)(?:-le|-la|-moi)?\s+(?:ce|cet|cette|le|la)\s+(?:ticket|incident|dossier|demande|signalement)\s*[?!.]*$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);
    // « Un agent signale que … » names who reports the incident, not what to search for.
    private static readonly Regex Reporter = new(@"^(?:(?:un|une|l['’]|le|la|mon|ma|notre|nos|les|des)\s*)?(?:agents?|utilisat(?:eur|rice)s?|collegues?|personnes?|usagers?|clients?)\b(?:\s+[\p{L}'’-]+){0,3}?\s+(?:signal\w*|indiqu\w*|dit|disent|expliqu\w*|rapport\w*|ecri\w*|precis\w*)\s+(?:que\s+|qu['’]\s*)",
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
        var text = TicketLibraryResolutionService.RelaisNormalize(RelaisMessage.Read(question).Query);
        var trailingFind = TrailingFind.Match(TicketLibraryResolutionService.RelaisNormalize(question));
        if (trailingFind.Success) text = "je cherche le dossier " + trailingFind.Groups["sujet"].Value.Trim();
        var match = Listing.Match(text);
        if (!match.Success || OtherFilters.IsMatch(text)) return null;
        var tail = match.Groups["sujet"].Value;
        var state = match.Groups["etat"].Value;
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
        var subject = Lead.Replace(Reporter.Replace(Lead.Replace(tail.Trim(), ""), ""), "").Trim(' ', '?', '!', '.', ',');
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
