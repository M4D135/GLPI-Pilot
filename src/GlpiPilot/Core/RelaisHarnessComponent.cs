using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>The orchestrator bundled with the complete application, or installed separately in older packs. Both origins use the same
/// pinned executable. A deliberate disable remains effective after restarting or updating the application.</summary>
internal static class RelaisHarnessComponent
{
    internal const string Version = "2.4.2";
    /// <summary>OpenCode, MIT. The build that asks for no recent instruction of the processor. Without both figures the component stays
    /// unavailable.</summary>
    internal static readonly RelaisModelFile Published = new("opencode", "OpenCode " + Version, "anomalyco/opencode", "", "", "", "opencode-windows-x64-baseline.zip", 132_591_756,
        "f91dad3466d573dca1c359f1a9ba65801c4c4412a8ad619f2dc730db9f31c2db", "", "", RelaisPromptStyle.Direct)
    { Release = "https://github.com/anomalyco/opencode/releases/download/v" + Version + "/opencode-windows-x64-baseline.zip" };
    internal const string SourceUrl = "https://github.com/anomalyco/opencode/releases/tag/v" + Version;
    private const string Executable = "opencode.exe";
    /// <summary>The executable of that archive, 278 504 840 bytes, as the Windows diagnostic read it from the published archive (run
    /// 47330095809): a receipt written with another executable is none. The checks with a program of their own set it aside.</summary>
    internal static string ExecutableSha256 { get; set; } = "b4b4cbf6270d5bfaac54c08933a3a7c6068f9288bdc20cbe435f7621d7d0eda6";
    private const long MaximumExecutable = 400L * 1024 * 1024;

    /// <summary>What the archive held when it was verified: the published figures are those of the archive only.</summary>
    internal sealed record Receipt(string Version, string Archive, long Bytes, string Sha256);

    internal static string Root => Path.Combine(AppPaths.DataRoot, "Relais", "assistant");
    private static string Installed => Path.Combine(Root, "opencode-" + Version);
    internal static string BundledDirectory => Path.Combine(AppContext.BaseDirectory, "wad", "components", "opencode-" + Version);
    private static string ActiveDirectory => File.Exists(Path.Combine(Installed, Executable)) || File.Exists(Path.Combine(Installed, "recu.json"))
        ? Installed : Directory.Exists(BundledDirectory) ? BundledDirectory : Installed;
    internal static string ExecutablePath => Path.Combine(ActiveDirectory, Executable);
    private static string ReceiptPath => Path.Combine(ActiveDirectory, "recu.json");
    private static string EnabledPath => Path.Combine(Root, "actif");
    private static string DisabledPath => Path.Combine(Root, "desactive");
    /// <summary>The folder its processes run in, apart from its files.</summary>
    internal static string RunFolder => Path.Combine(Root, "marche");
    /// <summary>The component exists for this workstation, and the application knows what it must be.</summary>
    internal static bool Available => Pinned(Published) && (OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64 || AppPaths.SimulationRoot is not null);
    internal static bool Pinned(RelaisModelFile file) => file.Bytes > 0 && file.Sha256.Length == 64 && file.Sha256.All(Uri.IsHexDigit);

    /// <summary>It is there, as it was when it was verified. Its content is verified again before its first start of each session.</summary>
    internal static bool IsInstalled => Read() is { } receipt && new FileInfo(ExecutablePath) is { Exists: true } file && file.Length == receipt.Bytes;
    internal static bool Bundled => ActiveDirectory == BundledDirectory && IsInstalled;
    /// <summary>The complete pack enables its pinned component by default. A local opt-out always wins.</summary>
    internal static bool Enabled => !File.Exists(DisabledPath) && (Accepted() == Version || !File.Exists(EnabledPath) && Bundled);
    // The version the person turned on: another one asks again.
    private static string Accepted()
    {
        try { return new FileInfo(EnabledPath) is { Exists: true, Length: <= 64 } ? File.ReadAllText(EnabledPath).Trim() : ""; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static Receipt? Read()
    {
        try
        {
            if (new FileInfo(ReceiptPath) is not { Exists: true, Length: <= 4096 }) return null;
            var receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(ReceiptPath));
            // JSON can omit or null a constructor argument even when its C# annotation is non-nullable.
            return receipt is { Sha256.Length: 64, Bytes: > 0 } && receipt.Version == Version && string.Equals(receipt.Archive, Published.Sha256, StringComparison.OrdinalIgnoreCase) && Expects(receipt.Sha256, ExecutableSha256) ? receipt : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>What the receipt says is what the application knows of the executable, once it knows it.</summary>
    internal static bool Expects(string sha256, string known) => known.Length == 0 || sha256.Equals(known, StringComparison.OrdinalIgnoreCase);

    internal static void Enable(bool on)
    {
        if (!on)
        {
            if (File.Exists(EnabledPath)) File.Delete(EnabledPath);
            if (Directory.Exists(BundledDirectory))
            {
                Directory.CreateDirectory(Root); UpdateService.EnsureNoLinks(DisabledPath); File.WriteAllText(DisabledPath, "off");
            }
            return;
        }
        if (!Available || !IsInstalled) throw new InvalidOperationException("Installez d’abord le composant.");
        Directory.CreateDirectory(Root);
        UpdateService.EnsureNoLinks(EnabledPath);
        UpdateService.EnsureNoLinks(DisabledPath);
        if (File.Exists(DisabledPath)) File.Delete(DisabledPath);
        File.WriteAllText(EnabledPath, Version);
    }

    private static string verified = "";
    /// <summary>The executable, once its content was found the same as when its archive was verified. Read once per session, and again
    /// when the file changes.</summary>
    internal static async Task<string> VerifiedAsync(CancellationToken ct)
    {
        var receipt = Read() ?? throw new InvalidDataException("OpenCode n’est pas installé.");
        UpdateService.EnsureNoLinks(ExecutablePath);
        var file = new FileInfo(ExecutablePath);
        if (!file.Exists || file.Length != receipt.Bytes) throw new InvalidDataException("OpenCode est incomplet. Installez-le de nouveau.");
        var mark = FormattableString.Invariant($"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{receipt.Sha256}");
        if (verified == mark) return file.FullName;
        await using (var content = file.OpenRead())
            if (!Convert.ToHexString(await SHA256.HashDataAsync(content, ct).ConfigureAwait(false)).Equals(receipt.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("OpenCode a changé depuis son installation. Installez-le de nouveau.");
        verified = mark;
        return file.FullName;
    }

    internal static Task InstallAsync(CancellationToken ct, IProgress<long>? received = null) => InstallAsync(Published, null, null, ct, received);

    /// <summary>From an archive the person chose, for a workstation without the Internet: the same one, or it is refused.</summary>
    internal static Task ImportAsync(string archive, CancellationToken ct) => InstallAsync(Published, archive, null, ct, null);

    internal static async Task InstallAsync(RelaisModelFile file, string? archive, HttpClient? http, CancellationToken ct, IProgress<long>? received)
    {
        if (!Available || !Pinned(file)) throw new InvalidOperationException("Ce composant n’est pas disponible sur ce poste.");
        Directory.CreateDirectory(Root);
        using var lease = RelaisModelCatalog.LockComponent(Root);
        var downloaded = archive is null;
        if (archive is null)
        {
            if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Root))!).AvailableFreeSpace < file.Bytes + 320L * 1024 * 1024) throw new IOException("Espace disque insuffisant pour le composant.");
            archive = await RelaisModelCatalog.DownloadComponentAsync(Root, file, http, ct, received).ConfigureAwait(false);
        }
        // The bytes that are verified are those that are read: the archive stays open, and cannot be written, meanwhile.
        await using (var content = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true))
        {
            if (content.Length != file.Bytes || !Convert.ToHexString(await SHA256.HashDataAsync(content, ct).ConfigureAwait(false)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Cette archive n’est pas celle qui est publiée : sa taille ou son empreinte SHA-256 diffère.");
            content.Position = 0;
            await ExtractAsync(content, file, ct).ConfigureAwait(false);
        }
        if (downloaded) File.Delete(archive);
    }

    // One executable, under the name the application gives it. Nothing else of the archive is written.
    private static async Task ExtractAsync(Stream content, RelaisModelFile file, CancellationToken ct)
    {
        using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
        var entries = zip.Entries.Where(e => Path.GetExtension(e.FullName).Equals(".exe", StringComparison.OrdinalIgnoreCase)).ToList();
        if (entries is not [var entry] || entry.Length is < 2 or > MaximumExecutable) throw new InvalidDataException("L’archive du composant ne contient pas l’exécutable attendu.");
        var fresh = Installed + "." + Guid.NewGuid().ToString("N") + ".tmp";
        UpdateService.EnsureNoLinks(fresh);
        Directory.CreateDirectory(fresh);
        try
        {
            var target = Path.Combine(fresh, Executable);
            string sha;
            await using (var source = entry.Open())
            await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, useAsync: true))
            {
                byte[] buffer = new byte[131072];
                for (int read; (read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0;)
                {
                    if (output.Length + read > entry.Length) throw new InvalidDataException("L’archive du composant ne contient pas l’exécutable attendu.");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
                await output.FlushAsync(ct).ConfigureAwait(false);
                output.Position = 0;
                byte[] head = new byte[2];
                await output.ReadExactlyAsync(head, ct).ConfigureAwait(false);
                if (output.Length != entry.Length || head is not [0x4D, 0x5A]) throw new InvalidDataException("L’archive du composant ne contient pas l’exécutable attendu.");
                output.Position = 0;
                sha = Convert.ToHexString(await SHA256.HashDataAsync(output, ct).ConfigureAwait(false)).ToLowerInvariant();
            }
            if (file.Sha256 == Published.Sha256 && !Expects(sha, ExecutableSha256)) throw new InvalidDataException("L’archive du composant ne contient pas l’exécutable attendu.");
            await File.WriteAllTextAsync(Path.Combine(fresh, "recu.json"), JsonSerializer.Serialize(new Receipt(Version, file.Sha256, entry.Length, sha)), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            // Installed again, it waits to be turned on again.
            Enable(false);
            if (Directory.Exists(Installed)) { UpdateService.EnsureNoLinks(Installed); Directory.Delete(Installed, recursive: true); }
            Directory.Move(fresh, Installed);
        }
        finally { if (Directory.Exists(fresh)) Directory.Delete(fresh, recursive: true); }
    }

    /// <summary>Everything it put on this workstation, once its processes are stopped.</summary>
    internal static void Remove()
    {
        if (Bundled) { Enable(false); return; }
        if (!Directory.Exists(Root)) return;
        UpdateService.EnsureNoLinks(Root);
        using (RelaisModelCatalog.LockComponent(Root))
        {
            verified = "";
            Enable(false);
            foreach (var directory in Directory.EnumerateDirectories(Root)) if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0) Directory.Delete(directory, recursive: true);
            foreach (var file in Directory.EnumerateFiles(Root)) if (!file.EndsWith(".lock", StringComparison.Ordinal)) File.Delete(file);
        }
        // Removing a managed override must not silently reactivate the bundled copy.
        if (Directory.Exists(BundledDirectory)) Enable(false);
    }
}

internal static partial class RelaisModelCatalog
{
    internal static FileStream LockComponent(string directory)
    {
        try { return LockDirectory(directory, Path.Combine(directory, RelaisHarnessComponent.Published.FileName)); }
        catch (IOException error) { throw new IOException("Le composant est déjà en cours d’installation.", error); }
    }

    /// <summary>The published archive, downloaded like the weights of a model: an interrupted one goes on where it stopped.</summary>
    internal static async Task<string> DownloadComponentAsync(string directory, RelaisModelFile file, HttpClient? http, CancellationToken ct, IProgress<long>? received)
    {
        var partial = Path.Combine(directory, file.FileName + ".partial");
        UpdateService.EnsureNoLinks(partial);
        await using (var output = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 131072, useAsync: true))
        {
            if (output.Length > file.Bytes) output.SetLength(0);
            if (output.Length < file.Bytes)
            {
                using var fresh = http is null ? NewDownloadClient() : null;
                await DownloadAsync(output, file, http ?? fresh!, ct, received).ConfigureAwait(false);
            }
            else received?.Report(file.Bytes);
            await output.FlushAsync(ct).ConfigureAwait(false);
        }
        if (await MatchesAsync(partial, file, ct).ConfigureAwait(false)) return partial;
        File.Delete(partial);
        throw new InvalidDataException("La taille ou l’empreinte SHA-256 du téléchargement est incorrecte.");
    }
}
