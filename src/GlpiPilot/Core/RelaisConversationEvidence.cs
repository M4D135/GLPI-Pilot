using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>History remains searchable without a generative model. Original events stay dated, attributed evidence.</summary>
internal static class RelaisConversationEvidence
{
    private static readonly Regex History = new(@"\bconversations?\b"
        + @"|\b(?:nos|notre|mes|mon|tes|ton|vos|votre|anciens?|anciennes?|pr[ée]c[ée]dents?|pr[ée]c[ée]dentes?)\s+(?:[ée]changes?|discussions?)\b"
        + @"|\b(?:on|nous)\s+(?:en\s+)?(?:avait|avions|a|avons)\s+(?:d[ée]j[àa]\s+)?(?:parl[ée]|discut[ée]|[ée]voqu[ée]|abord[ée]|dit|d[ée]cid[ée])\b"
        + @"|\b(?:on\s+s['’](?:[ée]tait|est)|nous\s+nous\s+(?:[ée]tions|sommes)|nous\s+(?:[ée]tions|sommes)[- ]nous)\s+(?:d[ée]j[àa]\s+)?(?:dit|parl[ée]|promis|mis\s+d['’]accord)\b"
        + @"|\b(?:avions|avons)[- ]nous\s+(?:d[ée]j[àa]\s+)?(?:parl[ée]|discut[ée]|[ée]voqu[ée]|abord[ée]|dit|d[ée]cid[ée])\b"
        + @"|\b(?:je|tu)\s+(?:t['’]avais|m['’]avais)\s+dit\b"
        + @"|\b(?:te\s+souviens|souviens[- ]toi|rappelle[- ]toi|tu\s+te\s+rappelles)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static bool Requested(string question) => History.IsMatch(question);

    internal static async Task<RelaisLocalAnswer> SearchAsync(RelaisConversationArchive? archive, string question, CancellationToken ct)
    {
        if (archive is null) return new("empty", "La recherche dans les conversations conservées est indisponible dans cet espace. Vérifiez la mémoire et le composant KBZA.", [])
            { StopReason = "Historique indisponible ; aucun ancien échange supposé." };
        try
        {
            var matches = await archive.Search(question, ct).ConfigureAwait(false);
            if (matches.Count == 0) return new("empty", "Je n’ai retrouvé aucun passage correspondant dans les conversations indexées et accessibles. Précisez le sujet ou quelques mots employés.", [])
                { StopReason = "Aucun passage correspondant dans le périmètre interrogé." };
            var sources = matches.Take(4).ToList();
            // Read the surrounding exchange of the leading result, including an adjacent answer or correction.
            var surrounding = await archive.Read(matches[0].Key, ct).ConfigureAwait(false);
            sources.AddRange(surrounding.Where(source => sources.All(existing => existing.Key != source.Key)).Take(4));
            if (!await archive.Current(sources, ct).ConfigureAwait(false)) return new("changed", "L’historique ou ses droits ont changé pendant la recherche. Relancez la question pour lire les passages actuels.", [])
                { StopReason = "Les anciens extraits n’ont pas été réutilisés." };
            return new("sources", "Voici les échanges conservés retrouvés, avec leur contexte. Ils décrivent ce qui a été dit à cette date ; ils ne confirment pas à eux seuls l’état actuel.", [])
            {
                Points = sources.Select(source => new RelaisLocalPoint(source.Key, source.Text, []) { Conversation = source }).ToList(),
                Steps = [new("Recherche dans les anciennes conversations, puis lecture des échanges voisins du premier résultat et nouvelle vérification des sources.")],
                StopReason = "Passages originaux datés et attribués.", Examined = sources.Count,
                Thread = RelaisThread.After(null, "Conversations conservées", question, string.Join("\n\n", sources.Select(source => source.EvidenceText)), sources.Select(source => source.Key))
            };
        }
        catch (Exception error) when (RelaisRecall.Unreadable(error) || error is TimeoutException)
        {
            ct.ThrowIfCancellationRequested();
            return new("empty", "L’historique des conversations n’a pas pu être vérifié pour cette question. Je ne peux pas affirmer ce qui avait été dit.", [])
                { StopReason = "Historique temporairement indisponible." };
        }
    }
}
