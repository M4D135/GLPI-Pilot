using System.Globalization;
using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private sealed record WorkDayRow(PersonalTicket Personal, int? RowIndex, string Status, string City, string Due, bool? Active, bool InSource, bool Mine, int? Priority);
    private sealed record WorkProjection(TechnicianWorkloadSnapshot? Workload, IReadOnlyList<WorkDayRow> Day, IReadOnlyList<DispatchTicket> Dispatch);
    private TechnicianWorkloadSnapshot? _workplaceWorkload;
    private string _workplaceWorkloadStamp = "";
    private void RegisterWorkplaceDay()
    {
        Register("workplace.day.get", (a, ct) => Task.FromResult<object?>(WorkDay(a, ct)));
        Register("workplace.day.handover", WorkHandover);
        Register("workplace.day.outages", (a, ct) => Task.FromResult<object?>(WorkPossibleOutages(a, ct)));
        Register("workplace.overview", (a, ct) => Task.FromResult<object?>(WorkOverview(a, ct)));
        Register("workplace.overview.rows", (a, ct) => Task.FromResult<object?>(WorkOverviewRows(a)));
        Register("workplace.scope", (a, ct) => Task.FromResult<object?>(WorkScopeChoices(ct)));
        Register("workplace.reminders.check", WorkCheckRemindersAsync);
    }
    private TechnicianWorkloadSnapshot WorkWorkload(CancellationToken ct)
    {
        var settings = EffectiveSettings; var stamp = Revision + "\n" + SnapshotStore.RulesFingerprint(settings) + (IsHistorical ? "" : "\n" + DateTimeOffset.Now.ToUnixTimeSeconds() / 60);
        if (_workplaceWorkload is not null && _workplaceWorkloadStamp == stamp) return _workplaceWorkload;
        var data = RequireResult(); var calculated = TechnicianWorkloadService.Calculate(data, settings.Dashboard, referenceTime: IsHistorical ? data.ExtractedAt : DateTimeOffset.Now, ct: ct);
        _workplaceWorkload = calculated; _workplaceWorkloadStamp = stamp; return calculated;
    }
    private WorkProjection WorkBuildProjection(CancellationToken ct)
    {
        var document = WorkDocument(); var saved = document.Tickets.ToDictionary(p => p.Key, StringComparer.Ordinal);
        if (Result is null) return new(null, saved.Values.Select(p => new WorkDayRow(p, null, "État non vérifié", "", "", null, false, false, null)).ToArray(), Array.Empty<DispatchTicket>());
        var source = RequireResult(); var settings = EffectiveSettings; var workload = WorkWorkload(ct);
        var personalKey = TechnicianDashboardService.IdentityKey(Settings.Dashboard.PersonalTechnician);
        var mine = workload.Roster.Technicians.FirstOrDefault(t => t.Key == personalKey)?.Rows.ToHashSet() ?? new();
        var owners = new Dictionary<int, List<string>>();
        foreach (var t in workload.Technicians) foreach (var index in t.Rows) { if (!owners.TryGetValue(index, out var list)) owners[index] = list = new(); list.Add(t.Key); }
        var locations = HistoricalDocument?.LocationEvidence?.ToReport(source) ?? Locations;
        var cities = locations is not null && ReferenceEquals(locations.Data, source) ? locations.Matches.Where(m => m.CityName is not null).GroupBy(m => m.RowIndex).ToDictionary(g => g.Key, g => g.First().CityName!) : new Dictionary<int, string>();
        string Cell(int index, string role)
        {
            if (workload.Global.Column(role)?.Index is not int col || col >= source.Rows[index].Length) return "";
            var value = DashboardService.NormalizeValue(source.Rows[index][col], role, source.Headers[col], settings.Dashboard);
            return role == "due" && DashboardService.TrySourceDate(value, settings.Dashboard, source.ExtractedAt.Offset, out var date)
                ? new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Unspecified), source.ExtractedAt.Offset).ToString("O", CultureInfo.InvariantCulture) : value;
        }
        var day = new Dictionary<string, WorkDayRow>(StringComparer.Ordinal); var dispatch = new Dictionary<string, DispatchTicket>(StringComparer.Ordinal); var seen = new HashSet<string>(StringComparer.Ordinal); var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < source.Rows.Count; i++)
        {
            if ((i & 127) == 0) ct.ThrowIfCancellationRequested(); TicketReference reference;
            try { reference = IsSimulationInstance ? SimulationReference(i) : TicketReferenceResolver.Resolve(source, source.Rows[i], settings); } catch (InvalidOperationException) { continue; }
            var key = WorkplaceStore.TicketKey(reference);
            if (!seen.Add(key)) { ambiguous.Add(key); day.Remove(key); dispatch.Remove(key); continue; }
            var status = Cell(i, "status"); var code = DashboardService.Status(status); var title = WorkplaceStore.DisplayTitle(Cell(i, "title"));
            var personal = saved.GetValueOrDefault(key) ?? new PersonalTicket { Key = key, Id = reference.Id, Url = reference.Url, Title = title };
            var city = cities.GetValueOrDefault(i, Cell(i, "location"));
            if (mine.Contains(i) || saved.ContainsKey(key)) day[key] = new(personal, i, status, city, Cell(i, "due"), code == 0 ? null : code is >= 1 and <= 4, true, mine.Contains(i), DashboardService.Priority(Cell(i, "priority")));
            if (code < 5) dispatch[key] = new(key, reference.Id, title, city, Cell(i, "category"), owners.GetValueOrDefault(i)?.ToArray() ?? Array.Empty<string>(), i, code is >= 1 and <= 4);
        }
        foreach (var p in saved.Values) day.TryAdd(p.Key, new(p, null, ambiguous.Contains(p.Key) ? "Identité ambiguë dans le relevé" : "État non vérifié", "", "", null, false, false, null));
        return new(workload, day.Values.ToArray(), dispatch.Values.ToArray());
    }
    private object WorkPossibleOutages(JsonElement a, CancellationToken ct)
    {
        CheckRevision(a);
        var source = RequireResult(); var settings = EffectiveSettings.Dashboard;
        var projection = WorkBuildProjection(ct); var report = projection.Workload?.Global;
        int? Unique(params string[] labels)
        {
            var matches = source.Headers.Select((h, i) => (h, i)).Where(x => labels.Contains(DashboardService.Normalize(x.h))).ToArray();
            return matches.Length == 1 ? matches[0].i : null;
        }
        var serviceCol = Unique("service", "service concerne", "service impacte", "service affecte", "affected service", "business service");
        var siteCol = Unique("site", "site concerne") ?? report?.Column("location")?.Index;
        if (serviceCol is null || report?.Column("created")?.Index is not int created)
            return new { message = "Un service explicite et une date d’ouverture identifiables sont nécessaires. Aucun regroupement déduit des seuls titres." };
        var day = source.ExtractedAt.Date;
        var descriptionCol = report?.Column("description")?.Index;
        var entries = new List<(DispatchTicket Ticket, DateTime At, bool Timed, string Service, string Site, string[] Symptoms)>();
        static string[] Symptoms(string text)
        {
            var words = DashboardService.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var clues = new HashSet<string>();
            foreach (var word in words)
            {
                var symptom = word switch
                {
                    "lent" or "lente" or "lenteurs" or "lenteur" or "ralenti" or "ralentissement" or "ralentissements" or "rame" => "Lenteurs",
                    "inaccessible" or "indisponible" or "panne" or "coupe" or "coupure" or "coupures" or "injoignable" or "indisponibilite" => "Indisponibilité",
                    "deconnexion" or "deconnecte" or "deconnexions" or "instable" or "intermittent" => "Déconnexions",
                    "authentification" or "login" or "identification" or "identifiants" or "password" => "Authentification",
                    "impression" or "imprime" or "imprimer" => "Impression",
                    "plantage" or "plante" or "crash" or "fige" or "freeze" => "Blocage de l’application",
                    "403" or "404" or "500" or "502" or "503" or "504" => "Erreur " + word,
                    _ => ""
                };
                if (symptom.Length > 0) clues.Add(symptom);
            }
            return clues.ToArray();
        }
        static bool Missing(string text) => DashboardService.Normalize(text) is "" or "0" or "aucun" or "aucune" or "none" or "null" or "inconnu" or "non renseigne" or "n a" or "n d";
        foreach (var ticket in projection.Dispatch)
        {
            ct.ThrowIfCancellationRequested();
            var row = source.Rows[ticket.SourceIndex];
            string Cell(int? index) => index is int i && i >= 0 && i < row.Length ? row[i].Trim() : "";
            var raw = Cell(created); var service = Cell(serviceCol); var site = Cell(siteCol);
            if (Missing(service) || !DashboardService.TrySourceDate(raw, settings, source.ExtractedAt.Offset, out var at) || at.Date != day) continue;
            var timed = System.Text.RegularExpressions.Regex.IsMatch(raw, @"\d{1,2}:\d{2}");
            entries.Add((ticket, at, timed, service, Missing(site) ? "" : site, Symptoms(ticket.Title + " " + WorkClip(Cell(descriptionCol), 2000))));
        }
        var groups = new List<object>();
        foreach (var cluster in entries.GroupBy(x => (DashboardService.Normalize(x.Service), DashboardService.Normalize(x.Site), x.Timed)))
        {
            var sorted = cluster.OrderBy(x => x.At).ToArray();
            for (var start = 0; start + 2 < sorted.Length;)
            {
                var first = sorted[start]; var end = start + 1;
                while (end < sorted.Length && (!first.Timed || sorted[end].At - first.At <= TimeSpan.FromMinutes(60))) end++;
                if (end - start < 3) { start++; continue; }
                var related = sorted[start..end];
                var terms = related.SelectMany(x => DashboardService.Normalize(x.Ticket.Title).Split(' ')
                    .Where(w => w.Length >= 4 && w is not ("avec" or "dans" or "pour" or "plus" or "depuis" or "probleme" or "demande" or "ticket")).Distinct())
                    .GroupBy(word => word).Where(g => g.Count() >= 3).OrderByDescending(g => g.Count()).Take(6).Select(g => g.Key).ToArray();
                var symptoms = related.SelectMany(x => x.Symptoms.Select(s => (Symptom: s, x.Ticket.Id)))
                    .GroupBy(x => x.Symptom).Where(g => g.Count() >= 3).OrderByDescending(g => g.Count())
                    .Select(g => new { label = g.Key, ids = g.Select(x => x.Id).ToArray() }).ToArray();
                groups.Add(new { first.Service, first.Site, first.Timed, terms, symptoms,
                    range = first.Timed ? first.At.ToString("HH:mm") + " – " + related[^1].At.ToString("HH:mm") : "Heure non renseignée, journée entière",
                    tickets = related.Select(x => new { x.Ticket.Id, title = WorkClip(x.Ticket.Title, 220), rowIndex = x.Ticket.SourceIndex,
                        time = x.Timed ? x.At.ToString("HH:mm") : "" }).ToArray() });
                start = end;
            }
        }
        return new { groups, revision = Revision, day = day.ToString("dd/MM/yyyy"), source.Complete };
    }

    private static string WaitingAuthor(string value)
    {
        var normalized = DashboardService.Normalize(value);
        return normalized.Length == 0 ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized)));
    }

    private static WaitingEvidence? LastWaitingAction(TicketDetailResult detail)
    {
        var timeline = detail.Sections.Where(s => s.Kind == "timeline").ToArray();
        if (timeline.Any(s => !s.Data.Complete)) return null;
        var events = timeline.SelectMany(s => s.Data.Rows).Where(r => r.Length >= 4)
            .Select(r => (Row: r, Dated: TicketReadingService.TryDate(r[1], out var d), Date: d)).OrderByDescending(e => e.Date).ToArray();
        if (events.Any(e => !e.Dated) || events.Length > 1 && events[0].Date == events[1].Date) return null;
        var observed = detail.ObservedItems.Where(i => i.Kind is "followup" or "task" or "solution")
            .Select(i => (Item: i, Dated: TicketReadingService.TryDate(i.Date, out var d), Date: d)).OrderByDescending(e => e.Date).ToArray();
        if (observed.Any(e => !e.Dated) || observed.Length > 1 && observed[0].Date == observed[1].Date) return null;
        if (observed.Length == 0 && events.Length == 0) return null;
        var useNative = observed.Length > 0 && (events.Length == 0 || observed[0].Date >= events[0].Date);
        var useRow = events.Length > 0 && (!useNative || observed[0].Date == events[0].Date);
        if (useNative && observed[0].Item.Kind != "followup"
            || useRow && !TicketReadingService.Contains(events[0].Row[0], "suivi") && !TicketReadingService.Contains(events[0].Row[0], "followup")) return null;
        var native = useNative ? observed[0].Item : null;
        var role = DashboardService.Normalize(native?.AuthorRole ?? "") switch
        {
            "requester" or "demandeur" => "requester", "technician" or "technicien" => "team",
            "supplier" or "fournisseur" => "supplier", _ => ""
        };
        var author = WaitingAuthor(native?.Author ?? "");
        var other = useRow ? WaitingAuthor(events[0].Row[2]) : "";
        if (other.Length > 0 && author.Length > 0 && other != author) return null;
        var text = DashboardService.Normalize(useRow ? events[0].Row[3] : native?.Title ?? "");
        var action = text.Contains("attente du fournisseur") || text.Contains("attente de la reponse du fournisseur") || text.Contains("attente retour fournisseur") ? "supplier"
            : text.Contains("attente du demandeur") || text.Contains("attente de votre reponse") || text.Contains("attente retour demandeur") ? "requester"
            : text.Contains("a traiter en interne") || text.Contains("attente de notre equipe") ? "team" : "unknown";
        return new(useNative ? observed[0].Date : events[0].Date, role, author.Length > 0 ? author : other, action);
    }

    private async Task<object?> WorkHandover(JsonElement a, CancellationToken ct)
    {
        CheckRevision(a);
        var source = RequireResult(); var projection = WorkBuildProjection(ct);
        var now = DateTimeOffset.Now; var end = now.AddHours(Number(a, "hours", 12, 1, 72));
        var rows = projection.Day.Where(r => r.InSource && r.Active == true).ToArray();
        if (a.TryGetProperty("waitingFor", out _))
        {
            var value = Text(a, "waitingFor", 20);
            if (value is not ("" or "unknown" or "team" or "requester" or "supplier")) throw new InvalidDataException("Attente inconnue.");
            var key = Text(a, "ticketKey", 2048);
            var ticket = rows.SingleOrDefault(r => r.Personal.Key == key)?.Personal ?? throw new InvalidOperationException("Ticket absent de la relève.");
            var doc = WorkDocument().Copy();
            var saved = WorkplaceStore.Remember(doc, new(ticket.Id, ticket.Url), ticket.Title, open: false);
            saved.WaitingFor = value; saved.WaitingCorrectedAt = value.Length == 0 ? null : DateTime.Now;
            WorkSave(doc);
            return new { saved = true };
        }
        var requester = projection.Workload?.Global.Column("requester")?.Index;
        var assignee = projection.Workload?.Global.Column("assignee")?.Index;
        var updated = projection.Workload?.Global.Column("updated")?.Index;
        var actions = new Dictionary<string, (DateTimeOffset Read, WaitingEvidence? Action)>();
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!IsFileSource && !IsSimulationInstance && !IsHistorical)
        {
            foreach (var row in rows)
            {
                var p = row.Personal;
                try { keys[p.Key] = TicketLibraryRules.Key(new(p.Id, p.Url)); }
                catch (InvalidDataException) { }
            }
            try
            {
                if (keys.Count > 0 && WorkExistingLibrary() is { } library)
                    actions = await library.LastWaitingActionsAsync(keys.Values.Distinct().ToArray(), LastWaitingAction, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (WorkCacheUnavailable(ex)) { /* Personal evidence stays usable. */ }
            CheckRevision(a);
        }
        (string Owner, DateTime? At, string Basis) Infer(WorkDayRow row)
        {
            var p = row.Personal;
            if (row.RowIndex is not int index) return ("unknown", null, "");
            var read = p.LastReadAt;
            var evidence = p.LatestAction;
            if (_workplaceDetails.TryGetValue(p.Key, out var detail) && !_workplaceLibraryReads.ContainsKey(p.Key)
                && (!read.HasValue || detail.ReadAt >= read.Value))
            { evidence = LastWaitingAction(detail); read = detail.ReadAt; }
            if (keys.TryGetValue(p.Key, out var key) && actions.TryGetValue(key, out var local) && (!read.HasValue || local.Read >= read.Value))
            { evidence = local.Action; read = local.Read; }
            if (evidence is null || read is null) return ("unknown", null, "Dernière action non établie");
            if (updated is int u && u < source.Rows[index].Length && DashboardService.TrySourceDate(source.Rows[index][u],
                EffectiveSettings.Dashboard, source.ExtractedAt.Offset, out var modified) && modified > read.Value.ToOffset(source.ExtractedAt.Offset).DateTime)
                return ("unknown", null, "Fiche modifiée depuis la dernière lecture");
            bool Matches(int? column) => evidence.AuthorFingerprint.Length > 0 && column is int c && source.Rows[index].Length > c
                && WaitingAuthor(source.Rows[index][c]) == evidence.AuthorFingerprint;
            var role = evidence.Role;
            if (role.Length == 0 && Matches(requester) != Matches(assignee)) role = Matches(requester) ? "requester" : "team";
            var basis = evidence.Role.Length > 0 ? "Rôle du dernier suivi" : role.Length > 0 ? "Auteur rapproché du relevé" : "Auteur non identifié";
            return (role is "requester" or "supplier" ? "team" : role == "team" ? evidence.Action : "unknown", evidence.At, basis);
        }
        var items = rows.Select(r => {
            var p = r.Personal;
            DateTimeOffset? due = DateTimeOffset.TryParseExact(r.Due, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                && parsed <= end ? parsed : null;
            var waiting = DashboardService.Status(r.Status) == 4;
            var noNext = !p.Checklist.Any(i => !i.Done) && !(p.ReminderAt >= now) && !(p.SnoozedUntil > now);
            var inferred = Infer(r);
            var newer = p.WaitingCorrectedAt.HasValue && inferred.At > p.WaitingCorrectedAt;
            return new { ticketKey = p.Key, p.Id, p.Title, due, waiting, noNext, inferred = inferred.Owner,
                inferred.At, inferred.Basis, WaitingFor = newer ? "" : p.WaitingFor };
        }).OrderByDescending(r => (r.WaitingFor.Length > 0 ? r.WaitingFor : r.inferred) == "team")
            .ThenBy(r => r.due ?? DateTimeOffset.MaxValue).ToArray();
        return new { items, end, now, source.ExtractedAt };
    }

    private object WorkDay(JsonElement a, CancellationToken ct)
    {
        var projection = WorkBuildProjection(ct); var doc = WorkDocument(); var now = DateTimeOffset.Now;
        var scope = Number(a, "scope", doc.DayScope, 0, 6); var search = Text(a, "search", 300, doc.DaySearch);
        var page = Number(a, "page", 0, 0, 100000); var size = Number(a, "pageSize", 50, 1, 100);
        var saved = doc.Tickets.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
#if GLPI_PILOT_RUST
        var selected = RustDesktop.Day(projection.Day,
            row => RustDesktop.DayFacts.From(row.Personal, row.Mine, row.Active, saved.Contains(row.Personal.Key)), scope, now, ct);
#else
        bool Due(PersonalTicket p) => p.ReminderAt <= now && (!p.ReminderAcknowledgedAt.HasValue || p.ReminderAcknowledgedAt < p.ReminderAt) && !(p.SnoozedUntil > now);
        var selected = projection.Day.Where(row => scope switch
        {
            1 => row.Mine, 2 => row.Personal.QueueOrder.HasValue, 3 => row.Personal.Pinned, 4 => Due(row.Personal),
            5 => row.Personal.SnoozedUntil > now, 6 => saved.Contains(row.Personal.Key),
            _ => !(row.Personal.SnoozedUntil > now) && (row.Personal.QueueOrder.HasValue || Due(row.Personal) || row.Mine && row.Active != false || row.Personal.Pinned)
        }).Select(row => (Row: row, Due: Due(row.Personal)));
#endif
        bool Matches(WorkDayRow row) => search.Length == 0 || TicketReadingService.Contains(row.Personal.Id + " " + row.Personal.Title + " " + row.City + " " + row.Personal.Notes, search);
        var filtered = selected.Where(entry => Matches(entry.Row)).OrderBy(entry => entry.Row.Personal.QueueOrder ?? int.MaxValue)
            .ThenByDescending(entry => entry.Due).ThenByDescending(entry => entry.Row.Personal.Pinned).ThenBy(entry => entry.Row.Personal.Id).ToArray();
        object View((WorkDayRow Row, bool Due) entry)
        {
            var row = entry.Row;
            return new { ticketKey = row.Personal.Key, row.RowIndex, id = row.Personal.Id, title = row.Personal.Title,
                row.Status, row.City, row.Due, row.Active, row.InSource, row.Mine, row.Priority, row.Personal.QueueOrder,
                row.Personal.Pinned, row.Personal.ReminderAt, row.Personal.SnoozedUntil, reminderDue = entry.Due, saved = saved.Contains(row.Personal.Key) };
        }
        var personalKey = TechnicianDashboardService.IdentityKey(Settings.Dashboard.PersonalTechnician); var source = Result;
        var sourceKey = source?.Provenance is { SearchVerified: true, ScopeVerified: true } ? SnapshotStore.SourceKey(source) : "";
        var baselineScope = sourceKey.Length == 0 || source is null ? "" : TicketActionService.Hash(sourceKey + "\n" + personalKey + "\n" + SnapshotStore.SchemaFingerprint(source.Headers) + "\n" + SnapshotStore.RulesFingerprint(EffectiveSettings));
        var observations = projection.Day.Where(row => row.InSource).Take(5000).Select(row => new PersonalDayObservation(row.Personal.Key, row.Personal.Id, row.Personal.Title, row.Status, row.Due, row.Mine, row.Priority)).ToArray();
        var briefing = TicketDailyBriefing.Build(_workplacePrevious.DayBaseline, _workplacePrevious.DayBaselineScope,
            _workplacePrevious.DayBaselineAt, observations, baselineScope, _workplacePrevious.LastSessionStartedAt,
            source?.ExtractedAt, now, source?.Complete ?? false
#if GLPI_PILOT_RUST
            , RustDesktop.Briefing
#endif
        );
        var stamp = baselineScope + "|" + source?.ExtractedAt.ToUnixTimeMilliseconds();
        if (!IsHistorical && baselineScope.Length > 0 && stamp != _workplaceBriefingStamp)
        { var changed = doc.Copy(); changed.DayBaseline = observations.ToList(); changed.DayBaselineScope = baselineScope; changed.DayBaselineAt = source?.ExtractedAt; WorkSave(changed); _workplaceBriefingStamp = stamp; }
        var tours = ScheduledTourStore.Load(DataPath("scheduled-tours.json")).ForDate(DateOnly.FromDateTime(WorkDate(a, "date", DateTime.Today))).Where(t => personalKey.Length == 0 || t.TechnicianKey.Length == 0 || t.TechnicianKey == personalKey).ToArray();
        return new
        {
            revision = Revision, scope, search, page, pageSize = size, total = filtered.Length, sourceDate = source?.ExtractedAt, complete = source?.Complete ?? false,
            personalTechnician = personalKey, personalName = projection.Workload?.Technicians.FirstOrDefault(t => t.Key == personalKey)?.Name ?? "",
            rows = filtered.Skip(page * size).Take(size).Select(View).ToArray(),
            briefing, tours, templates = doc.ChecklistTemplates, doc.DesktopReminders
        };
    }
    private async Task<object?> WorkCheckRemindersAsync(JsonElement a, CancellationToken ct)
    {
        // This may run beside an operation: only an operation opens and keeps the shared document.
        var doc = _workplaceDocument ?? WorkplaceStore.Load(DataPath("workplace.json")); var now = DateTimeOffset.Now;
#if GLPI_PILOT_RUST
        var due = RustDesktop.Day(doc.Tickets, p => RustDesktop.DayFacts.From(p), 4, now, ct).Select(entry => entry.Row).ToArray();
#else
        var due = doc.Tickets.Where(p => p.ReminderAt <= now && (!p.ReminderAcknowledgedAt.HasValue || p.ReminderAcknowledgedAt < p.ReminderAt) && !(p.SnoozedUntil > now)).ToArray();
#endif
        Publish("workplace.reminders.due", new { count = due.Length });
        if (!doc.DesktopReminders || !NotificationPolicy.CanNotify()) return new { count = due.Length, notified = false, deferred = true };
        var pending = due.Where(p => !_workplaceNotified.TryGetValue(p.Key, out var at) || at < p.ReminderAt).ToArray();
        if (pending.Length == 0) return new { count = due.Length, notified = false, deferred = false };
        ct.ThrowIfCancellationRequested();
        var shown = await Host.NotifyAsync("GLPI Pilot · rappels personnels", $"{pending.Length} rappel(s) à traiter dans l’Accueil.");
        if (shown) foreach (var p in pending) _workplaceNotified[p.Key] = now;
        return new { count = due.Length, notified = shown, deferred = !shown };
    }
}
