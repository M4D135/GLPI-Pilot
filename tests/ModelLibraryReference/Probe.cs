using System.Text.Json;
using Catalog = GlpiPilot.Core.RelaisModelCatalog;

// 6.3.1, offline. No user paths, downloads, or installed weights.
string[] legacy = [Catalog.FastId, Catalog.DefaultId, Catalog.PortableId, Catalog.BalancedId, Catalog.BonsaiId, Catalog.ExpertId];
string[] tools = [Catalog.MeaningId, Catalog.RankingId];
var catalogue = Catalog.ChatIds.Concat(legacy).Concat(tools).Select(id => {
    var m = Catalog.Get(id);
    return new {
        id, m.Name, m.Description, m.Generation, m.DownloadBytes, m.Slow, current = Catalog.IsCurrent(id),
        trial = Catalog.TrialIds.Contains(id), legacy = legacy.Contains(id),
        notice = legacy.Contains(id) ? Catalog.SelectionNotice(id) : "",
        sourceUrl = "https://huggingface.co/" + m.Source,
        quantizationUrl = "https://huggingface.co/" + m.Repository,
        files = m.Files.Select(p => new {name = p.FileName, p.Bytes, p.Sha256, p.DownloadUrl})
    };
});
File.WriteAllBytes(args.Single(), JsonSerializer.SerializeToUtf8Bytes(catalogue,
    new JsonSerializerOptions {PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true}));
