using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    /// <summary>Title candidates only. Their texts never enter evidence until GLPI authorizes a live detail read.</summary>
    private async Task<IReadOnlyList<TicketSearchIndexHit>> RelaisIndexedTitlesAsync(RelaisTurn turn, string words, CancellationToken ct)
    {
        if (turn.User || string.IsNullOrWhiteSpace(words)) return [];
        var index = await TicketLibrary.ReadSearchIndexStateAsync(TicketSearchIndexSourceKey(), ct).ConfigureAwait(false);
        if (index.RunId.Length == 0 || index.Indexed == 0 || index.Installation != turn.Chat.Installation) return [];
        var scope = await Browser.ReadTicketSearchIndexScopeAsync(Settings.Copy(), ct).ConfigureAwait(false);
        if (index.Scope != scope)
        {
            turn.Trace("index", "L’index local appartient à un autre périmètre GLPI. Recherche dans la session actuelle.");
            return [];
        }
        var lexical = await TicketLibrary.SearchTicketIndexAsync(index.RunId, scope, words, 40, ct: ct).ConfigureAwait(false);
        var semantic = turn.Vector is null ? [] : (await TicketLibrary.SearchTicketIndexMeaningAsync(index.RunId, scope, turn.Vector, 40, ct).ConfigureAwait(false)).Items;
        var byKey = lexical.Items.Concat(semantic).DistinctBy(hit => hit.Key).ToDictionary(hit => hit.Key, StringComparer.Ordinal);
        var ranking = RelaisSearch.Fuse(lexical.Items.Select(hit => hit.Key).ToArray(), semantic.Select(hit => hit.Key).ToArray(), []);
        if (semantic.Count > 0) turn.Talk.Meaning.Tickets(semantic.Select(hit => hit.Key));
        turn.Trace("index", "Recherche dans " + index.Indexed.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"))
            + " titres indexés" + (index.Complete ? " · collecte complète pour le filtre choisi" : " · index partiel")
            + " : " + byKey.Count + " pistes. Les détails seront vérifiés dans GLPI.");
        return ranking.Where(byKey.ContainsKey).Select(key => byKey[key]).Take(40).ToList();
    }

    private async Task<object?> AnswerRelaisTicketQuotesAsync(RelaisTurn turn, CancellationToken ct)
    {
        turn = turn with { Talk = turn.Talk with { Quotes = true }, Reading = new(RelaisReading.Question, "", turn.Question) };
        turn.Vector = await RelaisRecall.VectorAsync(turn.Talk, turn.Chat.Installation, turn.User, turn.Question, turn.Question, ct).ConfigureAwait(false);
        var found = await SearchRelaisPiecesAsync(turn, ct).ConfigureAwait(false);
        return await WriteRelaisAsync(turn, found, advise: false, ct, searched: true).ConfigureAwait(false);
    }
}
