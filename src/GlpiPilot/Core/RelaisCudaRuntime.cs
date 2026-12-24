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
    // Past some two thousand tokens read, CUDA stops the engine with flash attention (llama.cpp issue 33871).
    internal static readonly string[] FitArguments = ["--fit", "on", "--fit-target", ReserveMiB.ToString(System.Globalization.CultureInfo.InvariantCulture), "--flash-attn", "off"];
    internal static readonly RelaisModelFile Engine = Archive("llama-b13077-bin-win-cuda-13.5-x64.zip", 235293162, "553194b3c8a9206aa686b2afe26b7f1ee8fe77194cd5ab6fb71888bcd37c4e09");
    internal static readonly RelaisModelFile Libraries = Archive("cudart-llama-bin-win-cuda-13.5-x64.zip", 426314199, "c2bf4cc202bfbaaa7a0b75f5082457c3811326947bb216059b72839d844e9cba");
    private static RelaisModelFile Archive(string name, long size, string sha) => new RelaisModelFile("cuda", name, "ggml-org/llama.cpp", "", "", "", name, size, sha, "", "", RelaisPromptStyle.Direct)
        { Release = "https://github.com/ggml-org/llama.cpp/releases/download/b13077/" + name };
    internal static bool Available => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    internal static string Root => Path.Combine(AppPaths.DataRoot, "Relais", "cuda-b13077");
    private static string Current => Path.Combine(Root, "installation");
    private static string Choice => Path.Combine(Root, "CUDA0");
    internal static bool Enabled
    {
        get
        {
            try
            {
                if (new FileInfo(Choice) is not { Exists: true, Length: 5 }) return false;
                UpdateService.EnsureNoLinks(Choice);
                return File.ReadAllText(Choice) == Device;
            }
            catch (Exception e) when (StorageError(e)) { return false; }
        }
    }
    internal static bool Installed
    {
        get
        {
            try { return Generation() is { } path && Directory.Exists(Path.Combine(path, "bin")); }
            catch (Exception e) when (StorageError(e)) { return false; }
        }
    }
    internal static bool Removable
    {
        get
        {
            try
            {
                if (!Directory.Exists(Root)) return false;
                UpdateService.EnsureNoLinks(Root);
                return Directory.EnumerateFileSystemEntries(Root).Any(x => !x.EndsWith(".lock", StringComparison.Ordinal));
            }
            catch (Exception e) when (StorageError(e)) { return true; }
        }
    }
    private static bool StorageError(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException;
    private static string? suspended;
    internal static bool CleanupPending { get; private set; }
    private static string last = "Aucun moteur de génération observé dans cette session.";
    internal static string Last => Volatile.Read(ref last);
    private static void Notice(string text)
    {
        if (Interlocked.Exchange(ref last, text) != text) AppPaths.AppendLog("Moteur de génération · " + text);
    }
    internal static void Used(bool cuda, string path, bool graphics = false)
    {
        if (graphics) Notice($"Puce graphique · {path}.");
        else if (!cuda && (Volatile.Read(ref suspended) ?? RelaisGraphicsRuntime.Cause) is { Length: > 0 } reason) Notice($"CPU · {path}. {reason}");
        else Notice((cuda ? "CUDA0" : "CPU") + " · " + path + ".");
    }
    internal static void Fallback(string cause)
    {
        Volatile.Write(ref suspended, cause);
        Notice(cause + " Repli demandé vers le processeur.");
    }
    private static string Included => Path.Combine(AppContext.BaseDirectory, "wad", "offline", "cuda-b13077");
    internal static bool Bundled => AppPaths.SimulationRoot is null && AppPaths.TestDataRoot is null && Directory.Exists(Path.Combine(Included, "bin"));
    private static string? Generation()
    {
        if (Bundled) return Included;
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

    private static IEnumerable<Entry> Files => EngineFiles.Concat(LibraryFiles);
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
            foreach (var entry in Files)
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(bin, entry.Name);
                UpdateService.EnsureNoLinks(path);
                await using var input = File.OpenRead(path);
                if (!await MatchesAsync(input, entry.Bytes, entry.Sha256, ct)) throw new InvalidDataException("Une empreinte du composant CUDA diffère.");
            }
            return generation;
        }
        finally { VerifyGate.Release(); }
    }

    private static async Task<bool> MatchesAsync(Stream input, long bytes, string sha, CancellationToken ct) =>
        input.Length == bytes && Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false)).Equals(sha, StringComparison.OrdinalIgnoreCase);

    internal static async Task<string?> SelectedAsync(string packRoot, CancellationToken ct, string? runningGeneration = null)
    {
        if (!Available || packRoot != RelaisModelCatalog.PackDirectory || !Enabled || Volatile.Read(ref suspended) is not null) return null;
        try
        {
            var generation = Generation() ?? throw new InvalidDataException("Composant CUDA incomplet.");
            // A live child has loaded these libraries already. Every new process and every explicit activation verifies all hashes.
            return generation == runningGeneration ? generation : await VerifyAsync(generation, ct);
        }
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
                try { Clean(Root, fresh); CleanupPending = false; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // The new pointer is already committed. Keep serving it; a repair or removal retries the owned leftovers.
                    CleanupPending = true;
                    AppPaths.AppendLog("CUDA · nouvelle installation vérifiée ; nettoyage à reprendre.");
                }
            }, ct);
        }
        finally { if (!published && Directory.Exists(fresh)) Directory.Delete(fresh, recursive: true); }
    }

    // Only owned generations, pointer temporaries and the two fixed download names.
    private static void Clean(string root, string? keep)
    {
        Exception? firstFailure = null;
        void TryClean(string path, Action remove)
        {
            try { UpdateService.EnsureNoLinks(path); remove(); }
            catch (Exception e) when (StorageError(e)) { firstFailure ??= e; }
        }
        foreach (var file in Directory.EnumerateFiles(root))
            if (file == Path.Combine(root, Engine.FileName + ".partial") || file == Path.Combine(root, Libraries.FileName + ".partial")
                || Path.GetExtension(file) == ".tmp" && Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _))
                TryClean(file, () => File.Delete(file));
        foreach (var path in Directory.EnumerateDirectories(root))
            if (path != keep && Guid.TryParseExact(Path.GetFileName(path), "N", out _))
                TryClean(path, () => Directory.Delete(path, recursive: true));
        if (firstFailure != null) throw new IOException("Des fichiers du composant CUDA restent à retirer.", firstFailure);

    }

    internal static async Task SelectAsync(bool on, CancellationToken ct)
    {
        if (!Directory.Exists(Root) && !on) return;
        UpdateService.EnsureNoLinks(Root);
        if (on && Bundled) Directory.CreateDirectory(Root);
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
            CleanupPending = false;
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
            await Task.WhenAll(stdout, stderr);
            var devices = await stdout;
            if (process.ExitCode != 0 || devices is null || !devices.Split('\n').Any(line => line.TrimEnd('\r') == "Available devices:"))
                throw new IOException("La sonde llama.cpp a échoué. Vérifiez le pilote NVIDIA et le runtime Visual C++ x64.");
            if (!Regex.IsMatch(devices, @"(?m)^ +CUDA0: [^\r\n]+ \([0-9]+ MiB, [0-9]+ MiB free\)\r?$"))
                throw new InvalidOperationException("Aucun périphérique CUDA0 disponible. Vérifiez le pilote NVIDIA et le runtime Visual C++ x64.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("La détection NVIDIA a dépassé son délai."); }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
    }

    // A configured layer count alone does not establish a CUDA allocation. Only the two exact
    // startup records from b13077 (llama-model.cpp, load_tensors) are retained, as flags.
    internal sealed class OffloadEvidence
    {
        private bool layers, buffer;
        internal bool Confirmed => layers && buffer;
        internal void Read(string line)
        {
            if (line.Length > 200 || Confirmed) return;
            if (LayerLine.Match(line) is { Success: true } match)
                layers = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
                    <= int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            else if (BufferLine.Match(line) is { Success: true } allocation)
                buffer = allocation.Groups[1].Value.Any(c => c >= '1' && c <= '9');
        }
        private const string Prefix = @"\A(?:(?:[0-9]{1,6}\.[0-9]{2}\.[0-9]{3}\.[0-9]{3} )?I )?load_tensors:";
        private const string End = @"\r?\n?\z";
        private static readonly Regex LayerLine = new(Prefix + @" offloaded ([1-9][0-9]{0,3})/([1-9][0-9]{0,3}) layers to GPU" + End, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        private static readonly Regex BufferLine = new(Prefix + @" +CUDA0 model buffer size = +([0-9]{1,8}\.[0-9]{2}) MiB" + End, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }
}
