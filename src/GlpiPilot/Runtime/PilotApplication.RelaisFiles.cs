using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // One immutable input at a time. Only this process knows the source path, and
    // only during load. A completed export retains just a handle to its directory.
    private const int RelaisFileLimit = 16 * 1024 * 1024;
    private const string RelaisFileFilter = "Fichiers locaux|*.xlsx;*.csv;*.tsv;*.txt;*.log;*.md;*.pdf;*.docx";
    private sealed record FileOwner(long Revision, string Audience, string Source, long Generation);
    private sealed record FilePreview(string Token, int[] Columns, bool Scrub, string Format);
    private sealed record FileSelection(string Id, FileOwner Owner, DateTimeOffset Expires,
        RelaisFileTable? Table, FilePreview? Preview = null, string? Folder = null);
    private FileSelection? _relaisFile;
    private long _relaisFileGeneration;

    private void ClearRelaisFiles()
    {
        lock (_executionAdmission)
        {
            _relaisFile = null;
            _relaisFileGeneration++;
            _lastPublicSearch = null;
        }
    }

    private FileOwner RelaisFileOwner()
    {
        if (_disposed || SessionLocked || IsTestMode || CurrentAudience is not ("tech" or "admin"))
            throw new InvalidDataException("Le traitement des fichiers nécessite une session Technicien ou Administrateur déverrouillée.");
        return new(Revision, CurrentAudience, Settings.ActiveSourceId, _relaisFileGeneration);
    }

    private static InvalidDataException FileExpired() =>
        new("Le fichier ou son aperçu a changé ou a expiré. Rouvrez le fichier pour continuer.");

    // Call while holding the same short lock used by session lock and clear.
    private FileSelection SelectedFile(string id)
    {
        var owner = RelaisFileOwner();
        if (_relaisFile is not { } entry || entry.Owner != owner || entry.Expires <= DateTimeOffset.UtcNow)
        {
            _relaisFile = null;
            throw FileExpired();
        }
        if (entry.Id != id) throw FileExpired();
        return entry;
    }

    private (string[] Headers, int Rows, int[] Suggested, bool Tabular) RelaisFileOverview(string id)
    {
        lock (_executionAdmission)
        {
            var table = SelectedFile(id).Table ?? throw FileExpired();
            return (table.Headers, table.RowCount, [.. table.SuggestedColumns], table.Tabular);
        }
    }

    private void RegisterRelaisFileOperations()
    {
        void FileOperation(string name, Func<JsonElement, CancellationToken, Task<object?>> operation)
        {
            Register(name, async (args, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                try { return await operation(args, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch (InvalidDataException) { throw; } // The table reader supplies user-facing diagnostics.
                catch (Exception)
                {
                    // IO, shell and clipboard errors may contain private paths or source text.
                    throw new InvalidDataException("L’opération locale a échoué. Vérifiez le format, la disponibilité du fichier et les droits du dossier.");
                }
            });
        }
        FileOperation("relais.files.load", LoadRelaisFileAsync);
        FileOperation("relais.files.preview", PreviewRelaisFileAsync);
        FileOperation("relais.files.save", SaveRelaisFileAsync);
        FileOperation("relais.files.folder", async (args, ct) =>
        {
            string folder;
            lock (_executionAdmission) folder = SelectedFile(Text(args, "id", 32)).Folder ?? throw FileExpired();
            CheckRelaisLocalPath(folder);
            ct.ThrowIfCancellationRequested();
            await Host.ShowRelaisFolderAsync(folder).ConfigureAwait(false);
            return new { opened = true };
        });
        FileOperation("relais.files.clear", (args, _) =>
        {
            var id = Text(args, "id", 32);
            lock (_executionAdmission)
            {
                var cleared = _relaisFile?.Id == id;
                if (cleared) ClearRelaisFiles();
                return Task.FromResult<object?>(new { cleared });
            }
        });
    }

    // Only Windows supplies paths. Refuse shares, device paths, alternate streams,
    // links and cloud placeholders before the file reader or shell can follow them.
    private static string CheckRelaisLocalPath(string path, bool creating = false)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(path) || path.Length < 3 ||
            !char.IsAsciiLetter(path[0]) || path[1] != ':' || path.AsSpan(2).Contains(':'))
            throw new InvalidDataException("Choisissez un fichier sur un disque local Windows.");
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("Choisissez un dossier sur un disque local ou amovible.");
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.EndsWith(' ') || part.EndsWith('.') || System.Text.RegularExpressions.Regex.IsMatch(part,
                @"^(?:CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase |
                    System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                throw new InvalidDataException("Ce nom de fichier ou de dossier est réservé par Windows.");
            current = Path.Combine(current, part);
            if (creating && current == full) break;
            if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new InvalidDataException("Choisissez un emplacement local sans lien ni téléchargement.");
        }
        return full;
    }

    private async Task<object?> LoadRelaisFileAsync(JsonElement args, CancellationToken ct)
    {
        FileOwner owner;
        lock (_executionAdmission) owner = RelaisFileOwner();
        string? path = null, text = null;
        switch (Text(args, "source", 16))
        {
            case "pick":
                var files = await Host.OpenFilesAsync("Choisir un fichier à préparer", RelaisFileFilter).ConfigureAwait(false);
                if (files.Length == 0) return new { cancelled = true };
                if (files.Length != 1) throw new InvalidDataException("Choisissez un seul fichier à la fois.");
                path = files[0];
                break;
            case "clipboard":
                (path, text) = await Host.ReadRelaisClipboardAsync().ConfigureAwait(false);
                if (path is null && text is null) return new { cancelled = true };
                break;
            case "text":
                text = Text(args, "text", RelaisFileLimit);
                break;
            default: throw new InvalidDataException("Choisissez un fichier ou collez du texte.");
        }
        ct.ThrowIfCancellationRequested();
        lock (_executionAdmission) if (owner != RelaisFileOwner()) throw FileExpired();
        var name = "Texte collé";
        RelaisFileTable table;
        if (path is not null)
        {
            if (Path.GetExtension(path).ToLowerInvariant() is not (".xlsx" or ".csv" or ".tsv" or ".txt" or ".log" or ".md" or ".pdf" or ".docx"))
                throw new InvalidDataException("Choisissez un fichier XLSX, CSV, TSV, TXT, LOG, MD, PDF ou DOCX.");
            var full = CheckRelaisLocalPath(path);
            if (new FileInfo(full).Length is < 1 or > RelaisFileLimit)
                throw new InvalidDataException("Le fichier doit contenir des données et ne pas dépasser 16 Mio.");
            name = Path.GetFileName(full);
            table = await Task.Run(() => RelaisFileTable.Load(full, ct), ct).ConfigureAwait(false);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > RelaisFileLimit)
                throw new InvalidDataException("Collez du texte non vide de 16 777 216 caractères au maximum.");
            table = await Task.Run(() => RelaisFileTable.Paste(text, ct), ct).ConfigureAwait(false);
        }
        var id = Guid.NewGuid().ToString("N");
        lock (_executionAdmission)
        {
            ct.ThrowIfCancellationRequested();
            if (owner != RelaisFileOwner()) throw FileExpired();
            _relaisFile = new(id, owner, DateTimeOffset.UtcNow.AddMinutes(20), table);
        }
        return new { id, name, headers = table.Headers, rows = table.RowCount, suggested = table.SuggestedColumns,
            tabular = table.Tabular, warnings = table.Warnings };
    }

    private static string RelaisFileFormat(string format) => format switch
    {
        "xlsx" => "Classeur Excel", "csv" => "CSV", "tsv" => "Texte tabulé", "txt" => "Texte",
        "md" => "Markdown", "docx" => "Document Word", "pdf" => "Document PDF",
        _ => throw new InvalidDataException("Format de sortie non pris en charge.")
    };

    private async Task<object?> PreviewRelaisFileAsync(JsonElement args, CancellationToken ct)
    {
        FileSelection selected;
        lock (_executionAdmission)
        {
            // A change of masking options invalidates the previous approval, even
            // if generating the new preview is subsequently cancelled.
            selected = SelectedFile(Text(args, "id", 32)) with { Preview = null };
            _relaisFile = selected;
        }
        var table = selected.Table ?? throw FileExpired();
        var width = table.Headers.Length;
        var format = Text(args, "format", 8);
        _ = RelaisFileFormat(format);
        if (!args.TryGetProperty("columns", out var requested) || requested.ValueKind != JsonValueKind.Array ||
            requested.GetArrayLength() > width || !args.TryGetProperty("scrub", out _))
            throw new InvalidDataException("Vérifiez les options de masquage.");
        var columns = new HashSet<int>();
        foreach (var item in requested.EnumerateArray())
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var n) ||
                n < 0 || n >= width || !columns.Add(n))
                throw new InvalidDataException("La sélection de colonnes est invalide.");
        var plan = new FilePreview(Guid.NewGuid().ToString("N"), [.. columns.Order()], Flag(args, "scrub"), format);
        var preview = await Task.Run(() => table.Preview(plan.Columns, plan.Scrub, ct), ct).ConfigureAwait(false);
        lock (_executionAdmission)
        {
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(selected, SelectedFile(selected.Id))) throw FileExpired();
            _relaisFile = selected with { Preview = plan };
        }
        return new { preview, token = plan.Token };
    }

    private async Task<object?> SaveRelaisFileAsync(JsonElement args, CancellationToken ct)
    {
        if (!Flag(args, "confirmed")) throw new InvalidDataException("Confirmez l’aperçu pour enregistrer une copie.");
        var token = Text(args, "token", 32);
        FileSelection selected;
        lock (_executionAdmission) selected = SelectedFile(_relaisFile?.Id ?? "");
        if (selected.Preview is not { } plan || plan.Token != token || selected.Table is not { } table) throw FileExpired();
        var extension = "." + plan.Format;
        var path = await Host.SaveFileAsync("Enregistrer une nouvelle copie", RelaisFileFormat(plan.Format) + "|*" + extension,
            "GLPI-Pilot-export-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + extension).ConfigureAwait(false);
        if (path is null) return new { cancelled = true };
        ct.ThrowIfCancellationRequested();
        lock (_executionAdmission) if (!ReferenceEquals(selected, SelectedFile(selected.Id))) throw FileExpired();
        var destination = CheckRelaisLocalPath(path, creating: true);
        if (!string.Equals(Path.GetExtension(destination), extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choisissez un nouveau nom terminé par " + extension + ".");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new InvalidDataException("Ce nom existe déjà. Choisissez un autre nom pour créer la copie.");
        var bytes = await Task.Run(() => table.Export(plan.Format, plan.Columns, plan.Scrub, ct), ct).ConfigureAwait(false);
        var folder = Path.GetDirectoryName(destination)!;
        var temporary = Path.Combine(folder, ".glpi-pilot-" + Guid.NewGuid().ToString("N") + ".tmp");
        var created = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            lock (_executionAdmission) if (!ReferenceEquals(selected, SelectedFile(selected.Id))) throw FileExpired();
            CheckRelaisLocalPath(folder);
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                created = true;
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            lock (_executionAdmission)
            {
                ct.ThrowIfCancellationRequested();
                if (!ReferenceEquals(selected, SelectedFile(selected.Id))) throw FileExpired();
                File.Move(temporary, destination, overwrite: false);
                created = false;
                _relaisFile = selected with { Table = null, Preview = null, Folder = folder, Expires = DateTimeOffset.UtcNow.AddMinutes(20) };
            }
            return new { saved = true, name = Path.GetFileName(destination) };
        }
        finally
        {
            Array.Clear(bytes);
            if (created) try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
