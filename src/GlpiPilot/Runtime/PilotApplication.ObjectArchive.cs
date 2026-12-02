using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private string ObjectArchiveInstallation(bool online)
    {
        if (SessionLocked || IsTestMode || IsFileSource || online && (IsHistorical || IsCachedSource))
            throw new InvalidOperationException("Cette opération nécessite un poste déverrouillé et une source GLPI compatible.");
        var context = RelaisLibraryContext();
        if (!context.Available) throw new InvalidOperationException(context.Message);
        if (online && context.Installation != ObjectIdentity.Installation(Settings.PortalUrl))
            throw new InvalidOperationException("Le relevé et le portail configuré appartiennent à deux installations différentes.");
        return context.Installation;
    }

    private void RegisterObjectArchiveOperations()
    {
        Register("objects.archives", async (_, ct) => await TicketLibrary.ObjectArchiveListAsync(ObjectArchiveInstallation(false), ct));
        Register("objects.search", async (a, ct) =>
        {
            var rows = await TicketLibrary.FindObjectsAsync(ObjectArchiveInstallation(false), Text(a, "module", 80), Text(a, "text", 300), Number(a, "offset", 0, 0, int.MaxValue - 51), ct);
            return new { rows = rows.Take(50), more = rows.Count > 50 };
        });
        Register("objects.discover", async (_, ct) =>
        {
            ObjectArchiveInstallation(true);
            return await Browser.DiscoverObjectModulesAsync(Settings.Copy(), ct);
        });
        Register("objects.open", async (a, ct) =>
        {
            ObjectArchiveInstallation(true);
            await Browser.OpenObjectModuleAsync(Settings.Copy(), Text(a, "module", 80), Text(a, "id", 20), ct);
            return new { opened = true };
        });
        Register("objects.collect", async (a, ct) =>
        {
            ObjectArchiveInstallation(true);
            var settings = Settings.Copy(); var modules = await Browser.DiscoverObjectModulesAsync(settings, ct);
            var selected = Text(a, "module", 80);
            if (selected.Length > 0) modules = modules.Where(m => m.Key == selected).ToArray();
            if (modules.Length == 0) throw new InvalidOperationException("Ouvrez une session GLPI dont le menu propose les listes à archiver.");
            var failures = new List<object>(); var completed = 0;
            foreach (var module in modules)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await Browser.ArchiveObjectModuleAsync(settings, module.Key, TicketLibrary, Flag(a, "restart") && selected.Length > 0, LibraryProgress, ct, Flag(a, "fields"));
                    completed++;
                }
                catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
                { failures.Add(new { module = module.Label, reason = AppPaths.SafeError(e) }); }
            }
            return new { completed, failures };
        });
        Register("objects.export", async (args, ct) =>
        {
            var installation = ObjectArchiveInstallation(false);
            var path = await Host.SaveFileAsync("Exporter les objets GLPI archivés", "Archive JSON Lines|*.jsonl",
                $"GLPI-Objets-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl");
            if (path is null) return new { cancelled = true, count = 0L };
            var count = await TicketLibrary.ExportObjectArchiveAsync(installation, Text(args, "module", 80), path, ct);
            return new { cancelled = false, count };
        });
        Register("objects.documents", DownloadLibraryDocumentsAsync);
    }

    private async Task<object?> DownloadLibraryDocumentsAsync(JsonElement _, CancellationToken ct)
    {
        var installation = ObjectArchiveInstallation(true);
        var folder = await Host.PickFolderAsync("Enregistrer les pièces jointes connues de cette installation GLPI");
        if (folder is null) return new { cancelled = true };
        var settings = Settings.Copy();
        // Validate the active SSO context before using the browser's authenticated download API.
        await Browser.OpenTargetAsync(settings, ct);
        var root = Path.Combine(folder, "GLPI-Documents-" + ObjectIdentity.InstallationKey(settings.PortalUrl));
        Directory.CreateDirectory(root);
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) throw new IOException("Le dossier des documents est un lien.");
        var cursor = ""; var received = 0; var reused = 0; var failed = 0; var errors = new List<string>();
        while (true)
        {
            var batch = await TicketLibrary.DocumentRefsAsync(installation, cursor, ct);
            if (batch.Cursor == cursor) break;
            cursor = batch.Cursor;
            foreach (var reference in batch.Items.DistinctBy(x => (x.Ticket.Id, x.Document.Identity)))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var written = await GlpiAttachmentArchive.SaveAsync(root, reference,
                        (path, token) => Browser.DownloadTicketDocumentAsync(reference.Ticket, reference.Document, settings, path, token), ct);
                    if (written) received++; else reused++;
                }
                catch (Exception e) when (e is InvalidDataException or InvalidOperationException or Microsoft.Playwright.PlaywrightException)
                {
                    failed++;
                    if (errors.Count < 50) errors.Add($"Ticket {reference.Ticket.Id} · document {reference.Document.Identity}");
                }
            }
            if (batch.Items.Count > 0) LibraryProgress($"Pièces jointes · {received:N0} enregistrées, {reused:N0} déjà vérifiées, {failed:N0} à reprendre.");
        }
        return new { received, reused, failed, errors, folder = root, cancelled = false };
    }

}
