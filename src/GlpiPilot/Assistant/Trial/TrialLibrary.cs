using System.Globalization;

namespace GlpiPilot.Core;

public sealed partial class TicketLibraryStore
{
    /// <summary>How many solved tickets of an installation are kept here, and when the newest one last changed.</summary>
    internal Task<(int Solved, DateTimeOffset? Newest)> SolvedAsync(string installation, CancellationToken ct) => Run(c =>
    {
        using var command = Command(c, null, "SELECT COUNT(*), MAX(json_extract(seed_json,'$.lastModifiedAt')) FROM ticket_library_tickets WHERE installation=$installation AND status_code IN (5,6)", ("$installation", installation));
        using var reader = command.ExecuteReader();
        reader.Read();
        return (reader.GetInt32(0), !reader.IsDBNull(1) && DateTimeOffset.TryParse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? date : (DateTimeOffset?)null);
    }, ct);
}
