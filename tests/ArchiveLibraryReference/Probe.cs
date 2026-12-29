using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GlpiPilot.Core;

// No profile or database. Inspect a fixture written with the published 6.3.1 format.
var doc = TicketLibraryRules.Deserialize(File.ReadAllText("rust/portal/tests/ticket.json"));
if (args.Length == 2 && args[0] == "--inspect-rust") {
    var p = LibraryBootstrapFormat.Inspect(args[1],doc.Installation);
    if(p.Manifest.Records != 1 || p.Complete != 1 || p.Confirmed != 1) throw new InvalidDataException("unexpected counters");
    using var zip=ZipFile.OpenRead(args[1]);
    var row=LibraryBootstrapFormat.Documents(zip,p.Manifest,default).Single();
    if(row.Key!=doc.Key || row.ContentHash!=doc.ContentHash || row.Pending || row.LocalRevision!=0 || row.CentralRevision!=0)
       throw new InvalidDataException("unexpected record");
    Console.WriteLine("C# 6.3.1 read Rust archive OK "+p.ArchiveSha256);
    return;
}
var portable = LibraryBootstrapFormat.Portable(doc);
var payload = Encoding.UTF8.GetBytes(TicketLibraryRules.Serialize(portable) + "\n");
var date = DateTimeOffset.Parse("2025-02-01T10:00:00+00:00");
var manifest = new LibraryBootstrapManifest {Installation = doc.Installation, ExportedAt = date,
    Records=1, PayloadBytes=payload.Length, PayloadSha256=Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant()};
using var buf = new MemoryStream();
using (var zip = new ZipArchive(buf, ZipArchiveMode.Create, true, Encoding.UTF8)) {
    void Add(string name, byte[] contents) {
        var entry=zip.CreateEntry(name, CompressionLevel.Optimal); entry.LastWriteTime=date;
        using var output=entry.Open(); output.Write(contents);
    }
    Add("tickets.jsonl", payload);
    Add("manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
}
var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")+".glpilibrary.zip");
try {
    using(var file = new FileStream(path,FileMode.CreateNew,FileAccess.Write)) file.Write(buf.ToArray());
    var preview=LibraryBootstrapFormat.Inspect(path,doc.Installation);
    File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new{archive=buf.ToArray(),preview},new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
} finally {File.Delete(path);}
