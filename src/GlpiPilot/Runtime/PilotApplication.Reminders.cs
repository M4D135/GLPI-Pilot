using System.Globalization;
using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

/// <summary>Reminders read only what this computer holds. They wait neither for GLPI, nor for a collection or an answer, nor for a form.</summary>
public sealed partial class PilotApplication
{
    private const int ReminderLookbackDays = 7;
    private sealed record ReminderCheck(DateTimeOffset At);
    private readonly SemaphoreSlim _reminderPass = new(1, 1);
    private readonly HashSet<string> _calendarReminderNotified = new(StringComparer.Ordinal);
    private DateTimeOffset? _nextCalendarReminderCheck;

    public async Task RemindAsync(CancellationToken ct = default)
    {
        // The demonstration keeps its own reminders. Moving or clearing the database needs its file closed: the next pass follows.
        if (ConversationOnly || _disposed || SessionLocked || IsTestMode
            || CurrentOperation is "library.settings.save" or "admin.local.reset" or "app.demo" or "records.test.import") return;
        if (!await _reminderPass.WaitAsync(0, ct).ConfigureAwait(false)) return;
        try { using var empty = JsonDocument.Parse("{}"); await RunRemindersAsync(empty.RootElement, ct).ConfigureAwait(false); }
        finally { _reminderPass.Release(); }
    }
    private async Task RunRemindersAsync(JsonElement args, CancellationToken ct)
    {
        try { await _handlers["workplace.reminders.check"](args, ct).ConfigureAwait(false); }
        catch (Exception error) when (error is not OperationCanceledException) { Log("Rappels : " + AppPaths.SafeError(error)); }
        try { await CalendarAutomaticRemindersAsync(ct).ConfigureAwait(false); }
        catch (Exception error) when (error is not OperationCanceledException) { Log("Rappels calendrier : " + AppPaths.SafeError(error)); }
    }
    private async Task CalendarAutomaticRemindersAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (IsSimulationInstance || SessionLocked || string.IsNullOrWhiteSpace(Settings.Dashboard.PersonalTechnician)
            || AutomationPolicy.IsQuiet(Settings.Automation, DateTimeOffset.Now)
            || _nextCalendarReminderCheck is { } next && now < next) return;
        _nextCalendarReminderCheck = now.AddMinutes(1);
        var since = LastReminderCheck(now);
        var entries = await ReminderEntriesAsync(since, now, ct).ConfigureAwait(false);
        var due = entries.Where(value => IsReminderDue(value, now)).ToArray();
        var shown = await NotifyRemindersAsync(due, ct).ConfigureAwait(false);
        // Nobody could see these: the application was closed, locked or silent from the reminder to the end of the appointment.
        var missed = entries.Where(value => value.EndUtc <= now && ReminderAt(value) > since && !_calendarReminderNotified.Contains(ReminderKey(value))).ToArray();
        if (missed.Length > 0)
        {
            var titles = string.Join(" · ", missed.Take(3).Select(value => value.Title + " (" + value.StartLocal.Replace('T', ' ') + ")"));
            var told = await Host.NotifyAsync(missed.Length == 1 ? "Rappel manqué" : missed.Length.ToString(CultureInfo.InvariantCulture) + " rappels manqués",
                titles).ConfigureAwait(false);
            shown = shown && told;
            if (told)
            {
                foreach (var value in missed) _calendarReminderNotified.Add(ReminderKey(value));
                Log("RAPPELS · interventions passées sans rappel : " + missed.Length.ToString(CultureInfo.InvariantCulture) + ".");
            }
        }
        Publish("calendar.reminders.due", new { count = due.Length, keys = due.Select(value => value.Key), missed = missed.Length });
        if (shown) DeploymentConfigurationService.AtomicWrite(DataPath("calendar-reminders.json"), JsonSerializer.SerializeToUtf8Bytes(new ReminderCheck(now), Json));
    }
    // Only a pass whose reminders were all shown is remembered: the next one starts again from there, even after a restart.
    private static DateTimeOffset LastReminderCheck(DateTimeOffset now)
    {
        try
        {
            var path = DataPath("calendar-reminders.json");
            var at = File.Exists(path) ? JsonSerializer.Deserialize<ReminderCheck>(File.ReadAllText(path), Json)?.At ?? now : now;
            return at > now ? now : at < now.AddDays(-ReminderLookbackDays) ? now.AddDays(-ReminderLookbackDays) : at;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return now; }
    }
    private static DateTimeOffset ReminderAt(CalendarOccurrence value) => value.StartUtc.AddMinutes(-value.ReminderMinutes!.Value);
    private static string ReminderKey(CalendarOccurrence value) => value.Key + ":" + value.Revision + ":" + value.StartUtc.ToString("O");
    private static bool IsReminderDue(CalendarOccurrence value, DateTimeOffset now) => now >= ReminderAt(value) && now < value.EndUtc;
    private async Task<IReadOnlyList<CalendarOccurrence>> ReminderEntriesAsync(DateTimeOffset since, DateTimeOffset now, CancellationToken ct, bool everyone = false)
    {
        if (!everyone && string.IsNullOrWhiteSpace(Settings.Dashboard.PersonalTechnician)) return Array.Empty<CalendarOccurrence>();
        var range = CalendarRange(JsonSerializer.SerializeToElement(new
        {
            from = since.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to = now.AddDays(32).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        }, Json));
        // A reminder can precede its booking by thirty days. Expand only documents
        // carrying reminders; the background pass does not need
        // the complete ticket catalogue, tour calculations or conflict analysis.
        var entries = (await CalendarDocumentsAsync(range, ct).ConfigureAwait(false)).Select(CalendarWorkspaceDocuments.ReadIntervention)
            .Where(value => value.ReminderMinutes.HasValue || value.Exceptions.Any(exception => exception.Replacement?.ReminderMinutes.HasValue == true)).ToArray();
        return InterventionCalendarService.ExpandDetailed(entries, range.From, range.To, ct).Occurrences
            .Where(value => value.ReminderMinutes.HasValue && value.State is not ("done" or "cancelled")
                && (everyone || value.ParticipantKeys.Contains(Settings.Dashboard.PersonalTechnician, StringComparer.Ordinal))).ToArray();
    }
    private async Task<bool> NotifyRemindersAsync(IReadOnlyList<CalendarOccurrence> due, CancellationToken ct)
    {
        var all = true;
        foreach (var value in due)
        {
            ct.ThrowIfCancellationRequested();
            var key = ReminderKey(value);
            if (_calendarReminderNotified.Contains(key)) continue;
            if (await Host.NotifyAsync("Intervention à préparer", value.Title + " · " + value.StartLocal.Replace('T', ' ')).ConfigureAwait(false)) _calendarReminderNotified.Add(key);
            else all = false;
        }
        if (_calendarReminderNotified.Count > 5000) _calendarReminderNotified.Clear();
        return all;
    }
    private async Task<object?> CalendarRemindersAsync(JsonElement a, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow; var scope = Text(a, "scope", 20, "mine");
        if (scope is not ("mine" or "all")) throw new InvalidDataException("Périmètre des rappels inconnu.");
        var due = (await ReminderEntriesAsync(now, now, ct, scope == "all").ConfigureAwait(false)).Where(value => IsReminderDue(value, now)).ToArray();
        if (Flag(a, "notify") && !IsSimulationInstance)
        {
            await _reminderPass.WaitAsync(ct).ConfigureAwait(false);
            try { await NotifyRemindersAsync(due, ct).ConfigureAwait(false); }
            finally { _reminderPass.Release(); }
        }
        Publish("calendar.reminders.due", new { count = due.Length, keys = due.Select(value => value.Key) });
        return new { items = due, count = due.Length, due = due.Length > 0 };
    }
    // What runs by itself, and why it does not: the page shows this instead of a silence.
    private object[] AutomaticServices()
    {
        LoadLibrarySyncRecord();
        var identity = Settings.Dashboard.PersonalTechnician.Length > 0; var sharing = LibrarySettings.SharingEnabled;
        var schedule = Settings.Automation.ScheduledExtraction;
        static object Service(string label, string state, string detail) => new { label, state, detail };
        return
        [
            Service("Rappels", identity ? "active" : "attention", identity
                ? "Ils sont contrôlés tant que l’application est ouverte, même avec un relevé conservé ou pendant une collecte."
                : "Choisissez votre identité dans le planning pour recevoir les rappels de vos interventions."),
            Service("Partage", !sharing || !LibrarySettings.AutoSync ? "off" : _librarySyncState is "attention" or "offline" or "paused" ? "attention" : "active",
                !sharing ? "Aucun partage n’est activé sur ce poste." : !LibrarySettings.AutoSync ? "Partage à lancer à la main."
                    : _librarySyncLabel + (_librarySyncError.Length > 0 ? ". " + _librarySyncError : "")),
            Service("Collectes programmées", !schedule ? "off" : AutomaticRestorationPending() || !ScheduledSourceReady ? "attention" : "active",
                !schedule ? "Aucune collecte programmée." : AutomaticRestorationPending() ? AutomaticRestorationMessage
                    : IsFileSource ? "Suspendues : un fichier est affiché. Elles reprennent après une collecte GLPI."
                    : !ScheduledSourceReady ? "Suspendues : le relevé conservé vient d’une autre recherche. Elles reprennent après une collecte lancée à la main."
                    : _networkAvailable() ? "Elles partent aux heures choisies." : "En attente du réseau. Elles reprennent seules."),
            Service("Sauvegardes", StartupBackupService.PreviousVersion(AppPaths.DataRoot) == AppPaths.ApplicationVersion ? "active" : "attention",
                StartupBackupService.PreviousVersion(AppPaths.DataRoot) == AppPaths.ApplicationVersion ? "Vos interventions, notes et réglages sont copiés avant chaque nouvelle version."
                    : "La copie faite avant cette version est incomplète. Lancez-la depuis Bibliothèque, Réglages.")
        ];
    }
    // A kept record of the configured search is only an older reading of it: the schedule chosen by the person refreshes it.
    private bool ScheduledSourceReady => !IsFileSource && (!IsCachedSource || CachedSourceIsConfigured());
    private bool CachedSourceIsConfigured()
    {
        // The kept address has lost its query on purpose. The key written with the record still tells which search it answers.
        if (_cachedDocument is not { Metadata.SourceKey: { Length: > 0 } key, Data.Provenance: { } provenance }) return false;
        try
        {
            return key == SnapshotStore.SourceKey(new ExtractionResult { Provenance = new() { SearchVerified = true, RequestedUrl = Settings.PortalUrl, ScopeFingerprint = provenance.ScopeFingerprint } });
        }
        catch (Exception error) when (error is InvalidOperationException or UriFormatException or ArgumentException) { return false; }
    }
}
