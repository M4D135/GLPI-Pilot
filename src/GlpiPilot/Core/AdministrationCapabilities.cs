using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32;

namespace GlpiPilot.Core;

public static class AdministrationCapabilities
{
    private static readonly AsyncLocal<string?> ActiveProfile = new();
    private const string PolicyKey = @"SOFTWARE\GLPI-AIPilot";
    public static bool Enabled => (ActiveProfile.Value ?? Deployment().Initial) == "admin";
    public sealed record Assignment(string Ceiling, string Initial, bool CanConfigure);
    public static bool IsProfile(string? name) => name is "user" or "tech" or "admin";
    public static string[] Choices(string ceiling) => ceiling switch
    {
        "admin" => ["admin", "tech", "user"], "tech" => ["tech", "user"], _ => ["user"]
    };

    internal static Assignment Deployment()
    {
#if GLPI_AIPILOT_DESKTOP
        if (OperatingSystem.IsWindows()) return WindowsAssignment();
        return new("tech", "tech", false);
#elif GLPI_PILOT_ADMIN
        return new("admin", "admin", false);
#else
        return new("tech", "tech", false);
#endif
    }

    [SupportedOSPlatform("windows")]
    private static Assignment WindowsAssignment()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            using var machine = Registry.LocalMachine.OpenSubKey(PolicyKey);
            using var accounts = machine?.OpenSubKey("Profiles");
            var value = (identity.User is { } sid ? accounts?.GetValue(sid.Value) : null) ?? machine?.GetValue("Profile");
            if (value is null) return new(elevated ? "admin" : "tech", "tech", elevated);
            var role = value as string;
            return IsProfile(role) ? new(role!, role!, elevated) : new("user", "user", elevated);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        { return new("user", "user", false); }
    }

    internal static void Configure(string profile)
    {
        if (!IsProfile(profile) || !OperatingSystem.IsWindows() || !WindowsAssignment().CanConfigure)
            throw new InvalidOperationException("La configuration du poste nécessite un administrateur Windows.");
        using var machine = Registry.LocalMachine.CreateSubKey(PolicyKey, writable: true);
        machine.SetValue("Profile",profile,RegistryValueKind.String);
    }

    internal static IDisposable Enter(string active)
    {
        var previous = ActiveProfile.Value; ActiveProfile.Value = active;
        return new Scope(previous);
    }
    private sealed class Scope(string? previous) : IDisposable
    {
        public void Dispose() => ActiveProfile.Value = previous;
    }
    public static void Require()
    {
        if (!Enabled) throw new InvalidOperationException("Cette commande nécessite le profil Administrateur de GLPI-AIPilot.");
    }
}
