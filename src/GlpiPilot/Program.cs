using GlpiPilot.Core;
using GlpiPilot.Desktop;

namespace GlpiPilot;

internal static class Program
{
    private static int _failureReported;
    private static bool CheckBundle()
    {
        var root = AppContext.BaseDirectory;
        var manifest = System.IO.Path.Combine(root, "wad", "version.json");
        var expected = AppPaths.ApplicationVersion;
        string found = "";
        try
        {
            // Unpackaged developer builds carry no production manifest.
            if (!System.IO.File.Exists(manifest) && !System.IO.File.Exists(System.IO.Path.Combine(root, "wad", "SHA256SUMS.txt"))) return true;
            using var data = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllBytes(manifest));
            if (data.RootElement.TryGetProperty("version", out var version)) found = version.GetString() ?? "";
            if (found == expected) return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { }
        MessageBox.Show($"GLPI-Pilot {expected} ne correspond pas au dossier wad. Extrayez tout le ZIP dans un nouveau dossier et gardez GLPI-Pilot.exe à côté de wad. Vos préférences restent sur ce poste.",
            "Installation à réextraire", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    [STAThread]
    public static int Main()
    {
        var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (RelaisDecisionWorker.TryRunBundled(args, out var workerCode)) return workerCode;
        if (RelaisLlamaWorker.TryRunBundled(args, out var engineCode)) return engineCode;
        if (RelaisMcpRelay.TryRunBundled(args, out var relayCode)) return relayCode;
        if (UpdateService.TryRunMaintenance(args, out var maintenanceCode)) return maintenanceCode;
        StartupDiagnostics.Start(AppPaths.ApplicationVersion);
        try
        {
            ApplicationConfiguration.Initialize();
            if (!CheckBundle()) return 1;
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            using var instance = new SingleInstanceCoordinator();
            if (!instance.IsPrimary)
            {
                StartupDiagnostics.Step("Rappel de l’instance déjà ouverte");
                if (!instance.ActivateExistingAsync().GetAwaiter().GetResult())
                    MessageBox.Show("GLPI Pilot est déjà ouvert. Retrouvez sa fenêtre dans la barre des tâches ; son démarrage peut encore être en cours.", "GLPI Pilot", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            var deployment = DeploymentConfigurationInitializer.TryInitialize(AppContext.BaseDirectory, AppPaths.DataRoot, AppPaths.ApplicationVersion);
            if (deployment.SeedMessage.Length > 0) StartupDiagnostics.Step(deployment.SeedMessage);
            var prepared = false;
            IReadOnlyList<(string, byte[])> work = [];
            var workRead = false;
            try
            {
                if (WorkspaceBackup.Read(new LibraryPreferencesStore().Load().DatabasePath) is { } content) work = [(StartupBackupService.WorkspaceEntry, content)];
                workRead = true;
            }
            catch (Exception error) { StartupDiagnostics.Step("Interventions non sauvegardées : " + AppPaths.SafeError(error)); }
            try { var restored = StartupBackupService.ApplyRequest(AppPaths.DataRoot, AppPaths.ApplicationVersion, work); if (restored.Length > 0) StartupDiagnostics.Step(restored); }
            catch (Exception error) { StartupDiagnostics.Step("Reprise d’une sauvegarde : " + AppPaths.SafeError(error)); }
            // A copy without the interventions is kept but not complete: the next opening tries again, and the page says so.
            try { var backup = StartupBackupService.Prepare(AppPaths.DataRoot, AppPaths.ApplicationVersion, work); prepared = workRead; StartupDiagnostics.Step(backup.Message); }
            catch (Exception error) { StartupDiagnostics.Step("Sauvegarde préalable : " + AppPaths.SafeError(error)); }
            if (!DeploymentConfigurationInitializer.PreservesSites(AppPaths.DataRoot))
            {
                var sites = SiteReferenceInitializer.TryInitialize(AppContext.BaseDirectory, AppPaths.SettingsFile);
                if (sites.Message.Length > 0) StartupDiagnostics.Step(sites.Message);
            }
            using var window = new MainForm(args, prepared);
            instance.Listen(window.ActivateExisting, error => AppPaths.AppendLog("Activation : " + AppPaths.SafeError(error)));
            Application.ThreadException += (_, eventArgs) =>
            {
                if (!StartupDiagnostics.IsReady) { ReportStartupFailure(eventArgs.Exception); window.Close(); }
                else window.ReportError(eventArgs.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            { if (eventArgs.ExceptionObject is Exception error) StartupDiagnostics.CaptureFailure(StartupDiagnostics.CurrentStage, error); };
            TaskScheduler.UnobservedTaskException += (_, eventArgs) => { AppPaths.AppendLog("Traitement de fond : " + AppPaths.SafeError(eventArgs.Exception) + AppPaths.Origin(eventArgs.Exception)); eventArgs.SetObserved(); };
            StartupDiagnostics.Step("Ouverture de l’hôte Windows et de l’interface WebView2");
            try { Application.Run(window); }
            finally { window.AfterMessageLoop(); }
            StartupDiagnostics.Step("Arrêt de l’application");
            return window.ExitCode;
        }
        catch (Exception error) { ReportStartupFailure(error); return 1; }
    }
    internal static void ReportStartupFailure(Exception error)
    {
        if (Interlocked.Exchange(ref _failureReported, 1) != 0) return;
        StartupDiagnostics.CaptureFailure(StartupDiagnostics.CurrentStage, error);
        try
        {
            MessageBox.Show("GLPI Pilot n’a pas pu ouvrir son interface.\n\n" + AppPaths.SafeError(error) +
                "\n\nRelancez GLPI-Pilot.exe depuis le pack complet, avec son dossier wad.\n\nDiagnostic :\n" + StartupDiagnostics.LogPath,
                "GLPI Pilot — démarrage interrompu", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { /* Keep startup evidence when the desktop is unavailable. */ }
    }
}
