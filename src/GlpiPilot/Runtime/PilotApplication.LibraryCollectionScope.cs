using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // A preview is tied to the exact loaded inventory and source configuration. A
    // durable run receives its own immutable copy; editing the next draft cannot
    // change the tickets of a paused run.
    private sealed record CollectionScopePreview(string Token, long Revision, string Context,
        ExtractionResult? Source, LibraryCollectionScope Scope, LibraryCollectionPlan? Plan, CollectionQueue[]? Queues = null);
    private CollectionScopePreview? _collectionScopePreview;

    private sealed class CollectionScopeModel
    {
        public LibraryCollectionScope Scope { get; init; } = new() { Enabled = true };
        public LibraryCollectionScopeCatalog? Catalog { get; init; }
        public LibraryCollectionCoverage? Coverage { get; init; }
        public LibraryCollectionPreflight? Preflight { get; init; }
        public object? Inventory { get; init; }
        public bool Available { get; init; }
        public int? GlobalTotal { get; init; }
        public string Message { get; init; } = "";
        public string PreviewToken { get; init; } = "";
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
        public IReadOnlyList<object> Teams { get; init; } = Array.Empty<object>();
        public int QueueCount { get; init; }
        public bool DescriptionAvailable { get; init; }
        public int ShortDescriptions { get; init; }
    }

    private sealed class CollectionQueue
    {
        public required string Dimension { get; init; }
        public required string Label { get; init; }
        public LibraryCollectionCoverage Coverage { get; } = new();
        public int Excluded { get; set; }
        public Dictionary<string, int> Reasons { get; } = new();
        public List<string> Candidates { get; } = new();
    }

    private sealed class CollectionReview(ExtractionResult source, DashboardSettings dashboard)
    {
        private readonly Dictionary<string, DashboardColumn> _columns = DashboardService.ResolveColumns(source.Headers, dashboard).ToDictionary(c => c.Role);
        private readonly Dictionary<string, int> _rows = new(StringComparer.Ordinal);
        private readonly Dictionary<(string, string), CollectionQueue> _queues = new();
        private readonly Dictionary<string, (int Weight, DateTimeOffset Read, DateTimeOffset Modified)> _priority = new(StringComparer.Ordinal);
        public int ShortDescriptions { get; private set; }
        public bool DescriptionAvailable => _columns.GetValueOrDefault("description")?.Index != null;
        public void Select(string id, int row) => _rows[id] = row;
        public IReadOnlyDictionary<string, TicketLibraryStore.CollectionDelay> Deferred { get; set; } = new Dictionary<string, TicketLibraryStore.CollectionDelay>();
        private readonly HashSet<string> _shorter = new(StringComparer.Ordinal);

        public void CompareDescription(TicketLibrarySeed seed, string full)
        {
            if (_columns.GetValueOrDefault("description")?.Index is not int ix) return;
            var id = seed.Ticket.Id;
            var row = source.Rows[_rows[id]];
            if (ix >= row.Length) return;
            var excerpt = DashboardService.Normalize(row[ix]);
            if (excerpt.Length == 0) return;
            var saved = DashboardService.Normalize(full);
            if (saved.Length > excerpt.Length && saved.StartsWith(excerpt, StringComparison.Ordinal)) _shorter.Add(id);
        }

        public void Inspect(TicketLibrarySeed seed, string state, DateTimeOffset? readAt)
        {
            var id = seed.Ticket.Id;
            var row = source.Rows[_rows[id]];
            string Value(string role) => _columns.GetValueOrDefault(role)?.Index is int index && index < row.Length ? row[index] : "";
            var previous = Deferred.GetValueOrDefault(id);
            var excluded = previous?.Excluded == true;
            _priority[id] = CollectionRank(seed, state, readAt, DashboardService.Priority(Value("priority")) ?? 0, previous, source.ExtractedAt);
            void Include(string dimension, string label, bool check = false)
            {
                var key = (dimension, label);
                if (!_queues.TryGetValue(key, out var queue))
                    _queues.Add(key, queue = new() { Dimension = dimension, Label = label.Length > 240 ? label[..240] : label });
                queue.Coverage.Add(state);
                if (!check && state == "complete") return;
                if (previous is not null)
                {
                    var reason = TicketLibraryCaptureMessages.For(previous.Reason);
                    queue.Reasons[reason] = queue.Reasons.GetValueOrDefault(reason) + 1;
                }
                if (excluded) queue.Excluded++;
                else queue.Candidates.Add(id);
            }
            var groups = DashboardService.SplitTechnicianNames(Value("group"), dashboard.MultiValueSeparators);
            foreach (var group in groups.Distinct(StringComparer.OrdinalIgnoreCase).DefaultIfEmpty("Non renseignée")) Include("Équipe", group);
            Include("Statut", DashboardService.StatusLabel(DashboardService.Status(seed.Status)));
            var age = DashboardService.TrySourceDate(Value("created"), dashboard, source.ExtractedAt.Offset, out var created)
                ? (source.ExtractedAt.Date - created.Date).Days : -1;
            Include("Ancienneté", age switch { < 0 => "Date à vérifier", < 8 => "0 à 7 jours", < 31 => "8 à 30 jours", < 91 => "31 à 90 jours", _ => "Plus de 90 jours" });
            var description = Value("description").TrimEnd();
            var suspicion = _shorter.Contains(id) ? "Extrait plus court que le texte de la fiche en bibliothèque"
                : description.EndsWith('…') || description.EndsWith("...", StringComparison.Ordinal)
                || description.EndsWith("[…]", StringComparison.Ordinal) || description.EndsWith("[...]", StringComparison.Ordinal)
                    ? "Points de suspension en fin de texte"
                : description.Length is 100 or 150 or 200 or 250 or 255 or 256 or 500 or 512 or 1000 or 1024 or 2000 or 2048 or 4000 or 4096
                    ? "Longueur compatible avec un plafond d’export, à vérifier" : "";
            if (suspicion.Length > 0) { ShortDescriptions++; Include("Description", suspicion, true); }
        }

        public CollectionQueue[] Order(LibraryCollectionPlan plan)
        {
            plan.Tickets = plan.Tickets.OrderByDescending(s => _priority[s.Ticket.Id].Weight)
                .ThenBy(s => _priority[s.Ticket.Id].Read).ThenByDescending(s => _priority[s.Ticket.Id].Modified).ToList();
            plan.Fingerprint = LibraryCollectionScopePlanner.Fingerprint(plan);
            return _queues.Values.OrderBy(q => q.Dimension == "Équipe" ? 1 : 0).ThenBy(q => q.Coverage.Percent)
                .ThenByDescending(q => q.Coverage.ToRead).ThenBy(q => q.Label).ToArray();
        }
    }

    private static (int Weight, DateTimeOffset Read, DateTimeOffset Modified) CollectionRank(TicketLibrarySeed seed, string state,
        DateTimeOffset? readAt, int priority, TicketLibraryStore.CollectionDelay? deferred, DateTimeOffset now)
    {
        var recent = seed.LastModifiedAt is { } modified && modified <= now && now - modified <= TimeSpan.FromDays(7);
        var weight = (state switch { "complete" => -30, "changed" => 6, "partial" or "missing" => 3, _ => 1 })
            + priority + (recent ? seed.StatusCode is 5 or 6 ? 6 : 2 : 0) + Math.Min(deferred?.Passes ?? 0, 12);
        return (weight, readAt ?? DateTimeOffset.MinValue, seed.LastModifiedAt ?? DateTimeOffset.MinValue);
    }

    private static async Task<List<TicketLibrarySeed>> OrderCollectionAsync(TicketLibraryStore local, List<TicketLibrarySeed> seeds,
        DashboardSettings dashboard, IReadOnlyDictionary<string, TicketLibraryStore.CollectionDelay> delays, CancellationToken ct)
    {
        if (seeds.Count < 2) return seeds;
        var ranks = new Dictionary<string, (int Weight, DateTimeOffset Read, DateTimeOffset Modified)>(StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        var priority = DashboardService.ResolveColumns(seeds[0].IndexHeaders, dashboard).FirstOrDefault(c => c.Role == "priority")?.Index;
        await local.CollectionCoverageAsync(seeds, TicketLibraryAcquisition.ReaderSignature, ct, (seed, state, read) =>
        {
            var business = priority is int i && i < seed.IndexValues.Count ? DashboardService.Priority(seed.IndexValues[i]) ?? 0 : 0;
            ranks[seed.Ticket.Id] = CollectionRank(seed, state, read, business, delays.GetValueOrDefault(seed.Ticket.Id), now);
        }).ConfigureAwait(false);
        return seeds.OrderByDescending(s => ranks[s.Ticket.Id].Weight).ThenBy(s => ranks[s.Ticket.Id].Read)
            .ThenByDescending(s => ranks[s.Ticket.Id].Modified).ToList();
    }

    private object[] CollectionTeams() => BusinessDashboardTemplates.WeatherRules(EffectiveSettings.Dashboard,
        new(Array.Empty<string>(), Array.Empty<string>())).Where(rule => rule.Kind == "team" && rule.Values.Count > 0)
        .Select(rule => (object)new { key = "team:" + rule.Id, label = rule.Label, groups = rule.Values.ToArray() }).ToArray();

    private void RegisterLibraryCollectionScopeOperations()
    {
        Register("library.collection.scope", async (args, ct) =>
        {
            if (IsCachedSource) return await ReadOfflineCollectionAsync(ct).ConfigureAwait(false);
            if (Text(args, "column", 10000).Length > 0)
            {
                if (!HasCollectionInventory(out var message)) throw new InvalidOperationException(message);
                var source = RequireResult(); var settings = EffectiveSettings.Copy();
                var catalog = await Task.Run(() => LibraryCollectionScopePlanner.Catalog(source, settings,
                    Text(args, "column", 10000), Text(args, "search", 2000), Number(args, "limit", 200, 1, 500), ct), ct).ConfigureAwait(false);
                return new CollectionScopeModel { Catalog = catalog, Available = true, Message = message };
            }
            var context = LibraryCaptureContext(Settings, LibrarySettings);
            var state = await TicketLibrary.CollectionStateAsync(context.Fingerprint, ct).ConfigureAwait(false);
            return await CollectionScopeModelAsync(state, context, args, ct).ConfigureAwait(false);
        });
        Register("library.collection.preview", PreviewLibraryCollectionScopeAsync);
        Register("library.collection.queues", (args, ct) =>
        {
            var preview = _collectionScopePreview;
            if (preview?.Queues is not { Length: > 0 } queues || preview.Token != Text(args, "previewToken", 32)
                || preview.Revision != Revision || !ReferenceEquals(preview.Source, Result) || preview.Context != CurrentCollectionContext()?.Fingerprint)
                throw new InvalidOperationException("La sélection a changé. Prévisualiser de nouveau le périmètre.");
            var offset = Number(args, "offset", 0, 0, int.MaxValue);
            if (args.TryGetProperty("index", out _))
            {
                var index = Number(args, "index", 0, 0, queues.Length - 1);
                return Task.FromResult<object?>(new { candidates = queues[index].Candidates.Skip(offset).Take(1000).ToArray() });
            }
            return Task.FromResult<object?>(new { rows = queues.Skip(offset).Take(25).Select(q =>
                new { q.Dimension, q.Label, q.Coverage, q.Excluded, q.Reasons, count = q.Candidates.Count }).ToArray() });
        });
        Register("library.collection.resumePreview", async (args, ct) =>
        {
            if (IsSimulationInstance || IsFileSource || IsCachedSource || IsHistorical || ReadCollectionActivity().State is "running" or "pausing" or "stopping")
                throw new InvalidOperationException("Le contrôle de reprise requiert une session GLPI active et une collecte arrêtée.");
            var context = LibraryCaptureContext(Settings, LibrarySettings);
            var runId = Text(args, "runId", 32);
            var prior = await TicketLibrary.CollectionSessionScopeAsync(runId, context, ct).ConfigureAwait(false);
            var plan = await TicketLibrary.CollectionPlanAsync(runId, context, ct).ConfigureAwait(false);
            var state = await TicketLibrary.CollectionStateAsync(context.Fingerprint, ct).ConfigureAwait(false);
            var current = await Browser.ReadLibrarySessionScopeAsync(Settings.Copy(), ct).ConfigureAwait(false);
            if (CurrentCollectionContext()?.Fingerprint != context.Fingerprint || current.ScopeFingerprint.Length == 0)
                throw new InvalidOperationException("La session GLPI n’a pas pu être confirmée.");
            return new { context.Installation, known = prior.Length > 0, matches = prior == current.ScopeFingerprint,
                state.LastSuccess, scope = plan?.Scope, windowSize = TicketLibraryStore.CollectionWindowSize,
                inventory = plan is null ? null : CollectionInventory(plan, Result) };
        });
    }

    private bool HasCollectionInventory(out string message)
    {
        if (IsTestMode) { message = "Les données simulées ne peuvent pas préparer une collecte GLPI réelle."; return false; }
        if (Result is null) { message = "Charger un relevé de la liste GLPI pour choisir les tickets à collecter. Les filtres utiliseront ses colonnes et sa date d’observation."; return false; }
        try { RequireCurrentResult(); }
        catch (InvalidOperationException error) { message = error.Message; return false; }
        message = "Les filtres portent sur le relevé chargé. Les tickets apparus depuis ce relevé seront proposés après son actualisation.";
        return true;
    }

    private static string[] InventoryEntities(IEnumerable<IReadOnlyList<string>> rows, IReadOnlyList<string> headers, DashboardSettings dashboard)
    {
        if (headers.Count == 0 || DashboardService.ResolveColumns(headers, dashboard).FirstOrDefault(c => c.Role == "entity")?.Index is not int col) return [];
        return rows.Where(row => col < row.Count).Select(row => WorkClip(row[col].Trim(), 120)).Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(21).ToArray();
    }
    private object CollectionInventory(LibraryCollectionPlan plan, ExtractionResult? current) => new
    {
        sourceUrl = AppPaths.SafeUrl(plan.SourceUrl), observedAt = plan.ObservedAt,
        complete = plan.InventoryComplete, count = plan.InventoryCount, selected = plan.Selected,
        duplicateRows = plan.DuplicateRows, invalidRows = plan.InvalidRows,
        ambiguousRows = plan.AmbiguousRows, unknownDates = plan.UnknownDates,
        scopeFingerprint = plan.Fingerprint, sourceFingerprint = plan.SourceFingerprint,
        verifiedAt = plan.VerifiedAt, plan.NextOrdinal, plan.Installation,
        selectedEntities = plan.Tickets.Count > 0 ? InventoryEntities(plan.Tickets.Select(t => t.IndexValues), plan.Tickets[0].IndexHeaders, EffectiveSettings.Dashboard) : Array.Empty<string>(),
        currentEntities = current is null ? Array.Empty<string>() : InventoryEntities(current.Rows, current.Headers, EffectiveSettings.Dashboard),
        contextMatches = current is null || plan.SourceScopeFingerprint.Length == 0 || current.Provenance.ScopeFingerprint.Length == 0
            ? (bool?)null : plan.SourceScopeFingerprint == current.Provenance.ScopeFingerprint
    };

    private async Task<CollectionScopeModel> CollectionScopeModelAsync(LibraryCollectionState state,
        TicketLibraryCaptureContext context, JsonElement args, CancellationToken ct)
    {
        var available = HasCollectionInventory(out var message);
        var plan = state.RunId.Length > 0 ? await TicketLibrary.CollectionPlanAsync(state.RunId, context, ct).ConfigureAwait(false) : null;
        var catalog = available ? await Task.Run(() => LibraryCollectionScopePlanner.Catalog(RequireResult(), EffectiveSettings,
            Text(args, "column", 10000), Text(args, "search", 2000), Number(args, "limit", 200, 1, 500), ct), ct).ConfigureAwait(false) : null;
        var coverage = plan is not null ? await TicketLibrary.CollectionPlanCoverageAsync(state.RunId, context, ct).ConfigureAwait(false) : null;
        return new()
        {
            Scope = plan?.Scope ?? state.Scope,
            Catalog = catalog, Coverage = coverage, Preflight = LibraryCollectionPreflight.Preview(plan?.Tickets, LibrarySettings),
            Inventory = plan is not null ? CollectionInventory(plan, available ? Result : null) : catalog is null ? null : new
            {
                sourceUrl = AppPaths.SafeUrl(catalog.SourceUrl), observedAt = catalog.ObservedAt,
                complete = catalog.InventoryComplete, count = catalog.InventoryCount, selected = (int?)null,
                sourceFingerprint = catalog.SourceFingerprint
            },
            Available = available, Message = message, Warnings = plan?.Warnings ?? new(), Teams = CollectionTeams()
        };
    }

    private async Task<object?> PreviewLibraryCollectionScopeAsync(JsonElement args, CancellationToken ct)
    {
        var context = LibraryCaptureContext(Settings, LibrarySettings);
        if (ReadCollectionActivity().State is "running" or "pausing" or "stopping")
            throw new InvalidOperationException("Mettre la collecte en pause avant de préparer un autre périmètre.");
        var scope = Read<LibraryCollectionScope>(args.GetProperty("scope")); scope.Validate();
        if (!scope.Enabled)
        {
            _collectionScopePreview = null;
            int? globalTotal = null;
            string? limit = null;
            var warnings = new List<string>();
            var globalMessage = "Le total sera vérifié au démarrage dans la session GLPI.";
            if (Flag(args, "countGlobal"))
            {
                if (IsSimulationInstance || IsFileSource || IsCachedSource || IsHistorical)
                    throw new InvalidOperationException("Le comptage demande une connexion GLPI active.");
                var globalSettings = Settings.Copy();
                TicketLibraryAcquisition.SetFullInventoryCapacity(globalSettings);
                var index = await Browser.CountGlobalLibraryTicketsAsync(globalSettings, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                globalTotal = index.ExpectedTotal ?? throw new InvalidOperationException("GLPI n’a pas confirmé le total de la recherche.");
                RememberTicketTotal(context, index);
                var before = index.FilteredTotal is int filtered ? $"Avant réinitialisation : {filtered:N0}. " : "";
                globalMessage = before + $"Après réinitialisation : {globalTotal:N0} tickets tous statuts, hors corbeille, dans les entités actives.";
                limit = BrowserService.GlobalCountLimit(globalSettings, globalTotal.Value);
                if (limit is not null) warnings.Add(limit);
                if (index.InitialPageSize is int size && size > 0 && globalTotal.Value > size)
                {
                    var pages = (globalTotal.Value - 1) / size + 1;
                    globalMessage += $" À {size:N0} lignes par page, comptez {pages:N0} pages pour l’index, puis autant pour sa confirmation après la lecture des fiches.";
                    if (pages > globalSettings.MaxPages)
                        warnings.Add($"La limite de {globalSettings.MaxPages:N0} pages ne couvre pas cet inventaire.");
                }
                warnings.AddRange(index.Limitations);
            }
            var token = limit is null ? Guid.NewGuid().ToString("N") : "";
            if (limit is null) _collectionScopePreview = new(token, Revision, context.Fingerprint, Result, TicketLibraryRules.Copy(scope), null);
            return new CollectionScopeModel { Scope = scope, Available = true, GlobalTotal = globalTotal, PreviewToken = token, Warnings = warnings,
                Preflight = LibraryCollectionPreflight.Preview(null, LibrarySettings), Message = globalMessage };
        }
        if (!HasCollectionInventory(out var message)) throw new InvalidOperationException(message);
        var source = RequireResult(); var revision = Revision; var settings = EffectiveSettings.Copy(); var preferences = LibrarySettings.Copy();
        var review = new CollectionReview(source, settings.Dashboard);
        var plan = await Task.Run(() => LibraryCollectionScopePlanner.Build(source, settings, scope, preferences, ct, review.Select), ct).ConfigureAwait(false);
        review.Deferred = await TicketLibrary.CollectionDeferralsAsync(context, ct).ConfigureAwait(false);
        var coverage = await TicketLibrary.CollectionCoverageAsync(plan.Tickets, TicketLibraryAcquisition.ReaderSignature, ct, review.Inspect, review.DescriptionAvailable ? review.CompareDescription : null).ConfigureAwait(false);
        var queues = await Task.Run(() => review.Order(plan), ct).ConfigureAwait(false);
        var catalog = await Task.Run(() => LibraryCollectionScopePlanner.Catalog(source, settings, ct: ct), ct).ConfigureAwait(false);
        if (revision != Revision || !ReferenceEquals(source, Result) || CurrentCollectionContext()?.Fingerprint != context.Fingerprint)
            throw new InvalidOperationException("Le relevé ou la source a changé. Prévisualiser de nouveau le périmètre.");
        var previewToken = Guid.NewGuid().ToString("N");
        _collectionScopePreview = new(previewToken, revision, context.Fingerprint, source, TicketLibraryRules.Copy(scope), plan, queues);
        return new CollectionScopeModel { Scope = plan.Scope, Catalog = catalog, Coverage = coverage, Inventory = CollectionInventory(plan, source),
            QueueCount = queues.Length,
            DescriptionAvailable = review.DescriptionAvailable, ShortDescriptions = review.ShortDescriptions,
            Available = true, Message = message, PreviewToken = previewToken, Warnings = plan.Warnings, Teams = CollectionTeams(),
            Preflight = LibraryCollectionPreflight.Preview(plan.Tickets, preferences) };
    }

    private async Task<LibraryCollectionPlan?> ResolveCollectionPlanAsync(JsonElement args, string mode,
        string resumeId, string parent, LibraryCollectionState state, TicketLibraryCaptureContext context,
        IReadOnlyList<TicketLibraryCaptureTarget>? retryTargets, CancellationToken ct)
    {
        if (mode is "resume" or "retry")
        {
            var saved = await TicketLibrary.CollectionPlanAsync(mode == "resume" ? resumeId : parent, context, ct).ConfigureAwait(false);
            if (Flag(args, "automatic"))
            {
                var delays = await TicketLibrary.CollectionDeferralsAsync(context, ct).ConfigureAwait(false);
                if (saved is null || saved.Tickets.Skip(saved.NextOrdinal).Any(s => delays.GetValueOrDefault(s.Ticket.Id)?.Excluded == true))
                    throw new InvalidOperationException("Reprise automatique suspendue. Vérifier les droits et les références restantes avant une reprise manuelle.");
            }
            if (saved is null) return null; // An older global journal remains resumable by explicit command.
            return mode == "retry" && retryTargets is not null
                ? LibraryCollectionScopePlanner.Restrict(saved, retryTargets.Select(t => t.TicketKey).ToHashSet(StringComparer.Ordinal)) : saved;
        }
        if (Flag(args, "automatic"))
        {
            if (!state.Scope.Enabled || state.RunId.Length == 0)
                throw new InvalidOperationException("Enregistrer un premier périmètre ciblé avant de programmer les collectes suivantes.");
            // The last accepted selection survives a restart. A new inventory is
            // included only after an explicit preview/start, never by broadening a
            // running or scheduled collection behind the user's back.
            var accepted = await TicketLibrary.CollectionPlanAsync(state.ScopeRunId.Length > 0 ? state.ScopeRunId : state.RunId, context, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Le périmètre programmé est absent. Prévisualiser de nouveau la sélection.");
            var delays = await TicketLibrary.CollectionDeferralsAsync(context, ct).ConfigureAwait(false);
            var visible = accepted.Tickets.Where(s => delays.GetValueOrDefault(s.Ticket.Id)?.Excluded != true)
                .Select(s => TicketLibraryRules.Key(s.Ticket)).ToHashSet(StringComparer.Ordinal);
            var cycle = LibraryCollectionScopePlanner.Restrict(accepted, visible);
            if (cycle.Selected == accepted.Selected && cycle.Warnings.Count > accepted.Warnings.Count)
                cycle.Warnings.RemoveAt(cycle.Warnings.Count - 1);
            cycle.Tickets = await OrderCollectionAsync(TicketLibrary, cycle.Tickets, Settings.Dashboard, delays, ct).ConfigureAwait(false);
            cycle.Fingerprint = LibraryCollectionScopePlanner.Fingerprint(cycle);
            return cycle;
        }
        if (!args.TryGetProperty("scope", out var scopeInput))
        {
            if (state.Scope.Enabled)
                throw new InvalidOperationException("Prévisualiser le périmètre ciblé avant de lancer un nouveau passage.");
            if (!Flag(args, "confirmedGlobal"))
                throw new InvalidOperationException("Choisir et prévisualiser un périmètre de collecte. Un parcours global exige un choix explicite.");
            return null; // Existing integrations can still choose the global mode explicitly.
        }
        var scope = Read<LibraryCollectionScope>(scopeInput); scope.Validate();
        var preview = _collectionScopePreview;
        if (preview is null || preview.Token != Text(args, "previewToken", 32) || preview.Revision != Revision
            || preview.Context != context.Fingerprint || !ReferenceEquals(preview.Source, Result)
            || TicketLibraryRules.Serialize(preview.Scope) != TicketLibraryRules.Serialize(scope))
            throw new InvalidOperationException("L’aperçu a changé ou a expiré. Prévisualiser le périmètre avant de lancer la collecte.");
        if (!scope.Enabled)
        {
            if (!Flag(args, "confirmedGlobal")) throw new InvalidOperationException("Choisir explicitement la collecte globale de tous les tickets accessibles.");
            return null;
        }
        if (!HasCollectionInventory(out var message)) throw new InvalidOperationException(message);
        return TicketLibraryRules.Copy(preview.Plan ?? throw new InvalidDataException("Le plan ciblé de l’aperçu est absent."));
    }

    private static LibraryCollectionCoverage? AdjustCollectionCoverage(LibraryCollectionCoverage? current,
        LibraryCollectionCoverage before, LibraryCollectionCoverage after)
    {
        if (current is null) return null;
        return new()
        {
            Selected = current.Selected,
            Complete = current.Complete - before.Complete + after.Complete,
            Missing = current.Missing - before.Missing + after.Missing,
            Partial = current.Partial - before.Partial + after.Partial,
            Changed = current.Changed - before.Changed + after.Changed,
            Unconfirmed = current.Unconfirmed - before.Unconfirmed + after.Unconfirmed
        };
    }
}
