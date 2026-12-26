// Test oracle only. Read the original functions directly, without opening GLPI or a local profile.
using System.Security.Cryptography;
using System.Text.Json;
using GlpiPilot.Assistant;
using GlpiPilot.Core;

if (args is not [var file]) throw new ArgumentException("Indiquez un nouveau fichier de référence.");
var sheets = RelaisSheets.All;
var questions = RelaisQualityChecks.Shipped().Questions.Select(q => q.Texte).Concat(sheets.Select(s => s.Title));
var first = new DateOnly(2000, 1, 1);
var count = new DateOnly(2101, 1, 1).DayNumber - first.DayNumber;
var tickets = TicketAskedTable.Lines.Split('\n').Select(line => line.Trim())
    .Where(line => line.Length != 0 && !line.StartsWith('#'))
    .Select(line => line.Split(" | ", 3))
    .Select(parts => new { held = parts[1] == "-" ? "" : parts[1], text = parts[2].Replace('⏎', '\n').Replace('⸱', '\u202f') });
string[] ids = ["42", "#000125", "Ticket n° 4 800", "78\u202f321", "000", "no. 087", "12 34", "06 39 98 00 42", "123456789012345678", "1234567890123456789"];
const long gib = 1L << 30;
var machines = new (long Total, long Available)[] { (0, 0), (4*gib, 3*gib), (8*gib, 6*gib), (16*gib, 6*gib),
    (16*gib, 12*gib), (32*gib, 20*gib), (32*gib, 4*gib) };
var emptyRoot = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
using var output = File.Open(file, FileMode.CreateNew, FileAccess.Write);
JsonSerializer.Serialize(output, new
{
    choices = machines.Select(memory =>
    {
        var rows = RelaisModelCatalog.List(emptyRoot, memory);
        var models = rows.Select(m => new { id = m.Id, fit = m.Fit, trial = m.Trial, recommended = m.Recommended,
            memoryShort = m.MemoryShort, issue = m.Issue });
        return new { models, ids = RelaisModelCatalog.Shortlist(rows) };
    }),
    sheets = sheets.Select(s => new
    {
        key = s.Key, hash = s.ContentHash,
        vector = Convert.ToHexStringLower(SHA256.HashData(RelaisShippedVectors.Of(s.VectorText) ?? throw new InvalidDataException(s.Key))),
        weights = s.Words.ToDictionary(word => word, s.Weight)
    }),
    searches = questions.Select(text => new
    {
        text, words = TicketLibraryResolutionService.RelaisContentWords(text),
        ranking = RelaisSheets.ByWords(sheets, text).Select(s => s.Key)
    }),
    days = Enumerable.Range(0, count).Select(i => first.AddDays(i))
        .Select(d => new { holiday = WorkingDays.Holiday(d), weekend = WorkingDays.IsWeekend(d) }),
    tickets = tickets.Select(q => new { q.held, q.text, id = TicketAsked.Of(q.text, q.held) }),
    ids = ids.Select(text => new { text, id = TicketNumber.TryParse(text, out var value) ? value : null })
});
