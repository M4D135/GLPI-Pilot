using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Recency and context signals never turn a candidate into a remedy or grant access.</summary>
internal static class RelaisPrecedentEvidence
{
    // The system of a server says where the remedy was applied, not which workstation had the fault.
    private static readonly Regex Platforms = new(
        @"\b(?<server>serveurs? (?!depuis |sur |avec |via )(?:(?:d |de |des |du )?\w+ )?(?:sous )?)?(?<name>windows(?<server> server)?|macos|mac os|os x|linux|ubuntu|debian|android|ios|ipados)\b",
        RegexOptions.CultureInvariant);

    // Families only: a remedy recorded on Windows 10 remains a lead for the same fault on Windows 11.
    private static string[] Environments(string value) => Platforms.Matches(DashboardService.Normalize(value))
        .Where(match => !match.Groups["server"].Success)
        .Select(match => match.Groups["name"].Value switch { "mac os" or "os x" => "macos", "ubuntu" or "debian" => "linux", var platform => platform })
        .Distinct(StringComparer.Ordinal).ToArray();

    internal static bool ConflictingEnvironment(string query, string evidence)
    {
        var requested = Environments(query);
        var found = Environments(evidence);
        return requested.Length == 1 && found.Length > 0 && !found.Contains(requested[0], StringComparer.Ordinal);
    }

    internal static DateTime EvidenceDate(RelaisLiveEvidence item) =>
        Parse(item.Confirmation?.Date) is { } confirmation && confirmation > DateTime.MinValue ? confirmation : Parse(item.Date);

    // Used only as a lead before reading the actual intervention date. GLPI often writes the modification
    // date without a time zone: good enough to order leads, never to reuse a stored ticket.
    internal static DateTime CandidateDate(RelaisLiveHit hit) => hit.LastModifiedAt?.UtcDateTime
        ?? (Parse(hit.LastModifiedRaw) is var modified && modified > DateTime.MinValue ? modified : Parse(hit.Created));

    private static DateTime Parse(string? date) =>
        !string.IsNullOrWhiteSpace(date) && TicketReadingService.TryDate(date, out var value) ? value : DateTime.MinValue;

    // GLPI gives local times and « today » is in UTC: after midnight, a ticket opened today is dated tomorrow.
    internal static int Window(DateTime date, DateTime today) =>
        date == DateTime.MinValue || date.Date > today.Date.AddDays(1) ? 0
            : date.Date >= today.Date.AddDays(-30) ? 2 : date.Date >= today.Date.AddDays(-90) ? 1 : 0;
}
