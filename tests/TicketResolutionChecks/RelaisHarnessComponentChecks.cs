using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using GlpiPilot.Core;

// The component as it is installed, from archives made here: nothing is downloaded.
internal static class RelaisHarnessComponentChecks
{
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static async Task<Exception> Refused<T>(Func<Task> action, string message) where T : Exception
    {
        try { await action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException(message);
    }
    private sealed class Reply(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(answer(request)); }
    }
    private static byte[] Archive(params (string Name, byte[] Content)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries) { using var stream = zip.CreateEntry(name).Open(); stream.Write(content); }
        return memory.ToArray();
    }
    private static RelaisModelFile File(byte[] archive) => RelaisHarnessComponent.Published with { Bytes = archive.Length, Sha256 = Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant() };

    internal static async Task InstallAsync(string root)
    {
        Require(RelaisHarnessComponent.Pinned(RelaisHarnessComponent.Published) && RelaisHarnessComponent.Published.DownloadUrl == "https://github.com/anomalyco/opencode/releases/download/v2.4.2/opencode-windows-x64-baseline.zip", "composant épinglé");
        Require(!RelaisHarnessComponent.Pinned(RelaisHarnessComponent.Published with { Sha256 = "" }) && !RelaisHarnessComponent.Pinned(RelaisHarnessComponent.Published with { Bytes = 0 }), "sans empreinte ou sans taille, pas de composant");
        Require(RelaisModelCatalog.Get(RelaisModelCatalog.FastId).DownloadUrl.StartsWith("https://huggingface.co/", StringComparison.Ordinal), "adresse des modèles inchangée");
        if (!OperatingSystem.IsWindows()) Require(!RelaisHarnessComponent.Available, "Windows seulement");
        Require(RelaisHarnessComponent.ExecutableSha256.Length == 64, "l’exécutable publié est connu");
        // These checks install a program of their own: the published executable is set aside, then known again.
        var published = RelaisHarnessComponent.ExecutableSha256;
        RelaisHarnessComponent.ExecutableSha256 = "";
        try { await InstallOwnAsync(root); }
        finally { RelaisHarnessComponent.ExecutableSha256 = published; }
    }

    private static async Task InstallOwnAsync(string root)
    {
        using var sandbox = AppPaths.EnterSimulation(Path.Combine(root, "GLPI-Pilot-Simulation-composant"));
        Require(RelaisHarnessComponent.Available && !RelaisHarnessComponent.IsInstalled && !RelaisHarnessComponent.Enabled, "absent et éteint au départ");
        RelaisHarnessComponent.Enable(false);
        await Refused<InvalidOperationException>(() => { RelaisHarnessComponent.Enable(true); return Task.CompletedTask; }, "rien à allumer");

        byte[] program = [.. "MZ"u8, .. RandomNumberGenerator.GetBytes(300_000)];
        var good = Archive(("LICENSE", "MIT"u8.ToArray()), ("bin/opencode.exe", program));
        int requests = 0; string asked = "";
        HttpClient Serving(byte[] bytes, int? stopAt = null) => new(new Reply(request =>
        {
            requests++; asked = request.RequestUri!.ToString();
            long from = request.Headers.Range?.Ranges.First().From ?? 0;
            var content = new ByteArrayContent(bytes[(int)from..(stopAt ?? bytes.Length)]);
            content.Headers.ContentLength = bytes.Length - from;
            if (from > 0) content.Headers.ContentRange = new ContentRangeHeaderValue(from, bytes.Length - 1, bytes.Length);
            return new(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = content };
        }));
        Task Install(byte[] archive, HttpClient http, CancellationToken ct = default) => RelaisHarnessComponent.InstallAsync(File(archive), null, http, ct, null);

        // Interrupted, then resumed where it stopped.
        using (var cut = Serving(good, 100_000)) await Refused<Exception>(() => Install(good, cut), "téléchargement coupé");
        Require(!RelaisHarnessComponent.IsInstalled, "rien d’installé à moitié");
        using (var whole = Serving(good)) await Install(good, whole);
        Require(requests == 2 && asked == RelaisHarnessComponent.Published.DownloadUrl, "adresse demandée : " + asked);
        Require(System.IO.File.ReadAllBytes(RelaisHarnessComponent.ExecutablePath).SequenceEqual(program), "un seul fichier, entier");
        Require(Directory.GetFiles(RelaisHarnessComponent.Root, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order(StringComparer.Ordinal).SequenceEqual([".install.lock", "opencode.exe", "recu.json"]), "rien d’autre : " + string.Join(", ", Directory.GetFiles(RelaisHarnessComponent.Root, "*", SearchOption.AllDirectories)));
        // The receipt of another archive is not a receipt: this build of the application knows one archive only.
        Require(!RelaisHarnessComponent.IsInstalled && (await Refused<InvalidDataException>(() => RelaisHarnessComponent.VerifiedAsync(default), "autre archive")).Message.Contains("n’est pas installé", StringComparison.Ordinal), "archive inconnue de l’application");
        var receipt = Path.Combine(Path.GetDirectoryName(RelaisHarnessComponent.ExecutablePath)!, "recu.json");
        System.IO.File.WriteAllText(receipt, System.IO.File.ReadAllText(receipt).Replace(File(good).Sha256, RelaisHarnessComponent.Published.Sha256, StringComparison.Ordinal));
        Require(RelaisHarnessComponent.IsInstalled && !RelaisHarnessComponent.Enabled, "installé, éteint");
        Require(await RelaisHarnessComponent.VerifiedAsync(default) == RelaisHarnessComponent.ExecutablePath, "vérifié");
        // A partial receipt is unavailable, including after this executable was verified and cached.
        var completeReceipt = System.IO.File.ReadAllText(receipt);
        foreach (var field in new[] { "Version", "Archive", "Bytes", "Sha256" })
        {
            foreach (var missing in new[] { true, false })
            {
                var partial = System.Text.Json.Nodes.JsonNode.Parse(completeReceipt)!.AsObject();
                if (missing) partial.Remove(field); else partial[field] = null;
                System.IO.File.WriteAllText(receipt, partial.ToJsonString());
                var reason = "reçu incomplet : " + field + (missing ? " absent" : " nul");
                Require(!RelaisHarnessComponent.IsInstalled, reason + " ne doit pas annoncer le composant installé");
                await Refused<InvalidDataException>(() => RelaisHarnessComponent.VerifiedAsync(default), reason + " doit refuser le démarrage");
                await Refused<InvalidOperationException>(() => { RelaisHarnessComponent.Enable(true); return Task.CompletedTask; }, reason + " doit refuser l’activation");
            }
        }
        // Reinstalling replaces the damaged receipt and restores the normal explicit activation path.
        using (var repair = Serving(good)) await Install(good, repair);
        System.IO.File.WriteAllText(receipt, System.IO.File.ReadAllText(receipt).Replace(File(good).Sha256, RelaisHarnessComponent.Published.Sha256, StringComparison.Ordinal));
        Require(RelaisHarnessComponent.IsInstalled && !RelaisHarnessComponent.Enabled, "reçu réparé : installé, éteint");
        Require(await RelaisHarnessComponent.VerifiedAsync(default) == RelaisHarnessComponent.ExecutablePath, "reçu réparé et vérifié");
        RelaisHarnessComponent.Enable(true);
        Require(RelaisHarnessComponent.Enabled, "allumé");
        // The person turned that version on, and no other.
        var accepted = Path.Combine(RelaisHarnessComponent.Root, "actif");
        System.IO.File.WriteAllText(accepted, "2.3.0");
        Require(!RelaisHarnessComponent.Enabled, "allumé pour une autre version : éteint");
        System.IO.File.WriteAllText(accepted, "");
        Require(!RelaisHarnessComponent.Enabled, "accord illisible : éteint");
        RelaisHarnessComponent.Enable(true);
        using (var again = Serving(good)) await Install(good, again);
        Require(!RelaisHarnessComponent.Enabled && !System.IO.File.Exists(accepted), "installé de nouveau : il attend d’être allumé");
        System.IO.File.WriteAllText(receipt, System.IO.File.ReadAllText(receipt).Replace(File(good).Sha256, RelaisHarnessComponent.Published.Sha256, StringComparison.Ordinal));
        RelaisHarnessComponent.Enable(true);
        // Once the application knows the executable itself, a receipt written with another one is none.
        RelaisHarnessComponent.ExecutableSha256 = Convert.ToHexString(SHA256.HashData(program));
        try
        {
            Require(RelaisHarnessComponent.IsInstalled, "exécutable connu");
            byte[] swapped = [.. "MZ programme quelconque"u8];
            var replaced = System.IO.File.ReadAllText(receipt);
            System.IO.File.WriteAllBytes(RelaisHarnessComponent.ExecutablePath, swapped);
            System.IO.File.WriteAllText(receipt, System.Text.Json.JsonSerializer.Serialize(new RelaisHarnessComponent.Receipt(RelaisHarnessComponent.Version, RelaisHarnessComponent.Published.Sha256, swapped.Length, Convert.ToHexString(SHA256.HashData(swapped)).ToLowerInvariant())));
            Require(!RelaisHarnessComponent.IsInstalled, "exécutable remplacé avec son reçu");
            await Refused<InvalidDataException>(() => RelaisHarnessComponent.VerifiedAsync(default), "exécutable remplacé avec son reçu");
            System.IO.File.WriteAllBytes(RelaisHarnessComponent.ExecutablePath, program); System.IO.File.WriteAllText(receipt, replaced);
        }
        finally { RelaisHarnessComponent.ExecutableSha256 = ""; }
        // Changed since: same size, another content.
        var changed = (byte[])program.Clone(); changed[^1] ^= 1;
        System.IO.File.WriteAllBytes(RelaisHarnessComponent.ExecutablePath, changed);
        System.IO.File.SetLastWriteTimeUtc(RelaisHarnessComponent.ExecutablePath, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await Refused<InvalidDataException>(() => RelaisHarnessComponent.VerifiedAsync(default), "contenu changé");
        System.IO.File.WriteAllBytes(RelaisHarnessComponent.ExecutablePath, changed[..^5]);
        Require(!RelaisHarnessComponent.IsInstalled, "fichier incomplet");
        await Refused<InvalidDataException>(() => RelaisHarnessComponent.VerifiedAsync(default), "fichier incomplet");

        // Another content than the published one, whatever its size.
        var other = (byte[])good.Clone(); other[200_000] ^= 1;
        using (var altered = Serving(other)) await Refused<InvalidDataException>(() => RelaisHarnessComponent.InstallAsync(File(good), null, altered, default, null), "contenu altéré");
        Require(!System.IO.File.Exists(Path.Combine(RelaisHarnessComponent.Root, RelaisHarnessComponent.Published.FileName + ".partial")), "rien de gardé d’un contenu altéré");
        using (var longer = Serving([.. good, 0])) await Refused<Exception>(() => RelaisHarnessComponent.InstallAsync(File(good), null, longer, default, null), "taille dépassée");
        foreach (var (archive, why) in new (byte[], string)[] { (Archive(("lisez.txt", program)), "aucun exécutable"), (Archive(("a.exe", program), ("b.exe", program)), "deux exécutables"), (Archive(("opencode.exe", "#!/bin/sh"u8.ToArray())), "pas un programme"), (Encoding.UTF8.GetBytes("pas une archive"), "pas une archive") })
        {
            using var http = Serving(archive);
            await Refused<InvalidDataException>(() => Install(archive, http), why);
            Require(Directory.GetDirectories(RelaisHarnessComponent.Root, "*.tmp").Length == 0, why + " : rien de laissé");
        }
        // From a file the person chose: the same archive, or none. The file is hers: it stays.
        var chosen = Path.Combine(root, "choisie.zip");
        System.IO.File.WriteAllBytes(chosen, other);
        await Refused<InvalidDataException>(() => RelaisHarnessComponent.InstallAsync(File(good), chosen, null, default, null), "autre fichier");
        await Refused<InvalidDataException>(() => RelaisHarnessComponent.ImportAsync(chosen, default), "autre archive que celle de l’application");
        System.IO.File.WriteAllBytes(chosen, good);
        await RelaisHarnessComponent.InstallAsync(File(good), chosen, null, default, null);
        Require(System.IO.File.Exists(chosen) && System.IO.File.ReadAllBytes(RelaisHarnessComponent.ExecutablePath).SequenceEqual(program), "importé");
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            using var http = Serving(good);
            await Refused<OperationCanceledException>(() => Install(good, http, stop.Token), "annulation");
        }
        await Refused<InvalidOperationException>(() => RelaisHarnessComponent.InstallAsync(RelaisHarnessComponent.Published with { Sha256 = "" }, chosen, null, default, null), "sans empreinte");
        RelaisHarnessComponent.Remove();
        Require(!RelaisHarnessComponent.IsInstalled && !RelaisHarnessComponent.Enabled && Directory.GetFiles(RelaisHarnessComponent.Root, "*", SearchOption.AllDirectories) is [var left] && left.EndsWith(".install.lock", StringComparison.Ordinal), "retiré");
        Require(!OperatingSystem.IsWindows() || Directory.GetDirectories(RelaisHarnessComponent.Root).Length == 0, "aucun dossier");
    }
}
