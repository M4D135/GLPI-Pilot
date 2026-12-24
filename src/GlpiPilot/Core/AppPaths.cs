using System.IO;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

public static class AppPaths
{
    private static readonly AsyncLocal<string?> SimulationDataRoot = new();
    internal static string? SimulationRoot => SimulationDataRoot.Value;
    internal static IDisposable EnterSimulation(string root)
    {
        var path = Path.GetFullPath(root);
        var temporary = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(temporary, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || !Path.GetFileName(path).StartsWith("GLPI-Pilot-Simulation-", StringComparison.Ordinal))
            throw new InvalidOperationException("Le contexte de simulation doit utiliser son dossier temporaire dédié.");
        for (var parent = new DirectoryInfo(path); parent is not null && parent.FullName.Length >= temporary.Length; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Un dossier lié ne peut pas héberger la simulation.");
        var previous = SimulationDataRoot.Value; SimulationDataRoot.Value = path;
        return new SimulationScope(previous);
    }
    private sealed class SimulationScope(string? previous) : IDisposable
    {
        private bool _disposed;
        public void Dispose() { if (!_disposed) { _disposed = true; SimulationDataRoot.Value = previous; } }
    }
    public static string ApplicationVersion => typeof(AppPaths).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public static string DataRoot => SimulationRoot ?? TestDataRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GLPI-Pilot");
    /// <summary>Explicit test opt-in, restricted to a disposable folder. Production startup never redirects user data.</summary>
    public static string? TestDataRoot
    {
        get
        {
            if (Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_MODE") != "1") return null;
            var value = Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_ROOT");
            if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException("Dossier de test isolé absent.");
            var path = Path.GetFullPath(value);
            var temporary = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(path).StartsWith("GLPI-Pilot-Checks-", StringComparison.Ordinal))
                throw new InvalidOperationException("Le profil de test doit être un dossier GLPI-Pilot-Checks-* temporaire.");
            for (var parent = new DirectoryInfo(path); parent is not null && parent.FullName.Length >= temporary.Length; parent = parent.Parent)
                if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Un profil de test lié n’est pas autorisé.");
            return path;
        }
    }
    public static string SettingsFile => Path.Combine(DataRoot, "settings.json");
    public static string DefaultExports => (SimulationRoot ?? TestDataRoot) is { } isolated ? Path.Combine(isolated, "Exports") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "GLPI-Pilot", "Exports");
    public static string Profile(string channel) => Path.Combine(DataRoot, "Browser", channel switch
    {
        BrowserChannels.Chrome => "Chrome",
        BrowserChannels.Firefox => "Firefox",
        _ => "Edge"
    });
    public static string Profile(string channel, string portalUrl) => Path.Combine(Profile(channel), ObjectIdentity.InstallationKey(portalUrl));
    public static string LogFile => Path.Combine(DataRoot, "Logs", DateTime.Today.ToString("yyyy-MM-dd") + ".log");
    public static string CellDivergenceFolder => Path.Combine(DataRoot, "Diagnostics", "Import");

    public static string SafeUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return "";
        var clean = new UriBuilder(uri) { UserName = "", Password = "", Query = "", Fragment = "" };
        return clean.Uri.GetLeftPart(UriPartial.Path);
    }

    public static string SafeError(Exception error)
    {
        // Browser call logs can contain snippets of the page or locator text.
        // Keep only the error's first line, never an HTML snippet or a stack trace.
        var message = error.GetBaseException().Message.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? error.GetType().Name;
        if (message.StartsWith("net::ERR_NAME_NOT_RESOLVED", StringComparison.Ordinal))
            return "Adresse introuvable (DNS). Vérifiez la connexion au réseau de l’organisation ou au VPN puis relancez la demande.";
        message = Regex.Replace(message, "<[^>]+>.*", "[détail de page masqué]");
        return SafeLog(message);
    }

    /// <summary>Where an error was born, for the journal: names of methods, never a text of a page nor a path.</summary>
    internal static string Origin(Exception error)
    {
        var places = new System.Diagnostics.StackTrace(error.GetBaseException(), fNeedFileInfo: false).GetFrames().Select(frame => frame.GetMethod())
            .Where(method => method?.DeclaringType is not null).Select(method => method!.DeclaringType!.FullName + "." + method.Name).Where(place => !place.StartsWith("System.", StringComparison.Ordinal)).Take(4).ToArray();
        return places.Length == 0 ? "" : " (" + string.Join(" < ", places) + ")";
    }

    public static string SafeLog(string message)
    {
        message = Regex.Replace(message, @"https?://[^\s<>""']+", match => SafeUrl(match.Value));
        message = Regex.Replace(message, @"(?i)\b(password|passwd|access_token|id_token|refresh_token|client_secret|SAMLResponse|SAMLRequest|authorization|cookie)\s*[:=]\s*[^\s,;]+", "$1=[masqué]");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0) message = message.Replace(profile, "%PROFIL_UTILISATEUR%", StringComparison.OrdinalIgnoreCase);
        message = Regex.Replace(message, @"(?i)[a-z]:\\Users\\[^\\\s]+", "%PROFIL_UTILISATEUR%");
        return message.Length > 1800 ? message[..1800] + "…" : message;
    }

    public static void AppendLog(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            File.AppendAllText(LogFile, $"{DateTime.Now:HH:mm:ss} {SafeLog(message)}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public static class ObjectIdentity
{
    public static string Installation(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length > 0) throw new InvalidDataException("Adresse d’installation GLPI invalide.");
        var path = uri.AbsolutePath;
        var segments = new[] { "/front/", "/ajax/", "/apirest.php/", "/api.php/" };
        var route = path + "/";
        var boundary = segments.Select(segment => route.IndexOf(segment, StringComparison.OrdinalIgnoreCase)).Where(index => index >= 0).DefaultIfEmpty(-1).Min();
        if (boundary < 0 && path.EndsWith(".php", StringComparison.OrdinalIgnoreCase))
            boundary = path.LastIndexOf('/');
        // A bare deployment path must select the existing profile and cached ticket
        // keys for its own /front/ URLs. An old parent-path profile can belong to a sibling.
        var deployment = boundary >= 0 ? path[..boundary] : path.TrimEnd('/');
        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant() + deployment;
    }
    public static string InstallationKey(string url) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Installation(url)))).ToLowerInvariant()[..24];
    public static string Key(string url, string objectType, string id)
    {
        if (!Regex.IsMatch(objectType ?? "", @"^[A-Za-z][A-Za-z0-9_\\]{0,119}$", RegexOptions.CultureInvariant)) throw new InvalidDataException("Type d’objet GLPI invalide.");
        if (!Regex.IsMatch(id?.Trim() ?? "", @"^[0-9]{1,20}$", RegexOptions.CultureInvariant)) throw new InvalidDataException("Identifiant d’objet GLPI invalide.");
        var normalized = id!.Trim().TrimStart('0'); if (normalized.Length == 0) throw new InvalidDataException("L’identifiant d’objet GLPI doit être supérieur à zéro.");
        return InstallationKey(url) + ":" + objectType!.ToLowerInvariant() + ":" + normalized;
    }
}
