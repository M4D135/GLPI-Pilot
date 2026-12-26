using GlpiPilot.Core;
using System.Diagnostics;
using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Pipes;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

internal static class RelaisModelChecks
{
    // The fake engines do not parse tensor data. Their sparse fixtures still carry a plausible GGUF header, so a
    // real zero-filled placeholder is no longer indistinguishable from these deliberately synthetic weights.
    internal static void WriteWeights(string path, RelaisModelFile model)
    {
        using var weights = File.Create(path);
        weights.SetLength(model.Bytes);
        weights.Write(Header());
    }

    private static byte[] Header()
    {
        var header = new byte[24];
        "GGUF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 3);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16), 1);
        return header;
    }

    internal static async Task AdoptionAsync(string root)
    {
        // Keep the catalogue names, including the browser's non-numbered n-gram file,
        // but exercise both SHA-256 checks with a few hundred bytes.
        var catalog = RelaisModelCatalog.Language(RelaisModelCatalog.Qwen4Id);
        var weights = new byte[128];
        var table = new byte[256];
        Header().CopyTo(weights, 0);
        Header().CopyTo(table, 0);
        var companion = catalog.AdditionalFiles.Single() with
        {
            Bytes = table.Length, Sha256 = Convert.ToHexString(SHA256.HashData(table))
        };
        var model = catalog with
        {
            Bytes = weights.Length, Sha256 = Convert.ToHexString(SHA256.HashData(weights)), AdditionalFiles = [companion]
        };
        using var offline = new HttpClient(new Reply(_ => throw new Exception("Un GGUF local valide a déclenché une requête HTTP.")));
        foreach (var scenario in new[] { "adopt", "repair", "bad-weights", "bad-table", "collision", "split", "cancel" })
        {
            var scope = Path.Combine(root, "GLPI-Pilot-Simulation-adopt-" + scenario);
            using var sandbox = AppPaths.EnterSimulation(scope);
            var pack = Path.Combine(scope, "pack");
            var directory = Path.Combine(scope, "Relais", "models");
            Directory.CreateDirectory(directory);
            Directory.CreateDirectory(Path.Combine(pack, "bin"));
            File.WriteAllBytes(RelaisModelCatalog.ExecutablePath(pack), []);
            var first = Path.Combine(directory, Path.GetFileName(model.RemoteFile));
            var alias = Path.Combine(scenario == "split" ? Directory.CreateDirectory(Path.Combine(pack, "models")).FullName : directory,
                Path.GetFileName(companion.RemoteFile));
            var firstTarget = Path.Combine(directory, model.FileName);
            var secondTarget = Path.Combine(directory, companion.FileName);
            var suppliedWeights = weights.ToArray();
            var suppliedTable = table.ToArray();
            if (scenario == "bad-weights") suppliedWeights[^1] ^= 1;
            if (scenario == "bad-table") suppliedTable[^1] ^= 1;
            File.WriteAllBytes(first, suppliedWeights);
            File.WriteAllBytes(alias, suppliedTable);
            if (scenario == "collision") File.WriteAllBytes(secondTarget, [42]);
            if (RelaisModelCatalog.WeightsPath(pack, model) is not null)
                throw new Exception("La paire ne doit pas être installée avant la vérification et le renommage.");

            var reports = new List<long>();
            using var stop = new CancellationTokenSource();
            var progress = new Reports(bytes => { reports.Add(bytes); if (scenario == "cancel") stop.Cancel(); });
            if (scenario is "adopt" or "repair")
            {
                if (scenario == "adopt")
                    await RelaisModelCatalog.AdoptLocalAsync(pack, model, default, progress);
                else
                    await RelaisModelCatalog.InstallFileAsync(pack, model, directory, offline, default, progress);
                if (reports.LastOrDefault() != model.DownloadBytes || RelaisModelCatalog.WeightsPath(pack, model) != firstTarget
                    || File.Exists(alias) || !File.ReadAllBytes(firstTarget).SequenceEqual(weights)
                    || !File.ReadAllBytes(secondTarget).SequenceEqual(table) || Directory.GetFiles(directory, "*.gguf").Length != 2)
                    throw new Exception("Les deux GGUF vérifiés doivent être disponibles sous leurs noms locaux, sans copie supplémentaire.");
                await RelaisModelCatalog.InstallFileAsync(pack, model, directory, offline, default);
                continue;
            }

            try
            {
                await RelaisModelCatalog.AdoptLocalAsync(pack, model, stop.Token, progress);
                throw new Exception("Adoption acceptée à tort : " + scenario);
            }
            catch (OperationCanceledException) when (scenario == "cancel" && stop.IsCancellationRequested) { }
            catch (InvalidDataException error) when (scenario is "bad-weights" or "bad-table")
            {
                if (!error.Message.Contains("SHA-256", StringComparison.Ordinal)
                    || !error.Message.Contains(Path.GetFileName(scenario == "bad-table" ? alias : first), StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Le contrôle doit désigner le GGUF dont l’empreinte est invalide.", error);
            }
            catch (InvalidDataException) when (scenario is "collision" or "split") { }
            if (scenario == "collision")
            {
                try
                {
                    await RelaisModelCatalog.InstallFileAsync(pack, model, directory, offline, default);
                    throw new Exception("La réparation a accepté de remplacer une cible en conflit avec le nom du navigateur.");
                }
                catch (InvalidDataException) { }
            }
            if (!File.ReadAllBytes(first).SequenceEqual(suppliedWeights) || !File.ReadAllBytes(alias).SequenceEqual(suppliedTable)
                || (scenario == "collision" ? !File.ReadAllBytes(secondTarget).SequenceEqual(new byte[] { 42 }) : File.Exists(secondTarget)))
                throw new Exception("Une adoption refusée a modifié les fichiers : " + scenario);
        }
    }

    internal static async Task StorageAsync(string root)
    {
        if (OperatingSystem.IsWindows()) await WindowsInputPipeAsync();
        var scope = Path.Combine(root, "GLPI-Pilot-Simulation-models");
        using var sandbox = AppPaths.EnterSimulation(scope);
        var pack = Path.Combine(root, "pack");
        var directory = Path.Combine(scope, "Relais", "models");
        Directory.CreateDirectory(directory);
        Directory.CreateDirectory(Path.Combine(pack, "bin"));
        File.WriteAllBytes(RelaisModelCatalog.ExecutablePath(pack), []);
        var options = RelaisModelCatalog.List(pack);
        if (options.Count != RelaisModelCatalog.ChatIds.Length || options.Any(row => row.Installed || !row.EngineInstalled)
            || RelaisModelCatalog.SelectedId(pack) != RelaisModelCatalog.DistilledId) throw new Exception("État du catalogue vide incorrect.");
        var mini = RelaisModelCatalog.Get(RelaisModelCatalog.DistilledId);
        var phantom = Path.Combine(directory, mini.FileName);
        using (var weights = File.Create(phantom)) weights.SetLength(mini.Bytes);
        try
        {
            var row = RelaisModelCatalog.List(pack).Single(option => option.Id == mini.Id);
            if (row.Installed || row.Issue.Length == 0 || RelaisModelCatalog.WeightsPath(pack, mini) is not null)
                throw new Exception("Un fichier rempli de zéros à la bonne taille ne doit pas être annoncé installé.");
            WriteWeights(phantom, mini);
            if (RelaisModelCatalog.WeightsPath(pack, mini) != phantom) throw new Exception("Un en-tête GGUF plausible doit être lisible sans parcourir tous les poids.");
            foreach (var corrupt in new[] { 0, 4, 8, 16 })
            {
                var header = Header(); header[corrupt] = 0;
                using (var weights = File.OpenWrite(phantom)) weights.Write(header);
                if (RelaisModelCatalog.List(pack).Single(option => option.Id == mini.Id).Installed)
                    throw new Exception("En-tête GGUF invalide accepté : " + corrupt + ".");
            }
            var excessive = Header(); excessive.AsSpan(8, 8).Fill(0xff);
            using (var weights = File.OpenWrite(phantom)) weights.Write(excessive);
            if (RelaisModelCatalog.WeightsPath(pack, mini) is not null) throw new Exception("Nombre de tenseurs incohérent accepté.");
            WriteWeights(phantom, mini);
            using (var weights = File.OpenWrite(phantom)) weights.SetLength(mini.Bytes - 1);
            if (RelaisModelCatalog.WeightsPath(pack, mini) is not null) throw new Exception("Poids tronqués acceptés.");
            File.Move(phantom, phantom + ".partial");
            if (RelaisModelCatalog.List(pack).Single(option => option.Id == mini.Id) is not { Installed: false, Issue.Length: 0 })
                throw new Exception("Un téléchargement partiel ne doit pas être annoncé installé.");
        }
        finally { File.Delete(phantom); File.Delete(phantom + ".partial"); }
        // The search by meaning is downloaded like a model and never becomes the one that writes: not in the list of the language
        // models, refused as a choice, and not chosen when it is the only one installed.
        var meaning = RelaisModelCatalog.MeaningOption(pack);
        if (meaning is not { Id: RelaisModelCatalog.MeaningId, Installed: false, EngineInstalled: true, Recommended: false } || options.Any(row => row.Id == meaning.Id)
            || RelaisModelCatalog.Get(meaning.Id) != RelaisModelCatalog.Meaning) throw new Exception("La recherche par le sens est mal présentée.");
        var vectors = Path.Combine(directory, RelaisModelCatalog.Meaning.FileName);
        WriteWeights(vectors, RelaisModelCatalog.Meaning);
        try
        {
            if (!RelaisModelCatalog.MeaningOption(pack).Installed || RelaisModelCatalog.List(pack).Any(row => row.Installed) || RelaisModelCatalog.SelectedId(pack) != RelaisModelCatalog.DistilledId)
                throw new Exception("La recherche par le sens est prise pour un modèle de langage.");
            try { RelaisModelCatalog.Select(pack, meaning.Id); throw new Exception("La recherche par le sens a été choisie pour écrire."); }
            catch (InvalidDataException) { }
        }
        finally { File.Delete(vectors); }
        var ranking = RelaisModelCatalog.RankingOption(pack);
        if (ranking is not { Id: RelaisModelCatalog.RankingId, Installed: false, EngineInstalled: true, Recommended: false }
            || options.Any(row => row.Id == ranking.Id) || RelaisModelCatalog.ChatIds.Contains(ranking.Id)
            || RelaisModelCatalog.Get(ranking.Id) != RelaisModelCatalog.Ranking)
            throw new Exception("Le reclasseur doit rester un composant distinct du catalogue de chat.");
        var rankWeights = Path.Combine(directory, RelaisModelCatalog.Ranking.FileName);
        var bundledRank = Path.Combine(pack, "models", RelaisModelCatalog.Ranking.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(bundledRank)!);
        WriteWeights(rankWeights, RelaisModelCatalog.Ranking);
        WriteWeights(bundledRank, RelaisModelCatalog.Ranking);
        File.WriteAllBytes(rankWeights + ".partial", [1, 2, 3]);
        try
        {
            if (!RelaisModelCatalog.RankingOption(pack).Installed || RelaisModelCatalog.List(pack).Any(row => row.Installed)
                || RelaisModelCatalog.SelectedId(pack) != RelaisModelCatalog.DistilledId || RelaisModelCatalog.LanguageForWeights(rankWeights) is not null)
                throw new Exception("Le reclasseur installé ne doit jamais devenir le modèle de langage.");
            try { RelaisModelCatalog.Select(pack, ranking.Id); throw new Exception("Le reclasseur a été choisi pour écrire."); }
            catch (InvalidDataException) { }
            WriteWeights(vectors, RelaisModelCatalog.Meaning);
            WriteWeights(phantom, mini);
            RelaisModelCatalog.RemoveRanking(pack);
            if (File.Exists(rankWeights) || File.Exists(bundledRank) || File.Exists(rankWeights + ".partial")
                || RelaisModelCatalog.RankingOption(pack).Installed || !RelaisModelCatalog.MeaningOption(pack).Installed
                || RelaisModelCatalog.WeightsPath(pack, mini) != phantom)
                throw new Exception("Le retrait doit effacer seulement les poids du reclasseur, sans repli sur une autre copie.");
            File.WriteAllBytes(rankWeights, [0, 0, 0]);
            if (RelaisModelCatalog.RankingOption(pack) is not { Installed: false, Issue.Length: > 0 })
                throw new Exception("Un reclasseur tronqué doit être proposé à la réparation.");
            var bundleLease = Path.Combine(pack, "models", ".install.lock");
            File.Delete(bundleLease);
            RelaisModelCatalog.RemoveRanking(pack);
            if (RelaisModelCatalog.RankingOption(pack) is not { Installed: false, Issue.Length: 0 } || File.Exists(bundleLease))
                throw new Exception("Le retrait doit rendre un état absent sans écrire dans le pack qui ne contient pas de reclasseur.");
            File.WriteAllBytes(rankWeights + ".partial", [1, 2, 3]);
            if (RelaisModelCatalog.RankingOption(pack) is not { Installed: false, Issue.Length: 0, Removable: true })
                throw new Exception("Un téléchargement de reclasseur interrompu doit rester retirable après réouverture.");
            RelaisModelCatalog.RemoveRanking(pack);
            if (RelaisModelCatalog.RankingOption(pack).Removable || File.Exists(rankWeights + ".partial"))
                throw new Exception("Le retrait doit aussi effacer les poids partiels du reclasseur.");
        }
        finally { File.Delete(rankWeights); File.Delete(rankWeights + ".partial"); File.Delete(bundledRank); File.Delete(vectors); File.Delete(phantom); }
        // Without a valid choice, the only installed model serves, whatever it is.
        foreach (var only in new[] { RelaisModelCatalog.FastId, RelaisModelCatalog.BalancedId, RelaisModelCatalog.PortableId, RelaisModelCatalog.DistilledId })
        {
            var path = Path.Combine(directory, RelaisModelCatalog.Get(only).FileName);
            WriteWeights(path, RelaisModelCatalog.Get(only));
            try
            {
                if (RelaisModelCatalog.SelectedId(pack) != only) throw new Exception("Seul modèle installé ignoré : " + only + ".");
                RelaisModelCatalog.Select(pack, only);
                if (RelaisModelCatalog.SelectedId(pack) != only || !new RelaisLocalModel(pack, only).Installed)
                    throw new Exception("Un modèle déjà installé doit rester sélectionnable et utilisable : " + only + ".");
                if (!RelaisModelCatalog.IsCurrent(only) && (RelaisModelCatalog.SelectionNotice(only).Length == 0
                    || RelaisModelCatalog.List(pack).Any(option => option.Id == only)))
                    throw new Exception("Un ancien modèle doit rester utilisable sans revenir dans la liste proposée : " + only + ".");
                if (only == RelaisModelCatalog.FastId)
                {
                    var currentPath = Path.Combine(directory, mini.FileName);
                    WriteWeights(currentPath, mini);
                    try
                    {
                        if (RelaisModelCatalog.SelectedId(pack) != only)
                            throw new Exception("L’installation d’un modèle courant ne doit pas remplacer le choix explicite d’un ancien modèle.");
                        File.Delete(Path.Combine(scope, "Relais", "selected-model.txt"));
                        if (RelaisModelCatalog.SelectedId(pack) != RelaisModelCatalog.DistilledId)
                            throw new Exception("Sans choix explicite, le mini installé doit être préféré à l’ancien 2B.");
                        RelaisModelCatalog.Select(pack, only);
                    }
                    finally { File.Delete(currentPath); }
                }
            }
            finally { File.Delete(path); }
        }
        byte[] bytes = new byte[128]; Header().CopyTo(bytes, 0); Encoding.UTF8.GetBytes("poids de démonstration").CopyTo(bytes, 64);
        var file = RelaisModelCatalog.Get(RelaisModelCatalog.FastId) with
        {
            FileName = "weights.gguf", Bytes = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes))
        };
        var target = Path.Combine(directory, file.FileName);
        await File.WriteAllBytesAsync(target + ".partial", bytes[..4]);
        var calls = 0;
        using var client = new HttpClient(new Reply(request =>
        {
            calls++;
            if (request.RequestUri!.AbsoluteUri != file.DownloadUrl || request.Headers.Range?.Ranges.Single().From != 4)
                throw new Exception("Révision de modèle ou demande de reprise incorrecte.");
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(bytes[4..]) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(4, bytes.Length - 1, bytes.Length);
            return response;
        }));
        await RelaisModelCatalog.InstallFileAsync(pack, file, directory, client, default);
        await RelaisModelCatalog.InstallFileAsync(pack, file, directory, client, default);
        if (calls != 1 || File.Exists(target + ".partial") || !(await File.ReadAllBytesAsync(target)).SequenceEqual(bytes))
            throw new Exception("La publication atomique ou la reprise a échoué.");
        // A plausible header is not a full integrity check. Verify/repair hashes every byte; a failed connection keeps
        // the suspect file in place, and the next verified replacement preserves it atomically under another name.
        var corruptWeights = (byte[])bytes.Clone(); corruptWeights[^1] = 1;
        await File.WriteAllBytesAsync(target, corruptWeights);
        if (RelaisModelCatalog.WeightsPath(pack, file) != target) throw new Exception("L’état rapide doit lire seulement l’en-tête.");
        using var corruptedReplacement = new HttpClient(new Reply(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(corruptWeights) }));
        try { await RelaisModelCatalog.InstallFileAsync(pack, file, directory, corruptedReplacement, default); throw new Exception("Réparation à l’empreinte incorrecte acceptée."); }
        catch (InvalidDataException) { }
        if (!(await File.ReadAllBytesAsync(target)).SequenceEqual(corruptWeights)
            || File.Exists(target + ".partial") || Directory.GetFiles(directory, file.FileName + ".invalid.*").Length != 0)
            throw new Exception("Une réparation à l’empreinte incorrecte doit laisser l’ancien fichier en place.");
        using var unavailable = new HttpClient(new Reply(_ => throw new HttpRequestException("Indisponible")));
        try { await RelaisModelCatalog.InstallFileAsync(pack, file, directory, unavailable, default); throw new Exception("Connexion indisponible ignorée."); }
        catch (HttpRequestException) { }
        if (!(await File.ReadAllBytesAsync(target)).SequenceEqual(corruptWeights)
            || Directory.GetFiles(directory, file.FileName + ".invalid.*").Length != 0 || RelaisModelCatalog.WeightsPath(pack, file) is not null)
            throw new Exception("Les poids invalides doivent rester intacts mais indisponibles après l’échec de la réparation.");
        using var replacement = new HttpClient(new Reply(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        await RelaisModelCatalog.InstallFileAsync(pack, file, directory, replacement, default);
        var preserved = Directory.GetFiles(directory, file.FileName + ".invalid.*");
        if (!(await File.ReadAllBytesAsync(target)).SequenceEqual(bytes) || preserved.Length != 1
            || !(await File.ReadAllBytesAsync(preserved[0])).SequenceEqual(corruptWeights) || RelaisModelCatalog.WeightsPath(pack, file) != target)
            throw new Exception("La réparation doit publier les poids vérifiés et conserver les anciens octets.");
        Directory.CreateDirectory(Path.Combine(pack, "models"));
        var badBundled = Path.Combine(pack, "models", file.FileName);
        await File.WriteAllBytesAsync(badBundled, new byte[bytes.Length]);
        await RelaisModelCatalog.InstallFileAsync(pack, file, directory, unavailable, default);
        if (RelaisModelCatalog.WeightsPath(pack, file) != target || (await File.ReadAllBytesAsync(badBundled)).Any(value => value != 0))
            throw new Exception("Les poids utilisateurs valides doivent passer avant un ancien fichier du pack, qui reste intact.");
        var rescue = file with { FileName = "rescue.gguf" };
        var brokenPack = Path.Combine(pack, "models", rescue.FileName);
        await File.WriteAllBytesAsync(brokenPack, new byte[bytes.Length]);
        await RelaisModelCatalog.InstallFileAsync(pack, rescue, directory, replacement, default);
        if (RelaisModelCatalog.WeightsPath(pack, rescue) != Path.Combine(directory, rescue.FileName)
            || (await File.ReadAllBytesAsync(brokenPack)).Any(value => value != 0))
            throw new Exception("Un fichier invalide du pack doit permettre une installation utilisateur sans modifier le pack.");
        using var bad = new HttpClient(new Reply(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        var wrongHash = file with { FileName = "incorrect.gguf", Sha256 = new string('0', 64) };
        try { await RelaisModelCatalog.InstallFileAsync(pack, wrongHash, directory, bad, default); throw new Exception("Mauvaise empreinte acceptée."); }
        catch (InvalidDataException) { if (File.Exists(Path.Combine(directory, wrongHash.FileName))) throw; }
        var imported = file with { FileName = "import.gguf" };
        var zip = Path.Combine(root, "pack.zip");
        void WriteZip(params (string Name, byte[] Data)[] entries)
        {
            using var stream = File.Create(zip); using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            foreach (var item in entries) { using var blob = archive.CreateEntry(item.Name).Open(); blob.Write(item.Data); }
        }
        var importTarget = Path.Combine(directory, imported.FileName);
        await File.WriteAllBytesAsync(importTarget, corruptWeights);
        WriteZip(("wad/relais/models/import.gguf", corruptWeights));
        try { await RelaisModelCatalog.ImportArchiveAsync(pack, zip, directory, [imported], default); throw new Exception("Import de réparation corrompu accepté."); }
        catch (InvalidDataException) { }
        if (!(await File.ReadAllBytesAsync(importTarget)).SequenceEqual(corruptWeights)
            || Directory.GetFiles(directory, imported.FileName + ".invalid.*").Length != 0)
            throw new Exception("Un import invalide doit garder les anciens poids à leur emplacement.");
        WriteZip(("wad/relais/models/import.gguf", bytes), ("wad/relais/bin/extra.exe", new byte[] { 1 }));
        var id = await RelaisModelCatalog.ImportArchiveAsync(pack, zip, directory, [imported], default);
        if (id != file.Id || !File.Exists(zip) || !(await File.ReadAllBytesAsync(Path.Combine(directory, "import.gguf"))).SequenceEqual(bytes)
            || File.Exists(Path.Combine(directory, "extra.exe"))) throw new Exception("Le pack n’a pas été importé correctement.");
        var beforeImport = Directory.GetFiles(directory, imported.FileName + ".invalid.*");
        if (beforeImport.Length != 1 || !(await File.ReadAllBytesAsync(beforeImport[0])).SequenceEqual(corruptWeights))
            throw new Exception("L’import doit conserver les anciens poids lorsqu’il les répare.");
        // A 9B or 27B release can store its directory offset in ZIP64 records.
        var normal = await File.ReadAllBytesAsync(zip);
        int eocd = normal.Length - 22;
        var extended = new byte[normal.Length + 76];
        normal.AsSpan(0, eocd).CopyTo(extended);
        var large = extended.AsSpan(eocd, 56);
        BinaryPrimitives.WriteUInt32LittleEndian(large, 0x06064b50);
        BinaryPrimitives.WriteUInt64LittleEndian(large[4..], 44);
        BinaryPrimitives.WriteUInt32LittleEndian(large[12..], 0x002d002d);
        BinaryPrimitives.WriteUInt64LittleEndian(large[24..], 2);
        BinaryPrimitives.WriteUInt64LittleEndian(large[32..], 2);
        BinaryPrimitives.WriteUInt64LittleEndian(large[40..], BinaryPrimitives.ReadUInt32LittleEndian(normal.AsSpan(eocd + 12)));
        BinaryPrimitives.WriteUInt64LittleEndian(large[48..], BinaryPrimitives.ReadUInt32LittleEndian(normal.AsSpan(eocd + 16)));
        var locator = extended.AsSpan(eocd + 56, 20);
        BinaryPrimitives.WriteUInt32LittleEndian(locator, 0x07064b50);
        BinaryPrimitives.WriteUInt64LittleEndian(locator[8..], (ulong)eocd);
        BinaryPrimitives.WriteUInt32LittleEndian(locator[16..], 1);
        normal.AsSpan(eocd).CopyTo(extended.AsSpan(eocd + 76));
        extended.AsSpan(eocd + 76 + 8, 12).Fill(0xff);
        await File.WriteAllBytesAsync(zip, extended);
        if (await RelaisModelCatalog.ImportArchiveAsync(pack, zip, directory, [imported], default) != id)
            throw new Exception("Le pack ZIP64 n’a pas été reconnu.");
        foreach (var invalid in new[] {
            new[] { (Name: "../import.gguf", Data: bytes) },
            new[] { (Name: "import.gguf", Data: bytes), (Name: "autre.gguf", Data: bytes) },
            new[] { (Name: "import.gguf", Data: new byte[bytes.Length]) } })
        {
            WriteZip(invalid);
            try { await RelaisModelCatalog.ImportArchiveAsync(pack, zip, directory, [imported], default); throw new Exception("Pack invalide admis."); }
            catch (InvalidDataException) { if (!(await File.ReadAllBytesAsync(Path.Combine(directory, "import.gguf"))).SequenceEqual(bytes)) throw; }
        }
        var json = RelaisLocalModel.JsonOutput("""<think>{"hidden":true}</think> {"ok":true} [end of text]""");
        if (json != """{"ok":true}""") throw new Exception("Des notes privées ont été publiées.");
        try { RelaisLocalModel.JsonOutput("""{"x":1} {"x":2}"""); throw new Exception("Deux sorties incompatibles ont été acceptées."); }
        catch (IOException) { }
    }

    // Advice follows installed memory, while tight models also need their full working set plus one free GiB.
    internal static Task Advice(string root)
    {
        const long gib = 1L << 30;
        var pack = Path.Combine(root, "pack-advice");
        Directory.CreateDirectory(Path.Combine(pack, "bin"));
        File.WriteAllBytes(RelaisModelCatalog.ExecutablePath(pack), []);
        // A larger memory budget does not force both alternative families to use their heaviest weights.
        var roomy = RelaisModelCatalog.List(pack, (64 * gib, 48 * gib));
        var compact = new[] { roomy.Single(m => m.Recommended).Id, RelaisModelCatalog.GraniteMicroId, RelaisModelCatalog.Gemma4Id };
        if (!RelaisModelCatalog.Shortlist(roomy).SequenceEqual(compact)
            || !RelaisModelCatalog.Shortlist(roomy.Reverse().ToArray()).SequenceEqual(compact))
            throw new Exception("Les deux alternatives compactes doivent rester accessibles quel que soit l’ordre du catalogue.");
        var limited = roomy.Select(m => m.Id == RelaisModelCatalog.Gemma4Id ? m with { Issue = "Indisponible" } : m).ToList();
        if (RelaisModelCatalog.Shortlist(limited).LastOrDefault() != RelaisModelCatalog.Gemma12Id)
            throw new Exception("La liste courte doit écarter un modèle indisponible.");
        // The current catalogue is exactly the distilled 4B / distilled 9B / three Qwen4 variants. Old models remain selectable.
        // Those on trial come after them: nothing advises one, whatever the memory.
        string[] current = [RelaisModelCatalog.DistilledId, RelaisModelCatalog.MediumId, RelaisModelCatalog.Qwen4Iq2Id, RelaisModelCatalog.Qwen4Iq3Id, RelaisModelCatalog.Qwen4Id,
            RelaisModelCatalog.Qwen4Iq3SId, RelaisModelCatalog.Qwen4Iq2SId, RelaisModelCatalog.Qwen4UdIq2MId, RelaisModelCatalog.Gemma26Id, RelaisModelCatalog.Gemma12Id, RelaisModelCatalog.Gemma4Id,
            RelaisModelCatalog.Granite8Id, RelaisModelCatalog.GraniteMicroId];
        if (!RelaisModelCatalog.ChatIds.SequenceEqual(current) || RelaisModelCatalog.ChatIds.Distinct(StringComparer.Ordinal).Count() != current.Length
            || !RelaisModelCatalog.List(pack).Select(option => option.Id).SequenceEqual(current)
            || current.Any(id => !RelaisModelCatalog.IsCurrent(id) || RelaisModelCatalog.SelectionNotice(id).Length != 0)
            || RelaisModelCatalog.IsCurrent(RelaisModelCatalog.FastId) || RelaisModelCatalog.IsCurrent(RelaisModelCatalog.BalancedId))
            throw new Exception("La liste proposée doit contenir les cinq modèles dans l’ordre des téléchargements croissants, puis les huit à l’essai.");
        foreach (var (total, available, mini, medium, qwen4, advised) in new[]
        {
            (8 * gib, 6 * gib, "tight", "too-large", "too-large", RelaisModelCatalog.DistilledId),
            (8 * gib, 51 * gib / 10, "tight", "too-large", "too-large", RelaisModelCatalog.DistilledId),
            (8 * gib, 51 * gib / 10 - 1, "tight", "too-large", "too-large", ""),
            (8 * gib, 3 * gib, "tight", "too-large", "too-large", ""),
            (4 * gib, 3 * gib, "too-large", "too-large", "too-large", ""),
            (15 * gib - 1, 10 * gib, "ok", "tight", "too-large", RelaisModelCatalog.DistilledId),
            (15 * gib, 92 * gib / 10, "ok", "tight", "too-large", RelaisModelCatalog.MediumId),
            (15 * gib, 92 * gib / 10 - 1, "ok", "tight", "too-large", RelaisModelCatalog.DistilledId),
            (16 * gib, 10 * gib, "ok", "tight", "too-large", RelaisModelCatalog.MediumId),
            (16 * gib, 6 * gib, "ok", "tight", "too-large", RelaisModelCatalog.DistilledId),
            (23 * gib, 4 * gib, "ok", "ok", "too-large", RelaisModelCatalog.MediumId),
            (30 * gib - 1, 20 * gib, "ok", "ok", "tight", RelaisModelCatalog.Qwen4Iq3Id),
            (30 * gib, 175 * gib / 10, "ok", "ok", "tight", RelaisModelCatalog.Qwen4Id),
            (30 * gib, 175 * gib / 10 - 1, "ok", "ok", "tight", RelaisModelCatalog.Qwen4Iq3Id),
            (32 * gib, 20 * gib, "ok", "ok", "tight", RelaisModelCatalog.Qwen4Id),
            (32 * gib, 16 * gib, "ok", "ok", "tight", RelaisModelCatalog.Qwen4Iq3Id),
            (64 * gib, 50 * gib, "ok", "ok", "ok", RelaisModelCatalog.Qwen4Id),
            (0L, 0L, "unknown", "unknown", "unknown", RelaisModelCatalog.DistilledId)
        })
        {
            var options = RelaisModelCatalog.List(pack, (total, available)).ToDictionary(option => option.Id);
            string Fit(string id) => options[id].Fit;
            if (options.Count != current.Length || Fit(RelaisModelCatalog.DistilledId) != mini || Fit(RelaisModelCatalog.MediumId) != medium || Fit(RelaisModelCatalog.Qwen4Id) != qwen4
                || options.Values.Count(option => option.Recommended) != (advised.Length > 0 ? 1 : 0)
                || (advised.Length > 0 && !options[advised].Recommended)
                || RelaisModelCatalog.RecommendedId((total, available)) != advised
                || options.Values.Any(option => option.Trial != current.Skip(5).Contains(option.Id) || option.Trial && option.Recommended)
                || options.Values.Any(option => option.MemoryBytes != RelaisModelCatalog.MemoryNeed(option.Id)
                    || option.MemoryShort != (total > 0 && available < option.MemoryBytes + gib)))
                throw new Exception($"Conseil de modèle incorrect pour {total / (double)gib:0.#} Gio dont {available / (double)gib:0.#} libres.");
        }
        // The 9B in service on a 16 GB workstation: without counting its own memory, the page would advise the 4B in its place.
        var serving = (Total: 156 * gib / 10, Available: 25 * gib / 10);
        if (RelaisModelCatalog.RecommendedId(serving) != RelaisModelCatalog.DistilledId || RelaisModelCatalog.RecommendedId(RelaisModelCatalog.Without(serving, RelaisModelCatalog.MediumId)) != RelaisModelCatalog.MediumId
            || RelaisModelCatalog.Without((16 * gib, 12 * gib), RelaisModelCatalog.MediumId).Available != 16 * gib)
            throw new Exception("Le modèle chargé compte contre lui-même dans le conseil.");
        var laptop = RelaisModelCatalog.List(pack, (156 * gib / 10, 101 * gib / 10)).ToDictionary(option => option.Id);
        var busy = RelaisModelCatalog.List(pack, (156 * gib / 10, 6 * gib)).ToDictionary(option => option.Id);
        if (!laptop[RelaisModelCatalog.MediumId].FitNote.StartsWith("Possible sur ce poste.", StringComparison.Ordinal)
            || laptop[RelaisModelCatalog.DistilledId].FitNote != "Adapté à la mémoire de ce poste."
            || !laptop[RelaisModelCatalog.Qwen4Id].MemoryEstimated || laptop[RelaisModelCatalog.Qwen4Id].Recommended
            || !busy[RelaisModelCatalog.MediumId].FitNote.StartsWith("8,2 Gio nécessaires, 6 Gio libres en ce moment.", StringComparison.Ordinal)
            || RelaisModelCatalog.List(pack, (0, 0)).Any(option => option.FitNote.Length > 0))
            throw new Exception("Explication du conseil de modèle incorrecte.");
        if (RelaisModelCatalog.MemoryNeed(RelaisModelCatalog.MediumId) != 82 * gib / 10
            || RelaisModelCatalog.MemoryNeed(RelaisModelCatalog.Qwen4Id) != 165 * gib / 10
            || RelaisModelCatalog.List(pack).Any(option => !option.MemoryEstimated))
            throw new Exception("Les besoins des modèles courants doivent rester des estimations, dont 8,2 Gio pour le moyen et 16,5 Gio pour le gros.");

        // Exact pinned records protect both current downloads and the compatibility inventory against accidental substitutions.
        foreach (var (id, url, size, sha, style) in new[]
        {
            (RelaisModelCatalog.BonsaiId, "prism-ml/Ternary-Bonsai-2.5-27B-GGUF/resolve/28a7093cc25bc151cc2b284c5570f12ce343fdcf/Ternary-Bonsai-2.5-27B-Q2_0.gguf", 7673194848L,
                "84496171ca79d4d33fb45612a2afd8303ec494baf916281023b7dc9cb3b3b9fa", RelaisPromptStyle.Direct),
            (RelaisModelCatalog.PortableId, "unsloth/Qwen3.5-4B-GGUF/resolve/e87f176479d0855a907a41277aca2f8ee7a09523/Qwen3.5-4B-Q4_K_M.gguf", 2740937888L,
                "00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4", RelaisPromptStyle.Thinking),
            (RelaisModelCatalog.DistilledId, "empero-ai/Qwen3.8-4B-Distill-GGUF/resolve/391fc7d103e3942a408def3e4f51c2f85d464417/Qwen3.8-4B-Q4_K_M.gguf", 2783446304L,
                "dec96e8cf2e11b613bb46513dec485377f9ca5a351e71712ee0e244f287c6790", RelaisPromptStyle.Direct),
            (RelaisModelCatalog.MediumId, "empero-ai/Qwen3.8-9B-Distill-GGUF/resolve/760121cd70bb4c36b2b5ec58eb765e0df5987efe/Qwen3.8-9B-Q4_K_M.gguf", 5780090176L,
                "df13d66021cef676f82be74053220fd75af6bf2a6a7fb77f5222ab9e50744a7a", RelaisPromptStyle.Thinking),
            (RelaisModelCatalog.Qwen4Iq2Id, "OpenferenceLabs/Qwen4-35B-A3B-GGUF/resolve/e197df45894e3c6a0f6bdb76647ea2afbbec8f44/Qwen4-35B-A3B-IQ2_XXS.gguf", 21205237280L,
                "9871adc6c7e4ba73565687a7d2b5f1ee14315de34ba6884370459821c5a20c6b", RelaisPromptStyle.Qwen4),
            (RelaisModelCatalog.Qwen4Iq3Id, "OpenferenceLabs/Qwen4-35B-A3B-GGUF/resolve/e197df45894e3c6a0f6bdb76647ea2afbbec8f44/Qwen4-35B-A3B-IQ3_XXS.gguf", 25363502368L,
                "5cb53ffd955a3abcc7184ce0c0572aee7cd809678f20e67f34c143075c58f92d", RelaisPromptStyle.Qwen4),
            (RelaisModelCatalog.Qwen4Id, "ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF/resolve/5ad37d0645bfce69cab202c1077fad1243e25bed/Qwen4-35B-A3B-GSQ-RCO-IQ3_XXS-00001-of-00002.gguf", 15537914144L,
                "6c9edd5ee7913f23bb57160408b0f9c7acf9d92354b84dcaba7bdbc0a0e5b033", RelaisPromptStyle.Qwen4),
            (RelaisModelCatalog.Qwen4Iq3SId, "ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF/resolve/5b8788d17dd22efd7ba0b78c05ac2d02ce35a121/Qwen4-35B-A3B-GSQ-RCO-IQ3_S-00001-of-00002.gguf", 16613949728L,
                "4177fa7433d4f4d98a079d2520ae85316151ed883b2a2f2fd1ab05d18c2d73c6", RelaisPromptStyle.Qwen4),
            (RelaisModelCatalog.Qwen4Iq2SId, "ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF/resolve/5b8788d17dd22efd7ba0b78c05ac2d02ce35a121/Qwen4-35B-A3B-GSQ-RCO-IQ2_S-00001-of-00002.gguf", 13386391840L,
                "d7d93422aa6c6dc9b98aec2e641f4d623c01345e51a7252056694c794e09af11", RelaisPromptStyle.Qwen4),
            (RelaisModelCatalog.Qwen4UdIq2MId, "unsloth/Qwen4-35B-A3B-GGUF/resolve/3260a77d6f04ad2a5b227b1915b6a1d148140fad/UD-IQ2_M/Qwen4-35B-A3B-UD-IQ2_M-00001-of-00002.gguf", 15092736096L,
                "8d1e8959bfc6d8311ddb67caf71b3334fccff0d74550abccf89b92babd1327cd", RelaisPromptStyle.Qwen4),
            (RelaisModelCatalog.Granite8Id, "ibm-granite/granite-4.2-8b-GGUF/resolve/40810e10af3567962da08f06a982d795f4238bd5/granite-4.2-8b-Q4_K_M.gguf", 5347917952L,
                "16a9369d0805f80b7377d25d87f937a90c05dc04ad79173a52001e42c9aab311", RelaisPromptStyle.Granite),
            (RelaisModelCatalog.GraniteMicroId, "ibm-granite/granite-4.0-micro-GGUF/resolve/a78efa9f873d675d25dc100e8d99ce14a78b7439/granite-4.0-micro-Q4_K_M.gguf", 2099502528L,
                "97c417dcc0534b0737c74016fb2af083cb17c3b51eaac621192d23961b7024eb", RelaisPromptStyle.Gguf),
            (RelaisModelCatalog.Gemma26Id, "google/gemma-4-26B-A4B-it-qat-q4_0-gguf/resolve/d1c082be9cf3c8a514acf63b8761f4b41935842e/gemma-4-26B_q4_0-it.gguf", 14439363584L,
                "3eca3b8f6d7baf218a7dd6bba5fb59a56ee25fe2d567b6f5f589b4f697eca51d", RelaisPromptStyle.GemmaLarge),
            (RelaisModelCatalog.Gemma12Id, "google/gemma-4-12B-it-qat-q4_0-gguf/resolve/29d097773436b69ff9feafd636ab4cf873786537/gemma-4-12b-it-qat-q4_0.gguf", 6975879296L,
                "93567e57a8fe10b23569b9d9ec38cd005deedf71e29477c421a4b83f418a538b", RelaisPromptStyle.GemmaLarge),
            (RelaisModelCatalog.Gemma4Id, "google/gemma-4-E4B-it-qat-q4_0-gguf/resolve/4b4a2c1d584be7264f87aac328a1bc739ce81b6c/gemma-4-E4B_q4_0-it.gguf", 5154941280L,
                "676c35070db6dbe52f93e9c864ee0fba4eddea94b9c875d9cb10daff453fbaee", RelaisPromptStyle.Gemma),
            (RelaisModelCatalog.MeaningId, "gpustack/bge-m3-GGUF/resolve/2d48f1737679ad900d5c26c5aad5410e9c70fdca/bge-m3-Q4_K_M.gguf", 437778496L,
                "6d39681b26c61279ac1f82db35a04a05009e94c415b51c858ff571489a82fc06", RelaisPromptStyle.Gguf),
            (RelaisModelCatalog.RankingId, "gpustack/bge-reranker-v2-m3-GGUF/resolve/3093af03b1a635e67b084b1d8c03c5f5e020fd05/bge-reranker-v2-m3-Q8_0.gguf", 635676416L,
                "a43c7c9b11a4c1517e5bf95151960e1621d1b72f7a493364b01e386cf1aaa1d3", RelaisPromptStyle.Gguf)
        })
        {
            var pinned = RelaisModelCatalog.Get(id);
            if (pinned.DownloadUrl != "https://huggingface.co/" + url || pinned.Bytes != size || pinned.Sha256 != sha || pinned.Style != style)
                throw new Exception("Le fichier du catalogue n’est pas celui qui a été épinglé : " + id + ".");
        }
        if (!RelaisModelCatalog.Get(RelaisModelCatalog.DistilledId).Description.StartsWith("Français plus fluide, mais il invente plus souvent un détail quand la question est précise.", StringComparison.Ordinal))
            throw new Exception("Le modèle distillé ne dit pas son défaut.");
        var qwen4Model = RelaisModelCatalog.Get(RelaisModelCatalog.Qwen4Id);
        if (qwen4Model.MetadataOnly || qwen4Model.Files.Count != 2 || qwen4Model.DownloadBytes != 37298401760L
            || qwen4Model.FileName != "qwen4-35b-a3b-gsq-rco-iq3_xxs-00001-of-00002.gguf")
            throw new Exception("Qwen4 GSQ-RCO doit être un seul modèle de deux fichiers dont le premier contient les tenseurs.");
        var ngram = qwen4Model.AdditionalFiles.Single();
        if (ngram.Id != RelaisModelCatalog.Qwen4Id || ngram.Repository != qwen4Model.Repository || ngram.Revision != qwen4Model.Revision
            || ngram.RemoteFile != "ngram/Qwen4-35B-A3B-ngram-Q8_0.gguf"
            || ngram.DownloadUrl != "https://huggingface.co/ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF/resolve/5ad37d0645bfce69cab202c1077fad1243e25bed/ngram/Qwen4-35B-A3B-ngram-Q8_0.gguf"
            || ngram.FileName != "qwen4-35b-a3b-gsq-rco-iq3_xxs-00002-of-00002.gguf" || ngram.Bytes != 21760487616L
            || ngram.Sha256 != "537fac733dd303202d4d13e517fd27eb0726b4e6452a45ae6540fa5db067ba0e")
            throw new Exception("La table n-gram de Qwen4 doit conserver son chemin distant et être renommée comme seconde partie à côté du modèle.");
        // Each two-file model on trial brings the table that its publisher made for it, under the name that its first file asks for.
        foreach (var (id, table) in new[] { (RelaisModelCatalog.Qwen4Iq3SId, 21760487616L), (RelaisModelCatalog.Qwen4Iq2SId, 21760487616L), (RelaisModelCatalog.Qwen4UdIq2MId, 11520258240L) })
        {
            var split = RelaisModelCatalog.Get(id);
            var second = split.AdditionalFiles.Single();
            if (second.Bytes != table || second.Repository != split.Repository || second.Revision != split.Revision
                || second.FileName != split.FileName.Replace("-00001-of-", "-00002-of-", StringComparison.Ordinal))
                throw new Exception("La table du modèle à l’essai n’est pas la sienne : " + id + ".");
        }
        var installedIds = current.Concat([RelaisModelCatalog.MeaningId, RelaisModelCatalog.RankingId]).ToArray();
        if (installedIds.Distinct(StringComparer.Ordinal).Count() != installedIds.Length
            || RelaisModelCatalog.Ranking.FileName != "bge-reranker-v2-m3-q8_0.gguf"
            || RelaisModelCatalog.Ranking.Source != "BAAI/bge-reranker-v2-m3")
            throw new Exception("Les composants doivent conserver des identifiants distincts et le fichier publié du reclasseur.");
        foreach (var file in installedIds.SelectMany(id => RelaisModelCatalog.Get(id).Files))
        {
            if (file.Bytes <= 0 || file.Sha256.Length != 64 || file.Sha256.Any(c => !Uri.IsHexDigit(c))
                || file.Revision.Length != 40 || file.Revision.Any(c => !Uri.IsHexDigit(c))
                || Path.GetFileName(file.FileName) != file.FileName || !file.FileName.EndsWith(".gguf", StringComparison.Ordinal))
                throw new Exception("Taille, empreinte, révision ou nom local incorrect dans le catalogue : " + file.FileName + ".");
        }
        var fileNames = installedIds.SelectMany(id => RelaisModelCatalog.Get(id).Files).Select(file => file.FileName).ToArray();
        if (fileNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() != fileNames.Length)
            throw new Exception("Deux fichiers du catalogue ne doivent pas partager le même nom local.");
        foreach (var option in RelaisModelCatalog.List(pack, (316 * gib / 10, 30 * gib)))
        {
            bool slow = RelaisModelCatalog.Language(option.Id).Style is RelaisPromptStyle.Qwen4 or RelaisPromptStyle.GemmaLarge or RelaisPromptStyle.Granite;
            var generation = option.Id switch
            {
                RelaisModelCatalog.Granite8Id or RelaisModelCatalog.GraniteMicroId => "Granite 4",
                RelaisModelCatalog.Gemma26Id or RelaisModelCatalog.Gemma12Id or RelaisModelCatalog.Gemma4Id => "Gemma 4",
                _ when RelaisModelCatalog.Language(option.Id).Style == RelaisPromptStyle.Qwen4 => "Qwen 4",
                RelaisModelCatalog.DistilledId or RelaisModelCatalog.MediumId => "Distillé de Qwen 3.8",
                _ => throw new Exception("Modèle inattendu dans la liste proposée.")
            };
            if (option.Slow != slow || RelaisModelCatalog.Get(option.Id).GenerationLimit != TimeSpan.FromMinutes(slow ? 12 : 4)
                || option.Generation != generation || !option.MemoryEstimated || option.Recommended != (option.Id == RelaisModelCatalog.Qwen4Id))
                throw new Exception("Génération, lenteur ou délai par génération incorrect pour " + option.Id + ".");
        }
        return Task.CompletedTask;
    }

    internal static async Task DownloadFeedbackAsync(string root)
    {
        var scope = Path.Combine(root, "GLPI-Pilot-Simulation-download");
        using var sandbox = AppPaths.EnterSimulation(scope);
        var pack = Path.Combine(root, "pack-download");
        var directory = Path.Combine(scope, "Relais", "models");
        Directory.CreateDirectory(directory);
        Directory.CreateDirectory(Path.Combine(pack, "bin"));
        File.WriteAllBytes(RelaisModelCatalog.ExecutablePath(pack), []);
        byte[] bytes = new byte[9 * 1024 * 1024];
        new Random(5).NextBytes(bytes);
        var file = RelaisModelCatalog.Get(RelaisModelCatalog.FastId) with
        {
            FileName = "progress.gguf", Bytes = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes))
        };
        var reports = new List<long>();
        using var client = new HttpClient(new Reply(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        await RelaisModelCatalog.InstallFileAsync(pack, file, directory, client, default, new Reports(reports.Add));
        if (reports.Count < 3 || reports[0] != 0 || reports[^1] != bytes.Length || reports.Zip(reports.Skip(1)).Any(pair => pair.Second <= pair.First))
            throw new Exception("La progression doit croître de zéro jusqu’à la taille publiée : " + string.Join(",", reports));

        // Everything had arrived before an interruption: the retry reports the full size at once and downloads nothing.
        var complete = file with { FileName = "complete.gguf" };
        await File.WriteAllBytesAsync(Path.Combine(directory, complete.FileName + ".partial"), bytes);
        reports.Clear();
        using var offline = new HttpClient(new Reply(_ => throw new Exception("Un fichier déjà complet ne doit rien retélécharger.")));
        await RelaisModelCatalog.InstallFileAsync(pack, complete, directory, offline, default, new Reports(reports.Add));
        if (reports is not [var whole] || whole != bytes.Length || !File.Exists(Path.Combine(directory, complete.FileName)))
            throw new Exception("La reprise d’un fichier complet doit annoncer sa taille avant la vérification.");

        // A connection that stops sending keeps what arrived and reports a resumable failure.
        const int received = 65536;
        var stalled = file with { FileName = "stalled.gguf" };
        var target = Path.Combine(directory, stalled.FileName);
        var previous = RelaisModelCatalog.DownloadIdleTimeout;
        RelaisModelCatalog.DownloadIdleTimeout = TimeSpan.FromMilliseconds(300);
        try
        {
            using var silent = new HttpClient(new Reply(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StalledContent(bytes[..received], bytes.Length) }));
            try { await RelaisModelCatalog.InstallFileAsync(pack, stalled, directory, silent, default); throw new Exception("Connexion figée non détectée."); }
            catch (IOException error) when (error.Message.StartsWith("Le téléchargement ne reçoit plus de données.", StringComparison.Ordinal)) { }
            if (File.Exists(target) || new FileInfo(target + ".partial").Length != received) throw new Exception("La partie reçue doit rester reprenable.");
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            try { await RelaisModelCatalog.InstallFileAsync(pack, stalled with { FileName = "cancelled.gguf" }, directory, silent, stop.Token); throw new Exception("Annulation ignorée."); }
            catch (OperationCanceledException) { }
        }
        finally { RelaisModelCatalog.DownloadIdleTimeout = previous; }
    }

    private sealed class Reports(Action<long> add) : IProgress<long> { public void Report(long value) => add(value); }

    private sealed class StalledContent(byte[] head, long length) : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new StalledStream(head));
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new NotSupportedException();
        protected override bool TryComputeLength(out long value) { value = length; return true; }
    }

    private sealed class StalledStream(byte[] head) : Stream
    {
        private int _sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _sent; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_sent == head.Length) { await Task.Delay(Timeout.Infinite, ct); return 0; }
            int count = Math.Min(buffer.Length, head.Length - _sent);
            head.AsMemory(_sent, count).CopyTo(buffer);
            _sent += count;
            return count;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Reply(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); return Task.FromResult(respond(request)); }
    }

    [SupportedOSPlatform("windows")]
    private static async Task WindowsInputPipeAsync()
    {
        string name = "glpi-relais-test-" + Guid.NewGuid().ToString("N");
        using var pipe = RelaisLocalModel.CreateLocalInputPipe(name);
        using var account = WindowsIdentity.GetCurrent();
        var security = pipe.GetAccessControl();
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();
        if (!security.AreAccessRulesProtected || rules is not [var allow] || allow.AccessControlType != AccessControlType.Allow
            || !allow.IdentityReference.Equals(account.User))
            throw new Exception("Le canal privé doit autoriser uniquement le compte courant, y compris en session SSH.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = new NamedPipeClientStream(".",name,PipeDirection.In,PipeOptions.Asynchronous);
        await Task.WhenAll(pipe.WaitForConnectionAsync(timeout.Token), client.ConnectAsync(timeout.Token));
        byte[] sent = [0x47, 0x4C, 0x50, 0x49], received = new byte[sent.Length];
        await pipe.WriteAsync(sent,timeout.Token);
        await client.ReadExactlyAsync(received,timeout.Token);
        if (!sent.SequenceEqual(received)) throw new Exception("Échec du transport local du modèle.");
    }

    internal static async Task RealAsync(string pack, string id, string reasoning, string? publishedHost = null)
    {
        var model = new RelaisLocalModel(pack, id);
        if (!model.Installed) throw new InvalidOperationException("Modèle du test absent.");
        // The real engine must print the measure lines the test bench reads: every generation produced tokens.
        var measures = new List<RelaisGenerationMeasure>();
        using var measuring = RelaisLocalModel.Observe(measures.Add);
        static string Rate(int tokens, double ms) => ms > 0 ? FormattableString.Invariant($"{tokens * 1000 / ms:F1} tokens/s") : "-";
        RelaisGenerationMeasure[] Measured(string step, string path, int from)
        {
            var taken = measures.Skip(from).ToArray();
            foreach (var m in taken)
                Console.WriteLine(FormattableString.Invariant($"{id} · {reasoning} · {step} · {path} · chargement {m.LoadMs:F0} ms · repris du cache {m.ReusedTokens} tokens · prompt {m.PromptTokens} tokens en {m.PromptMs:F0} ms ({Rate(m.PromptTokens, m.PromptMs)}) · génération {m.GeneratedTokens} tokens en {m.GenerationMs:F0} ms ({Rate(m.GeneratedTokens, m.GenerationMs)}) · première sortie {m.FirstOutputMs:F0} ms · total {m.TotalMs:F0} ms"));
            if (taken.Length == 0 || taken.Any(m => m.GeneratedTokens <= 0 || m.PromptTokens <= 0 || m.TotalMs <= 0))
                throw new InvalidDataException("Le moteur n’a pas rendu ses lignes de mesure avec des tokens générés : " + step);
            return taken;
        }
        var input = JsonSerializer.Serialize(new { protocole = RelaisAgentProtocol.Tools, question = "Retrouve les tickets dont le titre contient Aster.", observations = Array.Empty<string>() });
        var sources = new[] {
            new RelaisAgentCitation("S1", "Scanner Terra", "La vitre a été nettoyée.", "11", ""),
            new RelaisAgentCitation("S2", "Imprimante Aster", "Le galet bleu a été remplacé.", "12", "")
        };
        var evidence = JsonSerializer.Serialize(new { question = "Quelle solution a rétabli l'impression sur Aster ?", protocole = "answer est ta réponse française. source est la clé S1 ou S2. quote est une phrase exacte copiée dans le texte de cette source.", sources });
        Task<string> Plan() => model.GeneratePlanAsync(input, RelaisAgentProtocol.PlanSchema, default, reasoning);
        Task<string> Answer() => model.GenerateSynthesisAsync(evidence, RelaisAgentProtocol.AnswerSchema, default, reasoning);
        static bool SameTokens(RelaisGenerationMeasure[] a, RelaisGenerationMeasure[] b) =>
            a.Length == b.Length && a.Zip(b).All(p => p.First.PromptTokens == p.Second.PromptTokens && p.First.GeneratedTokens == p.Second.GeneratedTokens);
        try
        {
            // The short process of before is the reference.
            RelaisLocalModel.UseResident(null);
            var watch = Stopwatch.StartNew();
            var plan = await Plan();
            RelaisAgentMove step;
            try { step = RelaisAgentProtocol.ParseMove(plan); }
            catch (InvalidDataException) { throw new InvalidDataException("Le plan synthétique ne respecte pas le protocole : " + plan); }
            if (step.Tool != "search" || !step.Text.Equals("Aster", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Le plan synthétique ne choisit pas la recherche Aster : " + plan);
            Console.WriteLine($"{id} · {reasoning} · plan JSON validé · {watch.Elapsed.TotalSeconds:F2}s");
            var shortPlan = Measured("plan", "processus court", 0);
            if (RelaisModelCatalog.Get(id).Slow)
            {
                await SlowAsync(model, id, reasoning, plan, shortPlan, Plan, Answer, sources, measures, Measured);
                return;
            }
            int from = measures.Count;
            watch.Restart();
            var answer = await Answer();
            var grounded = RelaisAgentProtocol.VerifiedAnswer(answer, sources);
            if (grounded is null || !grounded.Contains("[S2]", StringComparison.Ordinal))
                throw new InvalidDataException("La synthèse de la fixture n’a pas rendu la citation vérifiable : " + answer);
            Console.WriteLine($"{id} · {reasoning} · synthèse avec citation exacte validée · {watch.Elapsed.TotalSeconds:F2}s");
            var shortAnswer = Measured("synthèse", "processus court", from);

            // The resident engine: the same outputs and token counts, the model loaded by its first generation only, and the
            // plan asked again after the synthesis gives the same plan. Its error stream joins this log: the requests are synthetic.
            var diagnostics = Console.OpenStandardError();
            Task<RelaisLlamaWorker?> Resident(string root, CancellationToken ct) => RelaisLlamaWorker.ForPackAsync(root, diagnostics, ct);
            RelaisLocalModel.UseResident(Resident);
            int served = RelaisLocalModel.ResidentAnswers;
            from = measures.Count;
            var residentPlan = await Plan();
            var residentPlanMeasures = Measured("plan", "moteur résident", from);
            from = measures.Count;
            var residentAnswer = await Answer();
            var residentAnswerMeasures = Measured("synthèse", "moteur résident", from);
            from = measures.Count;
            var repeated = await Plan();
            var repeatedMeasures = Measured("plan répété", "moteur résident", from);
            RelaisGenerationMeasure[] resident = [.. residentPlanMeasures, .. residentAnswerMeasures, .. repeatedMeasures];
            if (RelaisLocalModel.ResidentAnswers - served != resident.Length)
                throw new InvalidDataException("Le moteur résident n’a pas rendu toutes les générations : " + (RelaisLocalModel.ResidentFailure ?? "demande déclinée ou poids refusés"));
            if (residentPlan != plan || residentAnswer != answer || repeated != plan)
                throw new InvalidDataException($"Le moteur résident ne rend pas les sorties du processus court : plan « {residentPlan} » / « {plan} », plan répété « {repeated} », synthèse « {residentAnswer} » / « {answer} »");
            if (resident[0].LoadMs <= 0 || resident.Skip(1).Any(m => m.LoadMs != 0))
                throw new InvalidDataException("Le moteur résident doit charger le modèle une seule fois.");
            if (!SameTokens(shortPlan, residentPlanMeasures) || !SameTokens(shortAnswer, residentAnswerMeasures) || !SameTokens(shortPlan, repeatedMeasures))
                throw new InvalidDataException("Le moteur résident ne lit ou ne génère pas les mêmes nombres de tokens que le processus court.");
            Console.WriteLine(FormattableString.Invariant($"{id} · {reasoning} · sorties et nombres de tokens identiques · processus court {shortPlan.Concat(shortAnswer).Sum(m => m.TotalMs):F0} ms · moteur résident {residentPlanMeasures.Concat(residentAnswerMeasures).Sum(m => m.TotalMs):F0} ms dont chargement {resident[0].LoadMs:F0} ms · plan répété sans rechargement {repeatedMeasures.Sum(m => m.TotalMs):F0} ms"));

            // A resident engine that stops in the middle of a request: the short process answers the same plan.
            RelaisLocalModel.UseResident(async (_, ct) => await RelaisLlamaWorker.StartAsync([RelaisLlamaChecks.FakeSwitch, "exits"], AppContext.BaseDirectory, ct));
            served = RelaisLocalModel.ResidentAnswers;
            from = measures.Count;
            var fallback = await Plan();
            Measured("plan après arrêt du moteur résident", "processus court", from);
            if (fallback != plan || RelaisLocalModel.ResidentAnswers != served)
                throw new InvalidDataException("Le repli sur le processus court doit rendre le même plan : " + fallback);
            Console.WriteLine($"{id} · {reasoning} · repli sur le processus court après l’arrêt du moteur résident : même plan");

            RelaisLocalModel.UseResident(null); // the checks below choose their own engine

            if (reasoning == "fast")
            {
                // The default reasoning of the agent adds a private draft stopped by </think>: the plan written from it and
                // the token counts of both generations must not depend on the path either.
                RelaisLocalModel.UseResident(null);
                from = measures.Count;
                var drafted = await model.GeneratePlanAsync(input, RelaisAgentProtocol.PlanSchema, default, "balanced");
                var shortDrafted = Measured("brouillon puis plan (balanced)", "processus court", from);
                RelaisLocalModel.UseResident(Resident);
                served = RelaisLocalModel.ResidentAnswers;
                from = measures.Count;
                var residentDrafted = await model.GeneratePlanAsync(input, RelaisAgentProtocol.PlanSchema, default, "balanced");
                var residentDrafts = Measured("brouillon puis plan (balanced)", "moteur résident", from);
                if (RelaisLocalModel.ResidentAnswers - served != residentDrafts.Length)
                    throw new InvalidDataException("Avec brouillon, le moteur résident n’a pas rendu les deux générations : " + (RelaisLocalModel.ResidentFailure ?? "demande déclinée ou poids refusés"));
                if (residentDrafted != drafted || !SameTokens(shortDrafted, residentDrafts))
                    throw new InvalidDataException($"Avec brouillon, le moteur résident ne rend pas le plan du processus court : « {residentDrafted} » / « {drafted} »");
                Console.WriteLine($"{id} · balanced · brouillon (arrêt à </think> ou au budget) puis plan : sorties et nombres de tokens identiques");
                RelaisLocalModel.UseResident(null); // the checks below start their own engine: never two copies of the model
                await RelaisLlamaChecks.SameBytesAsync(pack, id, diagnostics);
                await CacheAsync(model, id, Resident, measures, Measured);
                RelaisLocalModel.UseResident(null); // the cancellation check starts its own engine
                await RelaisLlamaChecks.CancelAsync(pack, id, diagnostics);
                if (publishedHost is not null)
                {
                    // The application as the pack publishes it, a single-file executable, hosts the engine of one generation.
                    var request = RelaisLlamaChecks.AppRequests[0];
                    RelaisLocalModel.UseResident(null);
                    from = measures.Count;
                    var expected = await RelaisLlamaChecks.AskAsync(model, request, "fast");
                    Measured(request.Label, "processus court", from);
                    RelaisLocalModel.UseResident((root, ct) => RelaisLlamaWorker.ForPackAsync(root, diagnostics, ct, publishedHost));
                    served = RelaisLocalModel.ResidentAnswers;
                    from = measures.Count;
                    var hosted = await RelaisLlamaChecks.AskAsync(model, request, "fast");
                    Measured(request.Label, "moteur résident lancé par l’exécutable publié", from);
                    if (RelaisLocalModel.ResidentAnswers != served + 1)
                        throw new InvalidDataException("L’exécutable publié n’a pas servi le moteur résident : " + (RelaisLocalModel.ResidentFailure ?? "demande déclinée ou poids refusés"));
                    if (hosted != expected)
                        throw new InvalidDataException($"L’exécutable publié ne rend pas la sortie du processus court : « {hosted} » / « {expected} »");
                    Console.WriteLine($"{id} · exécutable publié en fichier unique {Path.GetFileName(publishedHost)} : moteur résident démarré, llama.dll chargé, sortie identique au processus court");
                }
            }
        }
        finally { RelaisLocalModel.UseResident(RelaisLlamaWorker.ForPackAsync); }
    }

    // A slow model takes minutes per answer on this processor: after the plan of the short process, the resident engine reads the
    // same plan and writes the quoted synthesis. The rates and the peak memory of the engine go to this log.
    private static async Task SlowAsync(RelaisLocalModel model, string id, string reasoning, string plan, RelaisGenerationMeasure[] shortPlan,
        Func<Task<string>> askPlan, Func<Task<string>> askAnswer, RelaisAgentCitation[] sources, List<RelaisGenerationMeasure> measures,
        Func<string, string, int, RelaisGenerationMeasure[]> measured)
    {
        var diagnostics = Console.OpenStandardError();
        RelaisLocalModel.UseResident((root, ct) => RelaisLlamaWorker.ForPackAsync(root, diagnostics, ct));
        int served = RelaisLocalModel.ResidentAnswers, first = measures.Count;
        var watch = Stopwatch.StartNew();
        var residentPlan = await askPlan();
        var residentPlanMeasures = measured("plan", "moteur résident", first);
        if (residentPlan != plan || residentPlanMeasures.Length != shortPlan.Length
            || residentPlanMeasures.Zip(shortPlan).Any(p => p.First.PromptTokens != p.Second.PromptTokens || p.First.GeneratedTokens != p.Second.GeneratedTokens))
            throw new InvalidDataException($"Le moteur résident ne rend pas le plan du processus court : « {residentPlan} » / « {plan} »");
        Console.WriteLine($"{id} · {reasoning} · moteur résident : même plan et mêmes nombres de tokens que le processus court · {watch.Elapsed.TotalSeconds:F2}s");
        int from = measures.Count;
        watch.Restart();
        var answer = await askAnswer();
        var grounded = RelaisAgentProtocol.VerifiedAnswer(answer, sources);
        if (grounded is null || !grounded.Contains("[S2]", StringComparison.Ordinal))
            throw new InvalidDataException("La synthèse de la fixture n’a pas rendu la citation vérifiable : " + answer);
        Console.WriteLine($"{id} · {reasoning} · synthèse avec citation exacte validée (moteur résident) · {watch.Elapsed.TotalSeconds:F2}s");
        measured("synthèse", "moteur résident", from);
        var resident = measures.Skip(first).ToArray();
        if (RelaisLocalModel.ResidentAnswers - served != resident.Length || resident.Any(m => !m.Resident))
            throw new InvalidDataException("Le moteur résident n’a pas rendu toutes les générations : " + (RelaisLocalModel.ResidentFailure ?? "demande déclinée ou poids refusés"));
        long peak = RelaisLocalModel.ResidentPeakMemory;
        var all = measures.ToArray();
        static double PerSecond(int tokens, double ms) => ms > 0 ? tokens * 1000 / ms : 0;
        Console.WriteLine(FormattableString.Invariant($"{id} · débits sur ce poste ({Environment.ProcessorCount} processeurs logiques, {RelaisEngineTuning.Current}) : lecture {PerSecond(all.Sum(m => m.PromptTokens), all.Sum(m => m.PromptMs)):F1} tokens/s, génération {PerSecond(all.Sum(m => m.GeneratedTokens), all.Sum(m => m.GenerationMs)):F1} tokens/s, {all.Length} générations en {all.Sum(m => m.TotalMs) / 60000:F1} min · mémoire de pointe du moteur résident {(peak > 0 ? (peak / (double)(1L << 30)).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " Gio" : "non mesurée")} pour {RelaisModelCatalog.MemoryNeed(id) / (double)(1L << 30):F1} Gio au catalogue"));
    }

    // The prefix cache on requests written as the application writes them, instructions first and declared stable: the same
    // outputs and token totals as the short process, the head of the plan kept across a synthesis, a second request that reads
    // only its variable part, and snapshots that never depend on that part.
    private static async Task CacheAsync(RelaisLocalModel model, string id, Func<string, CancellationToken, Task<RelaisLlamaWorker?>> resident, List<RelaisGenerationMeasure> measures,
        Func<string, string, int, RelaisGenerationMeasure[]> measured)
    {
        var requests = RelaisLlamaChecks.AppRequests;
        RelaisLocalModel.UseResident(null);
        var reference = new Dictionary<string, (string Output, RelaisGenerationMeasure Measure)>();
        foreach (var request in requests.DistinctBy(r => r.Input))
        {
            int at = measures.Count;
            var output = await RelaisLlamaChecks.AskAsync(model, request, "fast");
            reference[request.Input] = (output, measured(request.Label, "processus court", at).Single());
        }
        RelaisLocalModel.UseResident(resident);
        var replies = new List<(string Output, RelaisGenerationMeasure Measure, RelaisLlamaReply Reply)>();
        foreach (var request in requests)
        {
            int at = measures.Count, served = RelaisLocalModel.ResidentAnswers;
            var output = await RelaisLlamaChecks.AskAsync(model, request, "fast");
            var measure = measured(request.Label, "moteur résident avec cache", at).Single();
            if (RelaisLocalModel.ResidentAnswers != served + 1 || RelaisLocalModel.LastResident is not { } reply)
                throw new InvalidDataException("Le moteur résident n’a pas rendu " + request.Label + " : " + (RelaisLocalModel.ResidentFailure ?? "demande déclinée ou poids refusés"));
            var expected = reference[request.Input];
            // Expected identical: the resumed prompt meets the micro-batches of llama-completion. A difference is reported with both outputs.
            if (output != expected.Output)
                throw new InvalidDataException($"{request.Label} : sorties différentes, processus court « {expected.Output} », moteur résident avec cache « {output} »");
            if (measure.ReusedTokens + measure.PromptTokens != expected.Measure.PromptTokens || measure.GeneratedTokens != expected.Measure.GeneratedTokens)
                throw new InvalidDataException(FormattableString.Invariant($"{request.Label} : {measure.ReusedTokens} tokens repris + {measure.PromptTokens} lus, {measure.GeneratedTokens} générés ; processus court {expected.Measure.PromptTokens} lus, {expected.Measure.GeneratedTokens} générés"));
            if (reply.Leftover != 0) throw new InvalidDataException($"{request.Label} : {reply.Leftover} tokens de la demande précédente restaient dans la séquence de travail.");
            replies.Add((output, measure, reply));
        }
        // plan A, plan B, synthèse A, plan A, synthèse B: the first request of each head fills the cache, the others read from it.
        int[] reused = [.. replies.Select(r => r.Reply.ReusedTokens)];
        long[] hashes = [.. replies.Select(r => r.Reply.SnapshotHash)];
        if (reused[0] != 0 || reused[2] != 0 || reused[1] <= 0 || reused[3] != reused[1] || reused[4] <= 0)
            throw new InvalidDataException("Tokens repris du cache inattendus : " + string.Join(", ", reused));
        if (hashes[1] != hashes[0] || hashes[3] != hashes[0] || hashes[4] != hashes[2] || hashes[2] == hashes[0] || replies.Any(r => r.Reply.SnapshotBytes <= 0))
            throw new InvalidDataException("Un instantané a changé d’une demande à l’autre pour la même tête constante.");

        // Determinism: B after A gives what B alone gives on a fresh engine. Its snapshot, made from B, is the one made from A:
        // the question never entered it.
        RelaisLocalModel.UseResident(resident);
        int first = measures.Count;
        var alone = await RelaisLlamaChecks.AskAsync(model, requests[1], "fast");
        measured(requests[1].Label + " seul", "moteur résident neuf", first);
        var fresh = RelaisLocalModel.LastResident!;
        if (alone != replies[1].Output)
            throw new InvalidDataException($"Le cache change la sortie : {requests[1].Label} après {requests[0].Label} « {replies[1].Output} », seul sur un moteur neuf « {alone} »");
        if (fresh.ReusedTokens != 0 || fresh.SnapshotHash != replies[0].Reply.SnapshotHash || fresh.SnapshotBytes != replies[0].Reply.SnapshotBytes)
            throw new InvalidDataException("Un texte variable est entré dans un instantané : l’instantané fait depuis une autre question diffère.");
        double Ms(int i) => replies[i].Measure.TotalMs;
        double ShortMs(int i) => reference[requests[i].Input].Measure.TotalMs;
        Console.WriteLine(FormattableString.Invariant($"{id} · cache · instantané du plan {replies[0].Reply.SnapshotBytes} octets pour {reused[1]} tokens repris, instantané de la synthèse {replies[2].Reply.SnapshotBytes} octets pour {reused[4]} tokens · copie {replies[0].Reply.CacheMs:F0} ms, relecture {replies[1].Reply.CacheMs:F0} ms"));
        Console.WriteLine(FormattableString.Invariant($"{id} · cache · plan B : {reused[1]} tokens repris, {replies[1].Measure.PromptTokens} lus, total {Ms(1):F0} ms (processus court {ShortMs(1):F0} ms) · plan A après la synthèse : {reused[3]} repris, total {Ms(3):F0} ms · synthèse B : {reused[4]} repris, {replies[4].Measure.PromptTokens} lus, total {Ms(4):F0} ms (processus court {ShortMs(4):F0} ms)"));
        Console.WriteLine($"{id} · cache · sorties et totaux de tokens identiques au processus court, séquence de travail vide après chaque demande, B après A identique à B seul sur un moteur neuf, instantanés identiques quelle que soit la question");

        // balanced: a private draft then the plan written from it, each with its own head; the second pass reads both from the
        // cache. A model without private reasoning writes the plan alone.
        var plan = requests[0];
        RelaisLocalModel.UseResident(null);
        first = measures.Count;
        var drafted = await RelaisLlamaChecks.AskAsync(model, plan, "balanced");
        var shortDrafts = measured(plan.Label + " (balanced)", "processus court", first);
        RelaisLocalModel.UseResident(resident);
        for (int pass = 1; pass <= 2; pass++)
        {
            int at = measures.Count, served = RelaisLocalModel.ResidentAnswers;
            var output = await RelaisLlamaChecks.AskAsync(model, plan, "balanced");
            var taken = measured(plan.Label + $" (balanced, passage {pass})", "moteur résident avec cache", at);
            if (RelaisLocalModel.ResidentAnswers != served + shortDrafts.Length || output != drafted)
                throw new InvalidDataException($"balanced, passage {pass} : « {output} » / processus court « {drafted} » · " + (RelaisLocalModel.ResidentFailure ?? ""));
            if (taken.Length != shortDrafts.Length || taken.Zip(shortDrafts).Any(p => p.First.ReusedTokens + p.First.PromptTokens != p.Second.PromptTokens || p.First.GeneratedTokens != p.Second.GeneratedTokens)
                || taken.Any(m => pass == 1 ? m.ReusedTokens != 0 : m.ReusedTokens <= 0))
                throw new InvalidDataException($"balanced, passage {pass} : tokens repris {string.Join(", ", taken.Select(m => m.ReusedTokens))}");
            if (pass == 2)
                Console.WriteLine(FormattableString.Invariant($"{id} · cache · balanced : {string.Join(", ", taken.Select(m => $"{m.ReusedTokens} repris + {m.PromptTokens} lus"))} · total {taken.Sum(m => m.TotalMs):F0} ms (processus court {shortDrafts.Sum(m => m.TotalMs):F0} ms) · même plan"));
        }
    }
}
