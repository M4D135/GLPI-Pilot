using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // Distribution outside the application. Only the exact synthetic exercise archive can carry a SQLite fixture.
    // The operator's store is never swapped, imported into or used to resolve these ticket numbers.
    private const string ExampleDigest = "538848C87672C3FA1787BF9CF3E3F28411205AD865AF68E6C30BB461EF16C11E";
    private sealed record BenchExercise(string Id, string Question, string Kind, string After, string[] Wanted,
        string[] Forbidden, bool NoneExpected, string Criterion);
    private sealed record ExampleLibrary(byte[] Database, Dictionary<string, BenchExercise> Items);
    private ExampleLibrary? _examples;

    private async Task<object> LoadExampleLibraryAsync(FileInfo file, CancellationToken ct)
    {
        if (!file.Exists || file.Length is < 1 or > 8388608) throw new InvalidDataException("Archive d’exercices indisponible.");
        var data = await File.ReadAllBytesAsync(file.FullName, ct);
        if (Convert.ToHexString(SHA256.HashData(data)) != ExampleDigest)
            throw new InvalidDataException("Archive non reconnue. Choisissez le ZIP intact des 144 exercices fictifs.");
        using var archive = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        using var stream = archive.GetEntry("exercices.json")!.Open();
        var rows = JsonSerializer.Deserialize<BenchExercise[]>(stream)!;
        using var db = archive.GetEntry("fiches.sqlite")!.Open();
        using var output = new MemoryStream();
        await db.CopyToAsync(output, ct);
        var questions = rows.Select(row => new RelaisBenchQuestion(row.Id, row.Question, row.Kind, true, row.After.Length > 0,
            new([], new Dictionary<string, string>(), [], [], [], row.Wanted, null, null, null, null, null))).ToArray();
        _examples = new(output.ToArray(), rows.ToDictionary(r => r.Id)); _relaisExam = null;
        _relaisBenchQuestions = questions;
        _relaisBenchSet = "Exercices fictifs · 288 tickets isolés";
        return RelaisBenchSetView();
    }

    private static async Task<TicketLibraryStore> OpenExercisesAsync(string folder, ExampleLibrary archive, CancellationToken ct)
    {
        var path = Path.Combine(folder, "exercices-temporaires.sqlite");
        await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await output.WriteAsync(archive.Database, ct);
        return new TicketLibraryStore(path);
    }

    private static void CloseExercises(TicketLibraryStore store)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            try { File.Delete(store.DatabasePath + suffix); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // Reproduce the original retrieval rubric. No expected ID, label or criterion is given to the model.
    private static RelaisBenchCriterion JudgeExercise(BenchExercise exercise, RelaisLocalAnswer found)
    {
        var keys = found.Points.SelectMany(p => p.Also.Prepend(p.SourceKey)).ToHashSet(StringComparer.Ordinal);
        var cited = found.Sources.Where(s => keys.Contains(s.Key)).Select(s => s.Ticket.Id).ToHashSet();
        var shown = found.Sources.Select(s => s.Ticket.Id).Concat(found.Similar.Select(s => s.Ticket.Id)).ToHashSet();
        string result = exercise.NoneExpected || exercise.Kind is "vague" or "hors" ? (shown.Count == 0 ? "bon" : "tort")
            : cited.Overlaps(exercise.Forbidden) ? "tort"
            : !shown.Overlaps(exercise.Wanted) ? (shown.Count == 0 ? "manqué" : "tort")
            : exercise.Kind is "solution" or "piege" && !cited.Overlaps(exercise.Wanted) ? "partiel"
            : exercise.Kind == "recherche" && !shown.IsSupersetOf(exercise.Wanted) ? "partiel" : "bon";
        return new("rechercheFictive", "bon", result, result == "bon");
    }
}
