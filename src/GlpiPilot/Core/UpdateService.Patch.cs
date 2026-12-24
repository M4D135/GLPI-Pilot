using System.IO;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>The public patch brings the launcher, the files that changed and the complete inventory of its version. The rest is taken
/// from the installed pack, byte for byte. A patch that cannot rebuild its whole version is refused before anything is written.</summary>
public static partial class UpdateService
{
    internal const string VersionFile = "wad/version.json", InventoryFile = "wad/SHA256SUMS.txt";
    internal const string CompletePack = "C’est le pack complet, avec ses modèles. Il s’installe à la main, dans un nouveau dossier, avec Assembler.cmd. "
        + "Pour mettre à jour ce poste, choisissez le correctif de la même publication, nommé GLPI-Pilot_…-vers-…_Windows-x64.zip.";

    /// <summary>The three parts of the complete public pack, and the ZIP they make, are refused as soon as they are chosen.</summary>
    public static void EnsureUpdateArchive(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length == 0) throw new InvalidDataException("Choisissez une archive existante et non vide.");
        if (file.Length > MaximumArchiveBytes || Regex.IsMatch(file.Name, @"\.zip\.\d{3}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) throw new InvalidDataException(CompletePack);
    }

    private static void EnsureReusable(string installRoot, Dictionary<string, string> installed, Dictionary<string, string> wanted, List<string> reused)
    {
        var missing = reused.Where(name => installed.GetValueOrDefault(name) != wanted[name]).ToArray(); if (missing.Length == 0) return;
        // The installed inventory tells a file changed on this workstation from a pack that never had it.
        var declared = DeclaredFiles(installRoot); var foreign = missing.Where(name => declared.GetValueOrDefault(name) != wanted[name]).ToArray();
        static string Named(string[] names) => string.Join(", ", names.Take(3)) + (names.Length > 3 ? $" et {names.Length - 3} autres" : "");
        throw new InvalidDataException(foreign.Length > 0
            ? "Ce ZIP ne peut pas mettre à jour le pack installé : ni l’un ni l’autre ne contient la bonne version de " + Named(foreign) + ". La version installée est trop ancienne, ou ce n’est pas le pack public complet. Aucun fichier n’a été remplacé. Installez le pack complet dans un nouveau dossier."
            : "Des fichiers du programme ont été modifiés ou supprimés sur ce poste : " + Named(missing) + ". Le correctif les reprend tels quels, il est donc refusé. Aucun fichier n’a été remplacé. Remettez les fichiers d’origine, ou installez le pack complet dans un nouveau dossier.");
    }

    /// <summary>What the installed pack says it contains; empty when its inventory is absent or unreadable.</summary>
    private static Dictionary<string, string> DeclaredFiles(string installRoot)
    {
        var path = Combine(installRoot, InventoryFile);
        try { return File.Exists(path) && new FileInfo(path).Length <= 3 * 1024 * 1024 ? ParseHashes(File.ReadAllText(path)) : new(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return new(); }
    }

    /// <summary>The files that the archive brought. The replacement copies the others from the installed pack, then verifies them all.</summary>
    private static Dictionary<string, string> Staged(PreparedUpdate value)
    {
        var reused = value.Reused.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return value.Files.Where(file => !reused.Contains(file.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
