using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Recency and context signals never turn a candidate into a remedy or grant access.</summary>
internal static class RelaisPrecedentEvidence
{
    private static readonly Regex Platforms = new(
        @"\b(?:windows(?: (?:10|11|server))?|macos|mac os|os x|linux|ubuntu|debian|android|ios|ipados)\b",
        RegexOptions.CultureInvariant);

    private static string[] Environments(string value) => Platforms.Matches(DashboardService.Normalize(value))
        .Select(match => match.Value switch { "mac os" or "os x" => "macos", "ubuntu" or "debian" => "linux", var platform => platform })
        .Distinct(StringComparer.Ordinal).ToArray();

    internal static bool ConflictingEnvironment(string query, string evidence)
    {
        var requested = Environments(query);
        var found = Environments(evidence);
        return requested.Length == 1 && found.Length > 0 && !found.Any(value =>
            value == requested[0] || value.StartsWith(requested[0] + " ", StringComparison.Ordinal) ||
            requested[0].StartsWith(value + " ", StringComparison.Ordinal));
    }

    internal static DateTime EvidenceDate(RelaisLiveEvidence item) =>
        Parse(item.Confirmation?.Date) is { } confirmation && confirmation > DateTime.MinValue ? confirmation : Parse(item.Date);

    // Used only as a lead before reading the actual intervention date. Where the
    // portal omits modification metadata, the opening date remains a hint.
    internal static DateTime CandidateDate(RelaisLiveHit hit) => hit.LastModifiedAt?.UtcDateTime ?? Parse(hit.Created);

    private static DateTime Parse(string? date) =>
        !string.IsNullOrWhiteSpace(date) && TicketReadingService.TryDate(date, out var value) ? value : DateTime.MinValue;

    internal static int Window(DateTime date, DateTime today) =>
        date == DateTime.MinValue || date.Date > today.Date ? 0
            : date.Date >= today.Date.AddDays(-30) ? 2 : date.Date >= today.Date.AddDays(-90) ? 1 : 0;
}
