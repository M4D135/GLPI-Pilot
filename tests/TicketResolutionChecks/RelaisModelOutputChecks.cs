using GlpiPilot.Core;
using System.Text;

// An oversized engine output must be reported as such, not as a missing JSON object.
internal static class RelaisModelOutputChecks
{
    internal static async Task RunAsync(string root)
    {
        using (var small = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes("{\"ok\":true}"))))
            Require(await RelaisLocalModel.DrainAsync(small, 65536) == "{\"ok\":true}", "A short output was not kept.");
        using (var large = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(new string('x', 70000)))))
            Require(await RelaisLocalModel.DrainAsync(large, 65536) is null, "An oversized output was not flagged.");
        if (OperatingSystem.IsWindows()) return; // The end-to-end engine below is a POSIX shell script.
        var pack = Path.Combine(root, "pack-overflow");
        Directory.CreateDirectory(Path.Combine(pack, "bin")); Directory.CreateDirectory(Path.Combine(pack, "models"));
        var engine = RelaisModelCatalog.ExecutablePath(pack);
        await File.WriteAllTextAsync(engine, "#!/bin/sh\ncat > /dev/null\nprintf '{\"source\":\"S1\",\"quote\":\"'\nhead -c 70000 /dev/zero | tr '\\000' x\nprintf '\",\"answer\":\"\"}'\n");
        File.SetUnixFileMode(engine, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var model = RelaisModelCatalog.Get(RelaisModelCatalog.DefaultId);
        // A sparse file of the catalogued size stands in for the weights; the fake engine never reads it.
        using (var weights = File.Create(Path.Combine(pack, "models", model.FileName))) weights.SetLength(model.Bytes);
        var local = new RelaisLocalModel(pack, model.Id);
        Require(local.Installed, "The fake engine and weights were not recognised.");
        try { await local.GenerateAsync("{}", default); }
        catch (IOException error) when (error.Message.Contains("65 536", StringComparison.Ordinal)) { return; }
        catch (IOException error) { throw new InvalidOperationException("Misleading diagnostic: " + error.Message); }
        throw new InvalidOperationException("An oversized engine output was accepted.");
    }

    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
