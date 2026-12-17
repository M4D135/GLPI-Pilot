namespace GlpiPilot.Core;

/// <summary>Observed tickets in the active GLPI entity scope; a targeted index covers only its requested identities.</summary>
public sealed class TicketLibraryIndex
{
    public string SourceUrl { get; set; } = "";
    public string ScopeDescription { get; set; } = "Tous les statuts hors corbeille, dans le périmètre d’entités actif de la session GLPI";
    public string ScopeFingerprint { get; set; } = "";
    internal string SearchIndexScope { get; set; } = "";
    public DateTimeOffset ObservedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<TicketLibrarySeed> Tickets { get; set; } = new();
    public int? InitialPageSize { get; set; }
    public int? FilteredTotal { get; set; }
    public int? ExpectedTotal { get; set; }
    public int PagesRead { get; set; }
    public bool IsTargeted { get; set; }
    public int RequestedCount { get; set; }
    public bool AllStatuses { get; set; }
    public bool Complete { get; set; }
    public bool SearchRestored { get; set; }
    public List<string> Limitations { get; set; } = new();

    public void RequireFullInventory()
    {
        if (AllStatuses && !IsTargeted && Complete && ScopeFingerprint.Length > 0 && ExpectedTotal == Tickets.Count) return;
        var expected = ExpectedTotal?.ToString("N0") ?? "inconnu";
        var cause = string.Join(" ", Limitations.Distinct());
        throw new GlpiLibraryIndexException("page", "index-incomplete",
            $"Inventaire interrompu après {PagesRead:N0} page(s) : {Tickets.Count:N0} références distinctes, total GLPI {expected}. {cause} La lecture des fiches attend un inventaire complet.");
    }

    public bool ConfirmsGlobalInventory(TicketLibraryIndex initial)
    {
        if (!AllStatuses || !initial.AllStatuses || IsTargeted || initial.IsTargeted || !Complete || !initial.Complete
            || ScopeFingerprint.Length == 0 || ScopeFingerprint != initial.ScopeFingerprint
            || Tickets.Count != ExpectedTotal || initial.Tickets.Count != initial.ExpectedTotal || Tickets.Count != initial.Tickets.Count)
            return false;
        // The scope fingerprint includes the installation. Within that scope the native ticket ID is the identity.
        var remaining = initial.Tickets.Select(seed => seed.Ticket.Id).ToHashSet(StringComparer.Ordinal);
        return remaining.Count == Tickets.Count && Tickets.All(seed => remaining.Remove(seed.Ticket.Id));
    }
}

/// <summary>Completeness covers readable ticket sections and document references, never attachment binaries.</summary>
public sealed class TicketLibraryDetailRead
{
    public TicketDetailResult Detail { get; set; } = new();
    public TicketLibraryCoverage Coverage { get; set; } = new();
    public string ReaderSignature { get; set; } = TicketLibraryAcquisition.ReaderSignature;
}

public static class TicketLibraryAcquisition
{
    // v4 (3.13.4) opens the ticket on its form tab and reads that tab first. v3 (3.13.3) stopped reading the GLPI tabs
    // without ticket knowledge: statistics, costs, links and the All view.
    public const string ReaderSignature = "glpi-browser-library-v4-confirmed";
    internal const string AttachmentsReferenced = "Les pièces jointes sont référencées ; leur contenu binaire n’est pas téléchargé automatiquement.";

    public const string AllTabsReader = "glpi-browser-library-v4-all-tabs";

    internal static void SetFullInventoryCapacity(AppSettings settings)
    {
        settings.MaxRows = TicketLibraryStore.CaptureTicketLimit;
        // A portal may expose only a single row per page. The inventory still
        // stops at the verified total, at a repeated range or at cancellation.
        settings.MaxPages = TicketLibraryStore.CaptureTicketLimit;
    }

    // A complete read by an earlier reader is kept until GLPI modifies the ticket (TicketLibraryRules.CanSkip),
    // and a collection it paused can be resumed by the current reader.
    public static bool IsEarlierReader(string signature) => signature is "glpi-browser-library-v2-confirmed" or "glpi-browser-library-v3-confirmed";

    public static bool Continues(string runReader, string reader) => runReader == reader || reader == ReaderSignature && (IsEarlierReader(runReader) || runReader == AllTabsReader);
}
