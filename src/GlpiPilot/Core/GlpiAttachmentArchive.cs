using System.IO;
using System.Security.Cryptography;

namespace GlpiPilot.Core;

internal static class GlpiAttachmentArchive
{
    internal static async Task<bool> SaveAsync(string root, ObjectDocumentRef item,
        Func<string, CancellationToken, Task> download, CancellationToken ct)
    {
        _ = TicketLibraryRules.Key(item.Ticket);
        _ = TicketLinkPolicy.Validate(item.Ticket, item.Document);
        if (item.Document.Identity.Length > 20) throw new InvalidDataException("Identifiant de document GLPI trop long.");
        if (item.SourceHash.Length != 64 || !item.SourceHash.All(Uri.IsHexDigit)) throw new InvalidDataException("Empreinte de version du document invalide.");
        var directory = Path.Combine(root, "Ticket-" + item.Ticket.Id); Directory.CreateDirectory(directory);
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Le dossier du ticket est un lien.");
        var prefix = item.Document.Identity + "-" + item.SourceHash + "-";
        foreach (var file in Directory.EnumerateFiles(directory, prefix + "*"))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            var lastSeparator = stem.LastIndexOf('-');
            var hash = stem[(lastSeparator + 1)..];
            if (hash.Length != 64 || !hash.All(Uri.IsHexDigit) || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
            await using var saved = File.OpenRead(file);
            if (Convert.ToHexString(await SHA256.HashDataAsync(saved, ct)).Equals(hash, StringComparison.OrdinalIgnoreCase)) return false;
        }
        var extension = Path.GetExtension(item.Document.Title).ToLowerInvariant();
#if GLPI_PILOT_RUST
        var suffix = extension.Length is >= 2 and <= 5 && extension.Skip(1).All(char.IsAsciiLetter) ? extension : "";
        extension = RustInterop.Call<string>(new { kind = "glpiAttachmentExtension", suffix });
#else
        if (extension is not (".pdf" or ".txt" or ".csv" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".docx" or ".xlsx" or ".pptx" or ".zip" or ".odt" or ".ods")) extension = ".bin";
#endif
        var staging = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".download");
        try
        {
            await download(staging, ct);
            string hash;
            await using (var content = File.OpenRead(staging)) hash = Convert.ToHexString(await SHA256.HashDataAsync(content, ct));
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(directory, prefix + hash + extension);
            // A name collision can mean an operator changed an earlier copy. Preserve it.
            if (File.Exists(target)) target = Path.Combine(directory, prefix + Guid.NewGuid().ToString("N") + "-" + hash + extension);
            File.Move(staging, target); return true;
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }
}
