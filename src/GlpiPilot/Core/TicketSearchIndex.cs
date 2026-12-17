using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>Native GLPI filters for the list index. Empty fields never inherit the currently displayed active-ticket filter.</summary>
public sealed record TicketSearchIndexFilter
{
    public string Status { get; init; } = "all";
    public string Text { get; init; } = "";
    public string DateFrom { get; init; } = "";
    public string DateTo { get; init; } = "";
    public int? Priority { get; init; }
    public string Technician { get; init; } = "";
    public string Group { get; init; } = "";
    public string Entity { get; init; } = "";
    public string Category { get; init; } = "";

    public TicketSearchIndexFilter Normalize()
    {
        static string Value(string? value, int maximum)
        {
            value = value?.Trim() ?? "";
            if (value.Length > maximum || value.Any(char.IsControl)) throw new InvalidDataException("Un filtre de l’index contient une valeur invalide.");
            return value;
        }
        var result = this with { Status = Value(Status, 16), Text = Value(Text, 200), DateFrom = Value(DateFrom, 10), DateTo = Value(DateTo, 10),
            Technician = Value(Technician, 200), Group = Value(Group, 200), Entity = Value(Entity, 200), Category = Value(Category, 200) };
        if (result.Status is not ("all" or "active" or "closed" or "1" or "2" or "3" or "4" or "5" or "6") || result.Priority is < 1 or > 6)
            throw new InvalidDataException("Le statut ou la priorité de l’index GLPI est invalide.");
        foreach (var date in new[] { result.DateFrom, result.DateTo }.Where(value => value.Length > 0))
            if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) || day == DateOnly.MaxValue)
                throw new InvalidDataException("Les dates de l’index doivent être au format AAAA-MM-JJ.");
        if (result.DateFrom.Length > 0 && result.DateTo.Length > 0 && string.CompareOrdinal(result.DateFrom, result.DateTo) > 0)
            throw new InvalidDataException("La fin de période précède son début.");
        return result;
    }
    public RelaisLiveQuery Query() => new(Text, Status.Length == 1 ? int.Parse(Status, CultureInfo.InvariantCulture) : null,
        DateFrom: DateFrom, DateTo: DateTo, Priority: Priority, Technician: Technician, Group: Group, Entity: Entity, Category: Category,
        StatusGroup: Status is "active" or "closed" ? Status : "");
    public string Fingerprint() => TicketActionService.Hash(JsonSerializer.Serialize(Normalize(), TicketLibraryRules.Json));
}

public sealed record TicketSearchIndexState
{
    public string RunId { get; init; } = "";
    public string SourceKey { get; init; } = "";
    public string Installation { get; init; } = "";
    public string Scope { get; init; } = "";
    public TicketSearchIndexFilter Filter { get; init; } = new();
    public string State { get; init; } = "idle";
    public int? Expected { get; init; }
    // Pausing, resuming and vector preparation also update UpdatedAt without reading GLPI.
    public DateTimeOffset? TotalObservedAt { get; init; }
    public int Indexed { get; init; }
    public int Pages { get; init; }
    public int PageSize { get; init; }
    public int NextStart { get; init; }
    public int LastStart { get; init; }
    public string LastPageHash { get; init; } = "";
    public string FirstPageHash { get; init; } = "";
    public int FirstPageRows { get; init; }
    public string LastTicketId { get; init; } = "";
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }
    public string Message { get; init; } = "";
    public bool Complete => State == "completed" && Expected == Indexed;
    public bool IndexOnly => true;
    public int Embedded { get; init; }
    public string VectorModel { get; init; } = RelaisVectors.Model;
}

public sealed record TicketSearchIndexPage(string Scope, int Total, int Start, int PageSize, IReadOnlyList<TicketLibrarySeed> Rows)
{
    // Verify identities and order, not changing labels/dates. Details are always read live before answering.
    public string Hash => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
        Rows.Select(row => row.Ticket), TicketLibraryRules.Json)))).ToLowerInvariant();
}

public sealed record TicketSearchIndexHit(string Key, TicketLibrarySeed Seed, string TextHash, double Score = 0)
{
    public bool IndexOnly => true;
    public string EmbeddingText => RelaisVectors.Cut(RelaisVectors.Flat(Seed.Title + ". " + Seed.Category));
}

public sealed record TicketSearchIndexResults(TicketSearchIndexState State, long Total, IReadOnlyList<TicketSearchIndexHit> Items)
{
    public bool IndexOnly => true;
}

public sealed record TicketSearchIndexSchedule
{
    public bool Automatic { get; init; }
    public int IntervalMinutes { get; init; } = 120;
    public int DelayMilliseconds { get; init; } = 3000;
    public bool Held { get; init; }
    public DateTimeOffset? NextAt { get; init; }
    public void Validate()
    {
        if (IntervalMinutes is < 5 or > 10080 || DelayMilliseconds is < 1000 or > 60000)
            throw new InvalidDataException("Le rythme de l’index doit rester entre 5 minutes et 7 jours, avec au moins une seconde entre les lectures GLPI.");
    }
}
