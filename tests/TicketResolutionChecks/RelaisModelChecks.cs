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
        if (options.Count != 4 || options.Any(row => row.Installed || !row.EngineInstalled)
            || RelaisModelCatalog.SelectedId(pack) != RelaisModelCatalog.DefaultId) throw new Exception("État du catalogue vide incorrect.");
        byte[] bytes = Encoding.UTF8.GetBytes("poids de démonstration");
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
        await File.WriteAllBytesAsync(target, [1]);
        try { await RelaisModelCatalog.InstallFileAsync(pack, file, directory, client, default); throw new Exception("Fichier préexistant remplacé."); }
        catch (InvalidDataException) { if ((await File.ReadAllBytesAsync(target)).Length != 1) throw; }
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
        WriteZip(("wad/relais/models/import.gguf", bytes), ("wad/relais/bin/extra.exe", new byte[] { 1 }));
        var id = await RelaisModelCatalog.ImportArchiveAsync(pack, zip, directory, [imported], default);
        if (id != file.Id || !File.Exists(zip) || !(await File.ReadAllBytesAsync(Path.Combine(directory, "import.gguf"))).SequenceEqual(bytes)
            || File.Exists(Path.Combine(directory, "extra.exe"))) throw new Exception("Le pack n’a pas été importé correctement.");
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

    internal static async Task RealAsync(string pack, string id, string reasoning)
    {
        var model = new RelaisLocalModel(pack, id);
        if (!model.Installed) throw new InvalidOperationException("Modèle du test absent.");
        var watch = Stopwatch.StartNew();
        var input = new { protocole = RelaisAgentProtocol.Tools, question = "Retrouve les tickets dont le titre contient Aster.", observations = Array.Empty<string>() };
        var plan = await model.GeneratePlanAsync(JsonSerializer.Serialize(input), RelaisAgentProtocol.PlanSchema, default, reasoning);
        RelaisAgentMove step;
        try { step = RelaisAgentProtocol.ParseMove(plan); }
        catch (InvalidDataException) { throw new InvalidDataException("Le plan synthétique ne respecte pas le protocole : " + plan); }
        if (step.Tool != "search" || !step.Text.Equals("Aster", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Le plan synthétique ne choisit pas la recherche Aster : " + plan);
        Console.WriteLine($"{id} · {reasoning} · plan JSON validé · {watch.Elapsed.TotalSeconds:F2}s");
        watch.Restart();
        var sources = new[] {
            new RelaisAgentCitation("S1", "Scanner Terra", "La vitre a été nettoyée.", "11", ""),
            new RelaisAgentCitation("S2", "Imprimante Aster", "Le galet bleu a été remplacé.", "12", "")
        };
        var evidence = new { question = "Quelle solution a rétabli l'impression sur Aster ?", protocole = "answer est ta réponse française. source est la clé S1 ou S2. quote est une phrase exacte copiée dans le texte de cette source.", sources };
        var answer = await model.GenerateSynthesisAsync(JsonSerializer.Serialize(evidence), RelaisAgentProtocol.AnswerSchema, default, reasoning);
        var grounded = RelaisAgentProtocol.VerifiedAnswer(answer, sources);
        if (grounded is null || !grounded.Contains("[S2]", StringComparison.Ordinal))
            throw new InvalidDataException("La synthèse de la fixture n’a pas rendu la citation vérifiable : " + answer);
        Console.WriteLine($"{id} · {reasoning} · synthèse avec citation exacte validée · {watch.Elapsed.TotalSeconds:F2}s");
    }
}
