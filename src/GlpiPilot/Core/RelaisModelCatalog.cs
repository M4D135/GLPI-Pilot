using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace GlpiPilot.Core;

internal sealed record RelaisModelOption(string Id, string Name, long DownloadBytes, bool Installed, bool EngineInstalled,
    bool Recommended, string SourceUrl, string QuantizationUrl, string Description);

internal sealed record RelaisModelFile(string Id, string Name, string Source, string Repository, string Revision, string RemoteFile,
    string FileName, long Bytes, string Sha256, string Description)
{
    internal string DownloadUrl => $"https://huggingface.co/{Repository}/resolve/{Revision}/{RemoteFile}";
}

// Only application-owned entries can become executable inputs or download locations.
internal static partial class RelaisModelCatalog
{
    internal const string DefaultId = "qwen3-4b-instruct-2507";
    internal const string FastId = "qwen3.5-2b";
    internal const string BalancedId = "qwen3.5-9b";
    internal const string ExpertId = "qwen3.8-27b";
    private static readonly RelaisModelFile[] Models =
    [
        new(FastId, "Qwen3.5-2B · Q4_K_M", "Qwen/Qwen3.5-2B", "unsloth/Qwen3.5-2B-GGUF", "f6d5376be1edb4d416d56da11e5397a961aca8ae",
            "Qwen3.5-2B-Q4_K_M.gguf", "qwen3.5-2b-q4_k_m.gguf", 1280835840, "aaf42c8b7c3cab2bf3d69c355048d4a0ee9973d48f16c731c0520ee914699223",
            "Rapide. Planification et synthèse courtes sur le processeur du portable."),
        new(DefaultId, "Qwen3-4B-Instruct-2507 · Q4_K_M", "Qwen/Qwen3-4B-Instruct-2507", "bartowski/Qwen_Qwen3-4B-Instruct-2507-GGUF", "ae44f08e1392f39c0e474af10c3ff8355c8b6688",
            "Qwen_Qwen3-4B-Instruct-2507-Q4_K_M.gguf", "qwen3-4b-instruct-2507-q4_k_m.gguf", 2497280736, "2fde00ce69dd4899c70d020845e2638353015bba0fdf161b3eb965f2bca4464e",
            "Portable. Réutilise les poids du pack Relais 4B déjà installé."),
        new(BalancedId, "Qwen3.5-9B · Q4_K_M", "Qwen/Qwen3.5-9B", "unsloth/Qwen3.5-9B-GGUF", "3885219b6810b007914f3a7950a8d1b469d598a5",
            "Qwen3.5-9B-Q4_K_M.gguf", "qwen3.5-9b-q4_k_m.gguf", 5680522464, "03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8",
            "Équilibré. Plus de capacité pour les questions complexes, avec un coût de calcul supérieur au 4B."),
        new(ExpertId, "Qwen3.8-27B · UD-IQ3_XXS", "Qwen/Qwen3.8-27B", "unsloth/Qwen3.8-27B-GGUF", "4af51b3542f775b0a8e4b310bfb3f17e01c306c9",
            "Qwen3.8-27B-UD-IQ3_XXS.gguf", "qwen3.8-27b-ud-iq3_xxs.gguf", 10934860704, "c0b7c3038681ed2e3040456c1dd45f9858b6c2290bed172c70388a94874f3eee",
            "Expert. Les poids occupent 10,2 Gio. Le moteur et son contexte demandent de la RAM en plus. La latence et la mémoire restent à mesurer sur votre PC.")
    ];
    private static readonly HttpClient Downloads = new(new HttpClientHandler { UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private static string ManagedDirectory => Path.Combine(AppPaths.DataRoot, "Relais", "models");
    private static string ChoicePath => Path.Combine(AppPaths.DataRoot, "Relais", "selected-model.txt");
    internal static string PackDirectory => Path.Combine(AppContext.BaseDirectory, "wad", "relais");
    internal static string ExecutablePath(string root) => Path.GetFullPath(Path.Combine(root, "bin", OperatingSystem.IsWindows() ? "llama-completion.exe" : "llama-completion"));
    internal static RelaisModelFile Get(string id) => Models.FirstOrDefault(model => model.Id == id)
        ?? throw new InvalidDataException("Modèle absent du catalogue Relais.");

    internal static string? WeightsPath(string root, RelaisModelFile model)
    {
        foreach (var path in new[] { Path.Combine(root, "models", model.FileName), Path.Combine(ManagedDirectory, model.FileName) })
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length == model.Bytes) return file.FullName;
        }
        return null;
    }

    internal static IReadOnlyList<RelaisModelOption> List(string packRoot)
    {
        bool engine = File.Exists(ExecutablePath(packRoot));
        return Models.Select(model => new RelaisModelOption(model.Id, model.Name, model.Bytes, WeightsPath(packRoot, model) is not null,
            engine, model.Id == BalancedId, "https://huggingface.co/" + model.Source, $"https://huggingface.co/{model.Repository}/blob/{model.Revision}/{model.RemoteFile}", model.Description)).ToArray();
    }

    internal static string SelectedId(string? packRoot = null)
    {
        var root = packRoot ?? PackDirectory;
        try
        {
            var choice = new FileInfo(ChoicePath);
            if (choice.Exists && choice.Length <= 128)
            {
                var id = File.ReadAllText(choice.FullName).Trim();
                if (Models.FirstOrDefault(model => model.Id == id) is { } selected && WeightsPath(root, selected) is not null) return id;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new[] { BalancedId, DefaultId, FastId }.FirstOrDefault(id => WeightsPath(root, Get(id)) is not null) ?? DefaultId;
    }

    internal static void Select(string packRoot, string modelId)
    {
        var model = Get(modelId);
        if (WeightsPath(packRoot, model) is null) throw new InvalidOperationException("Installez d’abord les poids du modèle sélectionné.");
        var path = ChoicePath;
        UpdateService.EnsureNoLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, model.Id); File.Move(temporary, path, overwrite: true); }
        finally { File.Delete(temporary); }
    }

    internal static Task InstallAsync(string packRoot, string modelId, CancellationToken ct, IProgress<long>? received = null) =>
        InstallFileAsync(packRoot, Get(modelId), ManagedDirectory, Downloads, ct, received);

    internal static async Task InstallFileAsync(string packRoot, RelaisModelFile model, string directory, HttpClient http, CancellationToken ct, IProgress<long>? received = null)
    {
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(ExecutablePath(packRoot))) throw new InvalidOperationException("Installez le moteur llama.cpp du pack Relais avant les poids.");
        var target = Path.Combine(directory, model.FileName);
        using var lease = LockDirectory(directory, target);
        if (await ExistingModelAsync(packRoot, target, model, ct).ConfigureAwait(false)) return;

        // A cancelled or interrupted request leaves one resumable staging file.
        // No part of it is discoverable as an installed model before the final hash.
        var partial = target + ".partial";
        UpdateService.EnsureNoLinks(partial);
        await using (var file = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 131072, useAsync: true))
        {
            if (file.Length > model.Bytes) file.SetLength(0);
            if (file.Length < model.Bytes) await DownloadAsync(file, model, http, ct, received).ConfigureAwait(false);
            await file.FlushAsync(ct).ConfigureAwait(false);
            file.Flush(flushToDisk: true);
        }
        if (!await MatchesAsync(partial, model, ct).ConfigureAwait(false))
        {
            File.Delete(partial);
            throw new InvalidDataException("La taille ou l’empreinte SHA-256 du téléchargement est incorrecte.");
        }
        ct.ThrowIfCancellationRequested();
        File.Move(partial, target);
    }

    private static FileStream LockDirectory(string directory, string target)
    {
        UpdateService.EnsureNoLinks(target);
        Directory.CreateDirectory(directory);
        var lockPath = Path.Combine(directory, ".install.lock");
        UpdateService.EnsureNoLinks(lockPath);
        try { return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new IOException("Le dossier des modèles est occupé ou inaccessible.", error); }
    }

    private static async Task<bool> ExistingModelAsync(string packRoot, string target, RelaisModelFile model, CancellationToken ct)
    {
        foreach (var existing in new[] { Path.Combine(packRoot, "models", model.FileName), target })
        {
            if (!File.Exists(existing)) continue;
            if (await MatchesAsync(existing, model, ct).ConfigureAwait(false)) return true;
            throw new InvalidDataException("Un fichier existant porte ce nom et diffère de la version publiée. Il a été conservé.");
        }
        return false;
    }

    private static async Task<bool> MatchesAsync(string path, RelaisModelFile model, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        if (file.Length != model.Bytes) return false;
        var hash = await SHA256.HashDataAsync(file, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).Equals(model.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task DownloadAsync(FileStream file, RelaisModelFile model, HttpClient http, CancellationToken ct, IProgress<long>? received)
    {
        var drive = new DriveInfo(Path.GetPathRoot(file.Name)!);
        if (drive.AvailableFreeSpace < model.Bytes - file.Length) throw new IOException("Espace disque insuffisant pour les poids sélectionnés.");
        using var request = new HttpRequestMessage(HttpMethod.Get, model.DownloadUrl);
        long offset = file.Length;
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = response.Content.Headers.ContentRange;
            if (range?.From != offset || range.To != model.Bytes - 1 || range.Length != model.Bytes)
                throw new InvalidDataException("La plage du téléchargement ne correspond pas au modèle publié.");
        }
        else if (response.StatusCode == HttpStatusCode.OK) { offset = 0; file.SetLength(0); }
        else throw new InvalidDataException("Réponse de téléchargement inattendue.");
        if (response.Content.Headers.ContentLength is long length && length != model.Bytes - offset)
            throw new InvalidDataException("La taille annoncée diffère de celle publiée pour ce modèle.");
        file.Position = offset;
        long lastReported = offset;
        received?.Report(offset);
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] buffer = new byte[131072];
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (read > model.Bytes - file.Position) throw new InvalidDataException("Le téléchargement dépasse la taille du modèle publié.");
            await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            if (file.Position - lastReported >= 4 * 1024 * 1024 || file.Position == model.Bytes)
            {
                lastReported = file.Position;
                received?.Report(lastReported);
            }
        }
        if (file.Position != model.Bytes) throw new IOException("Téléchargement interrompu. Relancez l’installation pour reprendre la réception.");
    }
}
