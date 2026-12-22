using System.IO;

namespace GlpiPilot.Core;

/// <summary>The graphics chip of the computer, reached through Vulkan. It takes one more library of llama.cpp, in a folder of its own:
/// the resident engine alone loads it, and the short process stays on the processor. It serves by itself where it suits, unless the
/// settings say always or never. After a failure the processor answers, at once for the request that met it, then for some time.</summary>
internal static class RelaisGraphicsRuntime
{
    internal const string Device = "Vulkan0", Library = "ggml-vulkan.dll";
    internal const int FailureLimit = 3;
    /// <summary>The memory left to Windows and the other applications while the model stays on a chip that shares it.</summary>
    internal const long HostMargin = 3L << 30;
    internal static TimeSpan RetryDelay { get; set; } = TimeSpan.FromMinutes(10);
    internal static string Folder(string packRoot) => Path.Combine(packRoot, "graphics");
    internal static bool Present(string packRoot) => File.Exists(Path.Combine(Folder(packRoot), Library));

    internal const string Automatic = "auto", Always = "toujours", Never = "jamais";
    private static string Choice => Path.Combine(AppPaths.DataRoot, "Relais", "puce-graphique");
    internal static string Use
    {
        get
        {
            try { return (File.Exists(Choice) ? File.ReadAllText(Choice) : "") switch { Always => Always, Never => Never, _ => Automatic }; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Automatic; }
        }
    }

    private static readonly object Gate = new();
    private static int failures;
    private static long retryAt;
    private static string cause = "";
    /// <summary>Why the processor answers instead, or nothing.</summary>
    internal static string Cause { get { lock (Gate) return cause; } }

    internal const string SlowChip = "Cette puce graphique écrirait plus lentement que le processeur. Choisissez « Toujours » pour l’employer quand même.";
    /// <summary>What was missing, in figures where the engine gave them: the person can close applications.</summary>
    internal static string Short(bool writing, long needed, long free) => $"Mémoire insuffisante pour {(writing ? "le modèle" : "la recherche")} sur la puce graphique"
        + (needed > 0 ? $" : {RelaisModelCatalog.Size(needed)} Gio nécessaires, {RelaisModelCatalog.Size(free)} Gio libres. Fermez des applications." : ".");

    internal static bool Selected(string packRoot)
    {
        if (!Present(packRoot) || Use == Never) return false;
        lock (Gate) return failures < FailureLimit && Environment.TickCount64 >= retryAt;
    }

    /// <summary>A stop while loading or calculating is tried again later, three times at most. A chip that cannot start is not.</summary>
    internal static void Failed(string reason, bool started, bool allocation = false)
    {
        lock (Gate)
        {
            if (!allocation) failures = started ? failures + 1 : FailureLimit;
            retryAt = Environment.TickCount64 + (long)RetryDelay.TotalMilliseconds;
            cause = reason;
        }
        AppPaths.AppendLog("Moteur de génération · " + reason + " Le processeur prend le relais.");
    }
    internal static void Worked() { lock (Gate) { failures = 0; retryAt = 0; cause = ""; } }

    internal static Task SelectAsync(string use, CancellationToken ct)
    {
        if (use is not (Automatic or Always or Never)) throw new InvalidDataException("Choix inconnu pour la puce graphique.");
        return RelaisLocalModel.ChangeRuntimeAsync(() =>
        {
            UpdateService.EnsureNoLinks(Choice);
            if (use == Automatic) { if (File.Exists(Choice)) File.Delete(Choice); }
            else { Directory.CreateDirectory(Path.GetDirectoryName(Choice)!); File.WriteAllText(Choice, use); }
            Worked();
        }, ct);
    }

    /// <summary>What the library says of the chip when it loads. With matrix cores, the chip of a Core Ultra 5 325 reads a ticket four times
    /// faster than its processor and writes faster too. Without them, that of a Core i5-1335U reads three times faster but writes more
    /// slowly than its processor: such a chip serves only when asked for.</summary>
    internal sealed class Evidence
    {
        internal bool MatrixCores { get; private set; }
        internal void Read(string line)
        {
            const string mark = " matrix cores: ";
            if (!line.StartsWith("ggml_vulkan: 0 = ", StringComparison.Ordinal)) return;
            int at = line.LastIndexOf(mark, StringComparison.Ordinal);
            MatrixCores = at >= 0 && line[(at + mark.Length)..].Trim() is { Length: > 0 } cores && cores != "none";
        }
    }
}
