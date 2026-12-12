using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

internal static partial class RelaisCudaRuntime
{
    internal const string Device = "CUDA0";
    internal const int ReserveMiB = 1024;
    internal static readonly RelaisModelFile Engine = Archive("llama-b13077-bin-win-cuda-13.5-x64.zip", 235293162, "553194b3c8a9206aa686b2afe26b7f1ee8fe77194cd5ab6fb71888bcd37c4e09");
    internal static readonly RelaisModelFile Libraries = Archive("cudart-llama-bin-win-cuda-13.5-x64.zip", 426314199, "c2bf4cc202bfbaaa7a0b75f5082457c3811326947bb216059b72839d844e9cba");
    private static RelaisModelFile Archive(string name, long size, string sha) => new RelaisModelFile("cuda", name, "ggml-org/llama.cpp", "", "", "", name, size, sha, "", "", RelaisPromptStyle.Direct)
        { Release = "https://github.com/ggml-org/llama.cpp/releases/download/b13077/" + name };
    internal static bool Available => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    internal static string Root => Path.Combine(AppPaths.DataRoot, "Relais", "cuda-b13077");
    private static string Current => Path.Combine(Root, "installation");
    private static string Choice => Path.Combine(Root, "CUDA0");
    internal static bool Enabled => File.Exists(Choice);
    internal static bool Installed => Generation() is { } path && Directory.Exists(Path.Combine(path, "bin"));
    internal static bool Removable => Directory.Exists(Root) && Directory.EnumerateFileSystemEntries(Root).Any(x => !x.EndsWith(".lock", StringComparison.Ordinal));
    private static string? checkedStamp, suspended;
    private static string last = "Aucun moteur de génération observé dans cette session.";
    internal static string Last => Volatile.Read(ref last);
    private static void Notice(string text)
    {
        if (Interlocked.Exchange(ref last, text) != text) AppPaths.AppendLog("Moteur de génération · " + text);
    }
    internal static void Used(bool cuda, string path)
    {
        if (!cuda && Volatile.Read(ref suspended) is { } reason) Notice($"CPU · {path}. {reason}");
        else Notice((cuda ? "CUDA0" : "CPU") + " · " + path + ".");
    }
    internal static void Fallback(string cause)
    {
        Volatile.Write(ref suspended, cause);
        Notice(cause + " Repli demandé vers le processeur.");
    }
    private static string? Generation()
    {
        if (!File.Exists(Current)) return null;
        UpdateService.EnsureNoLinks(Current);
        if (new FileInfo(Current).Length != 32 || !Guid.TryParseExact(File.ReadAllText(Current), "N", out var id)) return null;
        return Path.Combine(Root, id.ToString("N"));
    }
    private static void AtomicWrite(string path, string value)
    {
        UpdateService.EnsureNoLinks(path);
        string temporary = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".tmp");
        try { File.WriteAllText(temporary, value); File.Move(temporary, path, overwrite: true); }
        finally { File.Delete(temporary); }
    }

    private static readonly Entry[] Files = [.. EngineFiles, .. LibraryFiles];
    private static readonly SemaphoreSlim VerifyGate = new(1, 1);

    internal static async Task<string> VerifyAsync(string generation, CancellationToken ct)
    {
        var bin = Path.Combine(generation, "bin");
        await VerifyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            UpdateService.EnsureNoLinks(bin);
            // ggml discovers backends dynamically. An extra DLL is as much a failure as a missing DLL.
            if (!Directory.EnumerateFileSystemEntries(bin).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal)
                .SetEquals(Files.Select(file => file.Name))) throw new InvalidDataException("Le contenu du composant CUDA a changé.");
            var stamp = new System.Text.StringBuilder(bin);
            foreach (var entry in Files)
            {
                ct.ThrowIfCancellationRequested();
                var file = new FileInfo(Path.Combine(bin, entry.Name));
                UpdateService.EnsureNoLinks(file.FullName);
                if (!file.Exists || file.Length != entry.Bytes) throw new InvalidDataException("Le composant CUDA est incomplet.");
                stamp.Append('|').Append(file.LastWriteTimeUtc.Ticks);
            }
            var mark = stamp.ToString();
            if (checkedStamp == mark) return generation;
            foreach (var entry in Files)
            {
                await using var input = File.OpenRead(Path.Combine(bin, entry.Name));
                if (!await MatchesAsync(input, entry.Bytes, entry.Sha256, ct)) throw new InvalidDataException("Une empreinte du composant CUDA diffère.");
            }
            checkedStamp = mark;
            return generation;
        }
        finally { VerifyGate.Release(); }
    }

    private static async Task<bool> MatchesAsync(Stream input, long bytes, string sha, CancellationToken ct) =>
        input.Length == bytes && Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false)).Equals(sha, StringComparison.OrdinalIgnoreCase);

    internal static async Task<string?> SelectedAsync(string packRoot, CancellationToken ct)
    {
        if (!Available || packRoot != RelaisModelCatalog.PackDirectory || !Enabled || Volatile.Read(ref suspended) is not null) return null;
        try { return await VerifyAsync(Generation() ?? throw new InvalidDataException("Composant CUDA incomplet."), ct); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        { Fallback("Installation CUDA non vérifiée. Réparez le composant."); return null; }
    }

    internal static async Task InstallAsync(CancellationToken ct, HttpClient? http = null)
    {
        UpdateService.EnsureNoLinks(Root);
        Directory.CreateDirectory(Root);
        using var lease = RelaisModelCatalog.LockComponent(Root);
        var needed = Engine.Bytes + Libraries.Bytes + Files.Sum(f => f.Bytes);
        if (new DriveInfo(Path.GetPathRoot(Root)!).AvailableFreeSpace < needed)
            throw new IOException("Espace disque insuffisant pour préparer le moteur CUDA.");
        var id = Guid.NewGuid().ToString("N");
        string fresh = Path.Combine(Root, id), bin = Path.Combine(fresh, "bin");
        Directory.CreateDirectory(bin);
        var published = false;
        try
        {
            foreach (var (archive, entries) in new[] { (Engine, EngineFiles), (Libraries, LibraryFiles) })
            {
                var path = await RelaisModelCatalog.DownloadComponentAsync(Root, archive, http, ct, null);
                await using var stream = File.OpenRead(path);
                if (!await MatchesAsync(stream, archive.Bytes, archive.Sha256, ct)) throw new InvalidDataException("Archive CUDA non conforme.");
                stream.Position = 0;
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                foreach (var entry in entries)
                {
                    if (zip.Entries.Where(z => z.FullName == entry.Name).ToArray() is not [var member] || member.Length != entry.Bytes)
                        throw new InvalidDataException("L’archive CUDA est incomplète.");
                    using var source = member.Open();
                    await using var target = new FileStream(Path.Combine(bin, entry.Name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    await source.CopyToAsync(target, ct);
                }
            }
            await VerifyAsync(fresh, ct);
            await RelaisLocalModel.ChangeRuntimeAsync(() =>
            {
                AtomicWrite(Current, id);
                published = true;
                Volatile.Write(ref suspended, null);
                Clean(Root, fresh);
            }, ct);
        }
        finally { if (!published && Directory.Exists(fresh)) Directory.Delete(fresh, recursive: true); }
    }

    // Only owned generations, pointer temporaries and the two fixed download names.
    private static void Clean(string root, string? keep)
    {
        foreach (var path in Directory.EnumerateDirectories(root))
            if (path != keep && Guid.TryParseExact(Path.GetFileName(path), "N", out _))
            { UpdateService.EnsureNoLinks(path); Directory.Delete(path, recursive: true); }
        foreach (var file in Directory.EnumerateFiles(root))
            if (file == Path.Combine(root, Engine.FileName + ".partial") || file == Path.Combine(root, Libraries.FileName + ".partial")
                || Path.GetExtension(file) == ".tmp" && Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _))
            { UpdateService.EnsureNoLinks(file); File.Delete(file); }
    }

    internal static async Task SelectAsync(bool on, CancellationToken ct)
    {
        if (!Directory.Exists(Root) && !on) return;
        UpdateService.EnsureNoLinks(Root);
        if (!Directory.Exists(Root)) throw new InvalidOperationException("Installez le composant CUDA.");
        using var lease = RelaisModelCatalog.LockComponent(Root);
        if (on)
        {
            var path = await VerifyAsync(Generation() ?? throw new InvalidDataException("Installez le composant CUDA."), ct);
            await ProbeAsync(path, ct);
        }
        await RelaisLocalModel.ChangeRuntimeAsync(() =>
        {
            if (on) AtomicWrite(Choice, Device); else File.Delete(Choice);
            Volatile.Write(ref suspended, null);
            Notice(on ? "CUDA0 détecté. En attente du premier calcul." : "Processeur sélectionné. En attente du prochain calcul.");
        }, ct);
    }

    internal static async Task RemoveAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Root)) return;
        UpdateService.EnsureNoLinks(Root);
        using var lease = RelaisModelCatalog.LockComponent(Root);
        await RelaisLocalModel.ChangeRuntimeAsync(() =>
        {
            File.Delete(Choice);
            File.Delete(Current);
            Volatile.Write(ref suspended, null);
            Clean(Root, null);
            Notice("Composant CUDA retiré. Processeur sélectionné.");
        }, ct);
    }

    internal static void Isolate(System.Diagnostics.ProcessStartInfo start)
    {
        foreach (string key in start.Environment.Keys.Where(k => k.StartsWith("CUDA_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("LLAMA_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("GGML_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        if (OperatingSystem.IsWindows()) start.Environment["PATH"] = Environment.SystemDirectory;
    }

    private static async Task ProbeAsync(string generation, CancellationToken ct)
    {
        var bin = Path.Combine(generation, "bin");
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(bin, "llama-completion.exe"))
        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = bin, RedirectStandardOutput = true, RedirectStandardError = true };
        Isolate(start);
        start.ArgumentList.Add("--list-devices");
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException("La détection CUDA n’a pas démarré.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var stdout = RelaisLocalModel.DrainAsync(process.StandardOutput, 32768);
            var stderr = RelaisLocalModel.DrainAsync(process.StandardError, 32768);
            await process.WaitForExitAsync(limit.Token);
            var lines = await Task.WhenAll(stdout, stderr);
            if (process.ExitCode != 0 || !lines.Any(output => output != null && Regex.IsMatch(output, @"(?m)^\s*CUDA0: [^\r\n]+")))
                throw new InvalidOperationException("Aucun périphérique CUDA0 disponible. Vérifiez le pilote NVIDIA et le runtime Visual C++ x64.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("La détection NVIDIA a dépassé son délai."); }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
    }

    internal static bool Offloaded(string line) => line.Length <= 200 && OffloadLine.IsMatch(line);
    private static readonly Regex OffloadLine = new(@"\A(?:(?:[0-9]{1,6}\.[0-9]{2}\.[0-9]{3}\.[0-9]{3} )?I )?load_tensors: offloaded [1-9][0-9]{0,3}/[1-9][0-9]{0,3} layers to GPU\r?\n?\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
}
