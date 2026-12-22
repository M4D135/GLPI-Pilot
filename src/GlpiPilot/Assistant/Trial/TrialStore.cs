using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant.Trial;

/// <summary>Where a trial is kept, on this computer only: its questions, its answers and its marks, written again after each question. The last one and
/// the one before are kept, to be compared.</summary>
internal sealed class TrialStore(string root)
{
    private const string FileName = "etat-PRIVE.json";
    private const int Kept = 2;
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };

    internal void Save(TrialRun run)
    {
        var folder = Path.Combine(root, run.Started.UtcDateTime.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture) + "-" + run.Id);
        UpdateService.EnsureNoLinks(folder);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, FileName);
        // Written aside, then put in place: a computer that stops at this moment loses one question, not the trial.
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(run, Plain), new UTF8Encoding(false));
        File.Move(file + ".tmp", file, overwrite: true);
        foreach (var old in Folders().Skip(Kept)) Directory.Delete(old, recursive: true);
    }

    /// <summary>The trials kept here, the last one first. A file that cannot be read is left out.</summary>
    internal IReadOnlyList<TrialRun> Read()
    {
        var runs = new List<TrialRun>();
        foreach (var folder in Folders())
            try { if (JsonSerializer.Deserialize<TrialRun>(File.ReadAllText(Path.Combine(folder, FileName)), Plain) is { } run) runs.Add(run); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        return runs;
    }

    internal void Erase()
    {
        UpdateService.EnsureNoLinks(root);
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private IEnumerable<string> Folders() => Directory.Exists(root) ? Directory.GetDirectories(root).OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToArray() : [];
}
