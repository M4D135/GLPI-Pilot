namespace GlpiPilot.Core;

/// <summary>A document explicitly imported on this workstation. Its analysis never replaces its original passages.</summary>
internal sealed record RelaisDocumentItem
{
    public string Id { get; init; } = "";
    public string Authority { get; init; } = "";
    public string Owner { get; init; } = "";
    public string Edition { get; init; } = "";
    public string Reviewed { get; init; } = "";
    public string SupersededBy { get; init; } = "";
    public string Provenance => string.Join(" · ", new[] { Authority, Owner, Edition, Reviewed }.Where(s => s.Length > 0));
    public string Name { get; init; } = "";
    public string Format { get; init; } = "";
    public string ContentHash { get; init; } = "";
    public DateTimeOffset ImportedAt { get; init; }
    public bool Enabled { get; init; } = true;
    public string State { get; init; } = "imported";
    public string Detail { get; init; } = "";
    public string Analysis { get; init; } = "";
    public string AnalysisModel { get; init; } = "";
    public string AnalysisState { get; init; } = "pending";
    public string AnalysisDetail { get; init; } = "";
    public int AnalyzedPassages { get; init; }
    public int PassageCount { get; init; }
    public int EmbeddedPassages { get; init; }
    public string IndexState { get; init; } = "pending";
    public string IndexDetail { get; init; } = "";
    public int Pages { get; init; }
    public long Bytes { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

internal sealed record RelaisDocumentPassage(string Id, string DocumentId, int Ordinal, string Location, string Text, string ContentHash);
internal sealed record RelaisDocumentImportResult(RelaisDocumentItem Item, bool AlreadyKnown);
internal sealed record RelaisDocumentHit(RelaisDocumentItem Document, RelaisDocumentPassage Passage, double Score = 0);
internal sealed record RelaisDocumentVector(string PassageId, string ContentHash, byte[] Vector);
internal sealed record RelaisDocumentVectorHit(string DocumentId, string DocumentName, string DocumentHash, RelaisDocumentPassage Passage, byte[] Vector);
internal sealed record RelaisDocumentOriginal(string Name, byte[] Bytes);
internal sealed record RelaisDocumentText(string Location, string Text);
internal sealed record RelaisDocumentExtracted(string Name, string Format, int Pages, IReadOnlyList<RelaisDocumentText> Passages, IReadOnlyList<string> Warnings);

internal static class RelaisDocumentLimits
{
    internal const long FileBytes = 50L * 1024 * 1024;
    internal const long ExpandedBytes = 128L * 1024 * 1024;
    internal const int ArchiveEntries = 10000;
    internal const int Pages = 1000;
    internal const int Sheets = 100;
    internal const int Characters = 4_000_000;
    internal const int Passages = 10000;
    internal const int TotalPassages = 32768;
    // The local embedding engine takes bounded texts. Every character belongs to a passage of its own.
    internal const int PassageCharacters = 900;
    internal const int Documents = 400;
    internal const long StoredBytes = 1024L * 1024 * 1024;
    internal const int AnalysisCharacters = 60000;
}
