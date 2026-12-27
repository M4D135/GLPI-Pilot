namespace GlpiPilot.Core;

/// <summary>Evidence read from a complete, unambiguous native Ticket list before or after changing its page size.</summary>
internal sealed record NativeTicketPageLimitEvidence(string Scope, int Count, int Start, int Limit,
    IReadOnlyList<string> Headers, IReadOnlyList<string> Ids);

internal static class NativeTicketPageLimitPolicy
{
#if GLPI_PILOT_RUST
    // Share only equality information for the active profile and headers.
    // Neither the portal URL nor search criteria are needed to verify a page.
    private static T Compare<T>(string mode, NativeTicketPageLimitEvidence left, NativeTicketPageLimitEvidence right,
        int? inventoryTotal = null, int requestedLimit = 0)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        string Token(string label)
        {
            if (!labels.TryGetValue(label, out var token))
                labels.Add(label, token = labels.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return token;
        }
        object Page(NativeTicketPageLimitEvidence page) => new
        {
            scope = page.Scope == left.Scope ? "same" : "other", page.Count, page.Start, page.Limit,
            headers = page.Headers.Select(Token).ToArray(), page.Ids
        };
        return RustInterop.Call<T>(new { kind = "glpiPage", mode, before = Page(left), after = Page(right), inventoryTotal, requestedLimit });
    }

    internal static bool MayCompare(bool ready, bool documentReady, bool pending, bool responseObserved) =>
        RustInterop.Call<bool>(new { kind = "glpiReady", ready, documentReady, pending, responseObserved });

    internal static bool SameObservation(NativeTicketPageLimitEvidence left, NativeTicketPageLimitEvidence right) =>
        Compare<bool>("same", left, right);

    internal static string? Refusal(NativeTicketPageLimitEvidence before, NativeTicketPageLimitEvidence after) =>
        Reason("refusal", before, after);

    internal static string? ScopeRefusal(NativeTicketPageLimitEvidence before, NativeTicketPageLimitEvidence after) =>
        Reason("scope", before, after);

    private static string? Reason(string mode, NativeTicketPageLimitEvidence before, NativeTicketPageLimitEvidence after)
    {
        string message = Compare<string>(mode, before, after);
        return message.Length == 0 ? null : message;
    }

    internal static bool VerifiedGrowth(NativeTicketPageLimitEvidence before, NativeTicketPageLimitEvidence after,
        int? inventoryTotal, int requestedLimit) =>
        Compare<bool>("growth", before, after, inventoryTotal, requestedLimit);
#else
    // readyState can be "interactive" while a deferred script still prepares GLPI's profile/entity widgets.
    // The activity's pending flag also covers the real DOMContentLoaded barrier of the native navigation.
    internal static bool MayCompare(bool ready, bool documentReady, bool pending, bool responseObserved) =>
        ready && documentReady && !pending && responseObserved;

    internal static bool SameObservation(NativeTicketPageLimitEvidence left, NativeTicketPageLimitEvidence right) =>
        left.Scope == right.Scope && left.Count == right.Count && left.Start == right.Start && left.Limit == right.Limit
        && left.Headers.SequenceEqual(right.Headers) && left.Ids.SequenceEqual(right.Ids);

    // Keep diagnostics free of ticket IDs, column labels, search values and portal addresses.
    internal static string? Refusal(NativeTicketPageLimitEvidence before, NativeTicketPageLimitEvidence after) =>
        ScopeRefusal(before, after) ?? (before.Count == after.Count ? null
            : "Le total de tickets annoncé par GLPI a changé pendant le réglage de la pagination.");

    // Only the all-status inventory may take a larger baseline before reading its first page.
    // The entire old first page must still be the prefix of a complete ascending page.
    internal static bool VerifiedGrowth(NativeTicketPageLimitEvidence before, NativeTicketPageLimitEvidence after,
        int? inventoryTotal, int requestedLimit)
    {
        if (inventoryTotal != before.Count || after.Count <= before.Count || before.Start != 0
            || after.Limit != requestedLimit || after.Limit <= before.Limit || before.Ids.Count == 0
            || before.Ids.Count != Math.Min(before.Limit, before.Count)
            || after.Ids.Count != Math.Min(after.Limit, after.Count)
            || ScopeRefusal(before, after) != null || !before.Ids.SequenceEqual(after.Ids.Take(before.Ids.Count))) return false;
        ulong previous = 0;
        foreach (var id in after.Ids)
        {
            if (!ulong.TryParse(id, out var current) || current <= previous) return false;
            previous = current;
        }
        return true;
    }

    internal static string? ScopeRefusal(NativeTicketPageLimitEvidence before, NativeTicketPageLimitEvidence after)
    {
        if (after.Scope != before.Scope)
            return "Le filtre ou le périmètre GLPI a changé pendant le réglage de la pagination.";
        if (after.Start != 0)
            return "La liste GLPI ne commence plus à la première page après le réglage de la pagination.";
        if (!after.Headers.SequenceEqual(before.Headers))
            return "Les colonnes de la liste GLPI ont changé pendant le réglage de la pagination.";
        // A non-unique native sort can reorder equal rows when LIMIT changes. Every previously seen identity
        // must still be present, exactly once, but it does not have to remain at the same ordinal position.
        var afterIds = after.Ids.ToHashSet(StringComparer.Ordinal);
        if (afterIds.Count != after.Ids.Count || before.Ids.Distinct(StringComparer.Ordinal).Count() != before.Ids.Count
            || before.Ids.Any(id => !afterIds.Contains(id)))
            return "Des tickets présents avant le changement de pagination ne figurent plus dans la page reçue.";
        return null;
    }
#endif
}
