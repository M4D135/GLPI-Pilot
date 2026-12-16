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
        ExtractionResult? Source, LibraryCollectionScope Scope, LibraryCollectionPlan? Plan);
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
        public IReadOnlyList<CollectionQueue> Queues { get; init; } = Array.Empty<CollectionQueue>();
        public bool QueuesTruncated { get; init; }
        public bool DescriptionAvailable { get; init; }
        public int ShortDescriptions { get; init; }
    }

    private sealed class CollectionQueue
    {
        public required string Dimension { get; init; }
        public required string Label { get; init; }
        public LibraryCollectionCoverage Coverage { get; } = new();
        public int Excluded { get; set; }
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
        public IReadOnlyDictionary<string,string> Deferred { get; set; } = new Dictionary<string,string>();

        public void Inspect(TicketLibrarySeed seed, string state, DateTimeOffset? readAt)
        {
            var id = seed.Ticket.Id;
            var row = source.Rows[_rows[id]];
            string Value(string role) => _columns.GetValueOrDefault(role)?.Index is int index && index < row.Length ? row[index] : "";
            var previous = Deferred.GetValueOrDefault(id);
            var excluded = previous is "no-longer-visible" or "browser-unavailable" or "invalid-content" or "access-denied";
            var recent = seed.LastModifiedAt is { } modified && modified <= source.ExtractedAt && source.ExtractedAt - modified <= TimeSpan.FromDays(7);
            var business = DashboardService.Priority(Value("priority")) ?? 0;
            var weight = state == "complete" ? -1 : (state == "changed" ? 6 : state is "partial" or "missing" ? 3 : 1)
                + business + (recent ? seed.StatusCode is 5 or 6 ? 5 : 2 : 0) + (previous is "pending" or "interrupted" ? 4 : 0);
            _priority[id] = (weight, readAt ?? DateTimeOffset.MinValue, seed.LastModifiedAt ?? DateTimeOffset.MinValue);
            void Include(string dimension, string label, bool check = false)
            {
                var key = (dimension, label);
                if (!_queues.TryGetValue(key, out var queue))
                    _queues.Add(key, queue = new() { Dimension = dimension, Label = label.Length > 240 ? label[..240] : label });
                queue.Coverage.Add(state);
                if (!check && state == "complete") return;
                if (excluded) queue.Excluded++;
                else if (queue.Candidates.Count < 100) queue.Candidates.Add(id);
            }
            var groups = DashboardService.SplitTechnicianNames(Value("group"), dashboard.MultiValueSeparators);
            foreach (var group in groups.Distinct(StringComparer.OrdinalIgnoreCase).DefaultIfEmpty("Non renseignée")) Include("Équipe", group);
            Include("Statut", DashboardService.StatusLabel(DashboardService.Status(seed.Status)));
            var age = DashboardService.TrySourceDate(Value("created"), dashboard, source.ExtractedAt.Offset, out var created)
                ? (source.ExtractedAt.Date - created.Date).Days : -1;
            Include("Ancienneté", age switch { < 0 => "Date à vérifier", < 8 => "0 à 7 jours", < 31 => "8 à 30 jours", < 91 => "31 à 90 jours", _ => "Plus de 90 jours" });
            var description = Value("description").TrimEnd();
            if (description.EndsWith('…') || description.EndsWith("...", StringComparison.Ordinal)
                || description.EndsWith("[…]", StringComparison.Ordinal) || description.EndsWith("[...]", StringComparison.Ordinal))
            {
                ShortDescriptions++; Include("Description", "Fin potentiellement tronquée", true);
            }
        }

        public CollectionQueue[] Order(LibraryCollectionPlan plan)
        {
            plan.Tickets = plan.Tickets.OrderByDescending(s => _priority[s.Ticket.Id].Weight)
                .ThenBy(s => _priority[s.Ticket.Id].Read).ThenByDescending(s => _priority[s.Ticket.Id].Modified).ToList();
            plan.Fingerprint = LibraryCollectionScopePlanner.Fingerprint(plan);
            return _queues.Values.OrderBy(q => q.Dimension == "Équipe" ? 1 : 0).ThenBy(q => q.Coverage.Percent)
                .ThenByDescending(q => q.Coverage.ToRead).ThenBy(q => q.Label).Take(201).ToArray();
        }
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

    private static object CollectionInventory(LibraryCollectionPlan plan, ExtractionResult? current) => new
    {
        sourceUrl = AppPaths.SafeUrl(plan.SourceUrl), observedAt = plan.ObservedAt,
        complete = plan.InventoryComplete, count = plan.InventoryCount, selected = plan.Selected,
        duplicateRows = plan.DuplicateRows, invalidRows = plan.InvalidRows,
        ambiguousRows = plan.AmbiguousRows, unknownDates = plan.UnknownDates,
        scopeFingerprint = plan.Fingerprint, sourceFingerprint = plan.SourceFingerprint,
        verifiedAt = plan.VerifiedAt, plan.NextOrdinal, plan.Installation,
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
                var before = index.FilteredTotal is int filtered ? $"Avant réinitialisation : {filtered:N0}. " : "";
                globalMessage = before + $"Après réinitialisation : {globalTotal:N0} tickets tous statuts, hors corbeille, dans les entités actives.";
                limit = BrowserService.GlobalCountLimit(globalSettings, globalTotal.Value);
                if (limit is not null) warnings.Add(limit);
                if (index.InitialPageSize is int size && (long)size * globalSettings.MaxPages < globalTotal.Value)
                {
                    var pages = (globalTotal.Value + size - 1) / size;
                    warnings.Add($"GLPI affiche {size:N0} lignes par page. Si cette taille est conservée, il faudra {pages:N0} pages. Le réglage « Pages maximales » est de {globalSettings.MaxPages:N0}.");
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
        var coverage = await TicketLibrary.CollectionCoverageAsync(plan.Tickets, TicketLibraryAcquisition.ReaderSignature, ct, review.Inspect).ConfigureAwait(false);
        var queues = await Task.Run(() => review.Order(plan), ct).ConfigureAwait(false);
        var catalog = await Task.Run(() => LibraryCollectionScopePlanner.Catalog(source, settings, ct: ct), ct).ConfigureAwait(false);
        if (revision != Revision || !ReferenceEquals(source, Result) || CurrentCollectionContext()?.Fingerprint != context.Fingerprint)
            throw new InvalidOperationException("Le relevé ou la source a changé. Prévisualiser de nouveau le périmètre.");
        var previewToken = Guid.NewGuid().ToString("N");
        _collectionScopePreview = new(previewToken, revision, context.Fingerprint, source, TicketLibraryRules.Copy(scope), plan);
        return new CollectionScopeModel { Scope = plan.Scope, Catalog = catalog, Coverage = coverage, Inventory = CollectionInventory(plan, source),
            Queues = queues.Take(200).ToArray(), QueuesTruncated = queues.Length > 200,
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
            return await TicketLibrary.CollectionPlanAsync(state.ScopeRunId.Length > 0 ? state.ScopeRunId : state.RunId, context, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Le périmètre programmé est absent. Prévisualiser de nouveau la sélection.");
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
