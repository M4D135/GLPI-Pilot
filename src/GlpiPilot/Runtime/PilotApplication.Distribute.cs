using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private async Task<object?> DistributeMasterAsync(JsonElement args, CancellationToken ct)
    {
        RequireRelaisPreferences();
        CheckOperatorOperation("relais.agent.master");
        var configured = Flag(args, "configured");
        var includeCache = Flag(args, "includeCache");
        var fields = args.EnumerateObject().Select(p => p.Name).ToArray();
        if (fields.Distinct(StringComparer.Ordinal).Count() != fields.Length ||
            fields.Any(name => name != "configured" && (!configured || name is not ("modelIds" or "defaultModel" or "includeCache" or "confirmCache" or "includePortal" or "revision" or "parts"))))
            throw new InvalidDataException("Options de diffusion non reconnues. Rouvrez les réglages du MasterPack.");
        if (includeCache != Flag(args, "confirmCache"))
            throw new InvalidOperationException("Confirmez que les destinataires peuvent consulter les mêmes tickets et leur historique.");

        var includePortal = Flag(args, "includePortal");
        if (includeCache && !includePortal)
            throw new InvalidOperationException("Pour reprendre le cache privé, la copie doit inclure son portail GLPI.");
        var revision = Revision;
        string[]? ids = null;
        string? primary = null;
        var parts = Array.Empty<string>();
        if (configured)
        {
            CheckRevision(args);
            if (!args.TryGetProperty("modelIds", out var choices) || choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0 || choices.GetArrayLength() > RelaisModelCatalog.ChatIds.Length ||
                choices.EnumerateArray().Any(id => id.ValueKind != JsonValueKind.String))
                throw new InvalidDataException("Choisissez au moins un modèle de conversation installé.");
            ids = choices.EnumerateArray().Select(id => id.GetString()!).ToArray();
            parts = DistributionChoice(args);
            primary = Text(args, "defaultModel", 80);
            if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length || !ids.Contains(primary, StringComparer.Ordinal))
                throw new InvalidDataException("Choisissez le modèle par défaut parmi les modèles sélectionnés, sans doublons.");
            if (ids.Any(id => !RelaisModelCatalog.IsCurrent(id) ||
                RelaisModelCatalog.WeightsPath(RelaisModelCatalog.PackDirectory, RelaisModelCatalog.Language(id)) is null))
                throw new InvalidOperationException("Un modèle choisi est absent ou incomplet. Actualisez la liste des modèles installés.");
        }

        if (includeCache && (!RelaisOnline || !HistoryLive()))
            throw new InvalidOperationException("Ouvrez une session GLPI en direct avant de copier l’historique.");
        var portal = includePortal ? ObjectIdentity.Installation(Settings.PortalUrl) : "";
        var source = includeCache ? TicketSearchIndexSourceKey() : "";
        void CheckContext(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            RequireRelaisPreferences();
            CheckOperatorOperation("relais.agent.master");
            if ((configured && revision != Revision) || (includePortal && portal != ObjectIdentity.Installation(Settings.PortalUrl)) ||
                (includeCache && (!RelaisOnline || !HistoryLive() || TicketSearchIndexSourceKey() != source)))
                throw new InvalidOperationException("Le contexte de diffusion a changé. Vérifiez la source et relancez la copie.");
        }

        var parent = await Host.PickFolderAsync(includeCache
            ? "Données privées GLPI · choisissez un dossier réservé aux destinataires autorisés"
            : "Créer le MasterPack sans données de tickets");
        if (parent is null) return new { cancelled = true };
        CheckContext(ct);
        var titleCount = 0;
        var cacheCount = 0;
        var passageCount = 0;
        void Report(string phase, long done = 0, long total = 0)
        {
            if (configured) Publish("relais.agent.master.progress", new { phase, done, total });
        }
        async Task Configure(string staging, CancellationToken token)
        {
            CheckContext(token);
            Report("settings");
            WriteDistributionDefaults(staging, primary!, portal, parts);
            CheckContext(token);
            if (includeCache)
            {
                Report("history");
                (titleCount, cacheCount, passageCount) = await ExportHistoryPackAsync(staging, token);
                CheckContext(token);
            }
            var directory = UpdateService.Combine(staging, "distribution");
            Directory.CreateDirectory(directory);
            var privateNotice = includeCache
                ? $"""
                  Données privées · {titleCount:N0} titres, {cacheCount:N0} fiches GLPI et {passageCount:N0} passages BGE.
                  Les vecteurs compatibles sont repris après vérification des passages.
                  Le poste destinataire prépare les passages manquants en arrière-plan.
                  Réservez ce dossier aux destinataires autorisés à consulter l’ensemble de ces données.
                  Les données ne sont pas chiffrées. Ne les déposez jamais sur un espace public.
                  Le cache fourni peut être partiel.
                  Si l’Accueil demande une autorisation, choisissez « Utiliser le cache fourni »
                  uniquement si vous avez accès au même périmètre. Sinon choisissez « Partir de GLPI ».
                  """
                : "Ce dossier ne contient aucun cache de tickets GLPI.";
            var connection = includePortal
                ? "L’adresse du portail est incluse. Ouvrez votre propre session GLPI."
                : "Configurez votre portail GLPI dans Données puis ouvrez votre propre session.";
            var inventory = string.Join(Environment.NewLine, ids!.Select(id => "• " + RelaisModelCatalog.Language(id).Name));
            var guide = $"""
                GLPI-Pilot {AppPaths.ApplicationVersion} · Windows x64
                {privateNotice}

                Copiez le dossier entier sur un disque local et ouvrez GLPI-Pilot.exe.
                Modèle par défaut de la copie · {RelaisModelCatalog.Language(primary!).Name}.
                Modèles fournis
                {inventory}

                Un profil neuf reçoit la configuration du pack. Avec un profil existant,
                examinez la configuration proposée avant de remplacer vos réglages.
                {connection}
                {DistributionContents(parts)}
                Les comptes, filtres personnels et conversations sont exclus.
                Gardez l’application ouverte pendant
                la synchronisation. Suivez les titres et les fiches dans Accueil.
                Les filtres du tableau sont indépendants du périmètre de l’Assistant.
                """;
            DeploymentConfigurationService.AtomicWrite(UpdateService.Combine(directory, "LISEZ-MOI.txt"),
                System.Text.Encoding.UTF8.GetBytes(guide));
            CheckContext(token);
        }

        return await TransferModelsAsync(ct, async (token, progress) =>
        {
            if (configured) progress.Report(0);
            var result = await Task.Run(() => RelaisModelCatalog.ExportMasterAsync(parent, token, progress,
                ids, primary, configured ? Configure : null, privateCache: includeCache, report: Report, beforePublish: CheckContext), token);
            return new { cancelled = false, name = result.Name, modelCount = result.ModelCount, bytes = result.Bytes, titleCount, cacheCount, passageCount };
        });
    }

    private void WriteDistributionDefaults(string staging, string primary, string portal, string[] parts)
    {
        // Start from a clean configuration. Saved searches, ticket selectors, window
        // coordinates, personal dashboards and arbitrary free text can identify a user.
        var current = Settings;
        var ui = current.Interface;
        var dashboard = current.Dashboard;
        var details = current.TicketDetails;
        var portable = new AppSettings
        {
            PortalUrl = portal.Length == 0 ? "" : portal + "/front/ticket.php",
            Automation = new()
            {
                CollectOnStartup = portal.Length != 0 && current.Automation.CollectOnStartup,
                AutomaticPaginationFallback = current.Automation.AutomaticPaginationFallback,
                ResumeAfterReconnect = current.Automation.ResumeAfterReconnect,
                SsoRememberMe = current.Automation.SsoRememberMe,
                SsoProfileMenuNavigation = current.Automation.SsoProfileMenuNavigation,
                SsoAutomationMaxActions = current.Automation.SsoAutomationMaxActions
            },
            BrowserChannel = current.BrowserChannel, AutoMode = current.AutoMode, ColumnPreparationMode = current.ColumnPreparationMode,
            TimeoutSeconds = current.TimeoutSeconds, DownloadTimeoutSeconds = current.DownloadTimeoutSeconds,
            ListTimeoutSeconds = current.ListTimeoutSeconds, DetailTimeoutSeconds = current.DetailTimeoutSeconds,
            ReconnectAttempts = current.ReconnectAttempts, ResumePagination = current.ResumePagination,
            CheckpointMaximumAgeMinutes = current.CheckpointMaximumAgeMinutes, MinimumFreeSpaceMb = current.MinimumFreeSpaceMb,
            MaxPages = current.MaxPages, MaxRows = current.MaxRows, AutoSaveXlsx = current.AutoSaveXlsx,
            History = current.History.Copy(), Theme = current.Theme, InterfaceZoomPercent = current.InterfaceZoomPercent,
            TicketDetails = new()
            {
                AutoLoadOnSelection = details.AutoLoadOnSelection, IncludeAutoDetected = details.IncludeAutoDetected,
                AutoReadTreatment = details.AutoReadTreatment, MaxRowsPerSection = details.MaxRowsPerSection
            },
            Interface = new()
            {
                Density = ui.Density, FollowWindowsTheme = ui.FollowWindowsTheme, Accent = ui.Accent,
                HighContrast = ui.HighContrast, ReduceMotion = ui.ReduceMotion, FollowWindowsMotion = ui.FollowWindowsMotion,
                FocusMode = ui.FocusMode, ColorVision = ui.ColorVision, FrozenColumns = ui.FrozenColumns,
                NavigationDefaultsVersion = ui.NavigationDefaultsVersion, NavigationCollapsed = ui.NavigationCollapsed,
                NavigationOrder = [.. ui.NavigationOrder], PinnedNavigation = [.. ui.PinnedNavigation], HiddenNavigation = [.. ui.HiddenNavigation]
            },
            Dashboard = new()
            {
                StaleDays = dashboard.StaleDays, OldDays = dashboard.OldDays, DueSoonHours = dashboard.DueSoonHours,
                DateCulture = dashboard.DateCulture, NumberCulture = dashboard.NumberCulture, SourceTimeZone = dashboard.SourceTimeZone,
                DueHorizonHours = [.. dashboard.DueHorizonHours], SatisfactionScale = dashboard.SatisfactionScale,
                AssignmentCountingMode = dashboard.AssignmentCountingMode, HistoryCadenceHours = dashboard.HistoryCadenceHours
            }
        };
        IncludeSettings(portable, parts);
        portable.Normalize();
        // Capture expects a profile root for its auxiliary option files. A fresh,
        // nonexistent path yields validated defaults without reading the user's data.
        var configuration = DeploymentConfigurationService.Capture(portable, Path.Combine(staging, Guid.NewGuid().ToString("N")));
        var library = new LibraryPreferences
        {
            LocalFolder = "${GLPI_DATA_ROOT}/Library", SourceTimeZone = LibrarySettings.SourceTimeZone,
            SourceDateOrder = LibrarySettings.SourceDateOrder
        };
        IncludeFolders(configuration, library, parts);
        configuration.Library = DeploymentConfigurationService.WithoutSecrets(library, ["ProtectedPassword", "PasswordBinding"]);
        var assistant = AnalyticsAssistantStorage().Load();
        configuration.Assistant = DeploymentConfigurationService.WithoutSecrets(new LanguageAssistantSettings
        {
            Model = primary, MaximumTickets = assistant.MaximumTickets, TimeoutSeconds = assistant.TimeoutSeconds
        }, ["ProtectedApiKey", "KeyEndpoint"]);
        var path = DeploymentConfigurationInitializer.DefaultPath(staging);
        var bytes = DeploymentConfigurationService.Serialize(configuration);
        DeploymentConfigurationService.AtomicWrite(path, bytes);
        // Use the same parser as first launch before publishing the staging directory.
        var receipt = DeploymentConfigurationService.Read(path, AppPaths.DataRoot);
        if (receipt.Sha256 != DeploymentConfigurationService.Digest(bytes) ||
            receipt.Configuration.Settings.PortalUrl != portable.PortalUrl || receipt.Configuration.Settings.Sources.Count != 0 ||
            receipt.Configuration.Assistant.GetProperty(nameof(LanguageAssistantSettings.Model)).GetString() != primary)
            throw new InvalidDataException("Les réglages du MasterPack ont changé pendant leur vérification.");
    }
}
