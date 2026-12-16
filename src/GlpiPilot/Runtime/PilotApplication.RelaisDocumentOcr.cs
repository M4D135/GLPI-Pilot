using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private sealed record DocumentScan(string Id, long Revision, DateTimeOffset Expires, string Path, string Hash,
        IReadOnlyList<int> Pages, int Previewed = 0, string Review = "");
    private DocumentScan? _documentScan;

    private DocumentScan CurrentScan(JsonElement args)
    {
        RequireRelaisDocuments();
        lock (_relaisDocumentsGate)
        {
            if (_documentScan is not { } entry || entry.Id != Text(args, "selection", 32)
                || entry.Revision != Revision || entry.Expires < DateTimeOffset.UtcNow)
                throw new InvalidOperationException("La sélection a changé ou expiré. Choisissez de nouveau le PDF.");
            return entry;
        }
    }

    private static void EnsureLocalScan(string path)
    {
        if (!OperatingSystem.IsWindows() || !path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)
            || new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("Choisissez un PDF sur un disque local Windows.");
        for (string? item = path; item is not null; item = Path.GetDirectoryName(item))
            if ((File.GetAttributes(item) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new InvalidDataException("Choisissez un fichier local accessible sans lien ni téléchargement.");
    }

    private void RegisterDocumentOcr()
    {
        Register("relais.documents.ocr.select", async (_, ct) =>
        {
            RequireRelaisDocuments();
            var revision = Revision;
            var path = await Host.OpenFileAsync("Choisir un PDF local pour la reconnaissance de texte", "Document PDF (*.pdf)|*.pdf");
            if (path is null) return new { cancelled = true };
            EnsureLocalScan(path);
            var source = await RelaisDocumentStore.ReadSourceAsync(path, ct);
            var pages = await Task.Run(() => RelaisDocumentTextReader.ScannedPages(source.Bytes, ct), ct);
            RequireRelaisDocuments();
            if (revision != Revision) throw new InvalidOperationException("La session a changé pendant la lecture.");
            var scan = new DocumentScan(Guid.NewGuid().ToString("N"), revision, DateTimeOffset.UtcNow.AddMinutes(20), path, source.Hash, pages);
            lock (_relaisDocumentsGate) _documentScan = pages.Count == 0 ? null : scan;
            return new { name = source.Name, selection = scan.Id, pages };
        });
        Register("relais.documents.ocr.preview", async (args, ct) =>
        {
            var scan = CurrentScan(args);
            var page = Number(args, "page", min: 1, max: RelaisDocumentLimits.Pages);
            if (!scan.Pages.Contains(page)) throw new InvalidDataException("Seule une page sans texte peut être reconnue.");
            EnsureLocalScan(scan.Path);
            var source = await RelaisDocumentStore.ReadSourceAsync(scan.Path, ct);
            if (source.Hash != scan.Hash) throw new InvalidDataException("Le PDF a changé. Choisissez-le à nouveau.");
            var result = await RelaisDocumentOcr.ReadAsync(source.Bytes, page, ct);
            var review = Guid.NewGuid().ToString("N");
            lock (_relaisDocumentsGate)
            {
                if (CurrentScan(args) != scan) throw new InvalidOperationException("La page choisie a changé.");
                _documentScan = scan with { Previewed = page, Review = review };
            }
            return new { page, review, preview = result.Preview, text = result.Text };
        });
        Register("relais.documents.ocr.import", async (args, ct) =>
        {
            var scan = CurrentScan(args);
            if (!Flag(args, "confirmed") || scan.Previewed == 0 || Text(args, "review", 32) != scan.Review)
                throw new InvalidOperationException("Relisez cette page avant de l’importer.");
            var body = Text(args, "text", RelaisDocumentOcr.MaximumText).Trim();
            if (body.Length == 0 || body.Contains('\0')) throw new InvalidDataException("Texte de la page manquant ou illisible.");
            var numbers = Flag(args, "numbersVerified");
            if (!numbers) body = Regex.Replace(body, @"\p{Nd}+(?:[.,:/-]\p{Nd}+)*", "[nombre incertain]");
            var name = RelaisVectors.Cut(Path.GetFileNameWithoutExtension(scan.Path), 180);
            var title = $"Transcription OCR relue · {name} · page {scan.Previewed} · "
                + (numbers ? "nombres vérifiés manuellement" : "nombres incertains retirés");
            lock (_relaisDocumentsGate)
            {
                if (CurrentScan(args) != scan) throw new InvalidOperationException("L’aperçu n’est plus actuel.");
                _documentScan = scan with { Previewed = 0, Review = "" };
            }
            var item = await RelaisDocuments.ImportOcrAsync($"{name} · OCR page {scan.Previewed}.txt", title + "\n" + body, ct);
            return new { document = DocumentView(item.Item), known = item.AlreadyKnown };
        });
    }
}
