using System.Diagnostics;
using System.Text.Json;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    private static RelaisLiveHit WithRelaisVersion(RelaisLiveHit hit, string sourceTimeZone, string sourceDateOrder)
    {
        var stamp = ReadLibraryModification(hit.LastModifiedRaw, true, sourceDateOrder);
        DateTimeOffset? version = null;
        // GLPI shows the minute. The copy is compared with it later, once that minute is over.
        if (stamp.Reliable)
        {
            try
            {
                version = stamp.Instant ?? LibraryPreferencesStore.ParseModification(hit.LastModifiedRaw, sourceTimeZone, sourceDateOrder);
            }
            catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
            { /* An unknown GLPI timezone cannot be replaced with the workstation clock. */ }
        }
        return hit with { LastModifiedAt = version };
    }

    // Only partition local search hints. A live, native ID lookup and an
    // authorized ticket form are still required before consulting a saved body.
    public async Task<string> RelaisObservedScopeAsync(AppSettings settings, CancellationToken ct)
    {
        await _ticketReadGate.WaitAsync(ct);
        try
        {
            if (!HasMatchingBrowserContext(settings) || ActivePage is not { IsClosed: false } page) return "";
            var source = new Uri(ObjectIdentity.Installation(settings.PortalUrl) + "/front/ticket.php");
            if (!TargetUrlPolicy.SamePage(page.Url, source.AbsoluteUri)) return "";
            return await VerifiedObservedScopeAsync(page, source, "", ct);
        }
        finally { _ticketReadGate.Release(); }
    }

    private async Task<string> VerifiedObservedScopeAsync(IPage page, Uri source, string expectedScope, CancellationToken ct)
    {
        if (_context is null || page.Context != _context || page.IsClosed) return "";
        try
        {
            var proof = await page.EvaluateAsync<string>(LiveScopeScript, new
            {
                origin = source.GetLeftPart(UriPartial.Authority), prefix = source.AbsolutePath[..^"ticket.php".Length],
                observed = true, createForm = false
            }).WaitAsync(ct);
            if (string.IsNullOrEmpty(proof) || proof.Length > 96000 || page.Context != _context || page.IsClosed) return "";
            var parts = JsonSerializer.Deserialize<string[]>(proof);
            if (parts is not [{ Length: > 0 and <= 64000 }, { Length: > 0 and <= 32000 }]) return "";
            if (expectedScope.Length > 0 && (_relaisScopeContext != page.Context ||
                TicketActionService.Hash(_relaisScopeNonce + "|" + source.AbsoluteUri + "|" + parts[0]) != expectedScope))
                throw new InvalidOperationException("Le profil ou le périmètre GLPI a changé.");
            return TicketActionService.Hash("relais-observed-v1|" + source.AbsoluteUri + "|" + proof);
        }
        catch (Exception e) when (e is PlaywrightException or JsonException)
        { ct.ThrowIfCancellationRequested(); return ""; }
    }

    private static bool RelevantRelaisTab(TicketDetailTab tab)
    {
        if (LibrarySkipsTab(tab.Key)) return false;
        if (tab.Category is "overview" or "treatment") return true;
        if (tab.Key.StartsWith("remote:", StringComparison.Ordinal))
        {
            var name = tab.Key[(tab.Key.LastIndexOf(':') + 1)..];
            if (name is "Ticket$main" or "Ticket$2" || name.StartsWith("ITILFollowup$", StringComparison.Ordinal)
                || name.StartsWith("TicketTask$", StringComparison.Ordinal) || name.StartsWith("ITILSolution$", StringComparison.Ordinal)) return true;
        }
        return DashboardService.Normalize(tab.Name) is "description" or "suivi" or "suivis" or "followup" or "followups"
            or "follow up" or "follow ups" or "tache" or "taches" or "task" or "tasks" or "solution" or "solutions" or "chronologie";
    }

    private static bool ReusableRelaisDetail(TicketDetailResult previous, TicketReference ticket, string title,
        DateTimeOffset version, List<TicketDetailTab> tabs, List<(IFrame Frame, TicketDomInspection Inspection)> inspections)
    {
        if (previous.Ticket != ticket || title.Length == 0 || previous.Title != title || previous.ReadAt > DateTimeOffset.UtcNow
            || previous.ReadAt - version < TimeSpan.FromSeconds(1) || previous.Warnings.Count != 0
            || previous.Tabs.Any(t => !t.Loaded) || !previous.Sections.Any(s => s.Kind == "timeline" && s.Data.Rows.Count > 0)
            || previous.Sections.Any(s => !s.Data.Complete || s.Data.Warnings.Count > 0 || s.Data.Headers.Count == 0
                || s.Data.ExpectedTotal is { } total && total != s.Data.Rows.Count
                || s.Data.Rows.Any(row => row.Length != s.Data.Headers.Count))) return false;
        // A tab or a visible section can disappear when permissions change
        // even though GLPI's ticket modification time stays the same.
        var active = tabs.Where(t => t.IsActive).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var visible = inspections.Where(i => i.Inspection.Ready).SelectMany(i => i.Inspection.Sections)
            .Select(s => s.Kind).ToHashSet(StringComparer.Ordinal);
        if (previous.Sections.Any(s => (s.TabKey.Length == 0 || active.Contains(s.TabKey))
            && (s.Kind is "timeline" or "fields") && !visible.Contains(s.Kind))) return false;
        var now = tabs.Where(RelevantRelaisTab).Select(t => (t.Key, t.Name, t.Category)).ToHashSet();
        return now.Count == previous.Tabs.Count && now.SetEquals(previous.Tabs.Select(t => (t.Key, t.Name, t.Category)));
    }

    private static bool RelaisInventoryMatches(List<LibraryDetailDom> inventory, List<TicketDetailTab> tabs) =>
        inventory.Count > 0 && inventory.All(i => i.Ready && !i.Overflow && i.Unsupported == 0 && !i.UnverifiedPagination)
        && inventory.Sum(i => i.Discovered) == tabs.Count
        && tabs.Select(t => t.Key).ToHashSet(StringComparer.Ordinal).SetEquals(inventory.SelectMany(i => i.Keys));

    private async Task<TicketDetailResult> ReadRelaisContentsAsync(
        (IPage Page, List<(IFrame Frame, TicketDomInspection Inspection)> Inspections) loaded,
        TicketReference ticket, string title, List<TicketDetailTab> tabs, Uri source, string scope, AppSettings settings,
        TicketDetailSettings options, CancellationToken ct)
    {
        var read = new TicketDetailResult { Ticket = ticket, Title = title, ReadAt = DateTimeOffset.UtcNow,
            Tabs = tabs.Where(RelevantRelaisTab).ToList() };
        var rowLimit = Math.Clamp(settings.MaxRows, 1, 1000000);
        // Keep the entire visible form (the description may be outside the
        // tab pane), then read every authorized treatment pane independently.
        foreach (var item in loaded.Inspections.Where(i => i.Inspection.Ready))
        foreach (var section in item.Inspection.Sections)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = rowLimit - read.Sections.Sum(s => s.Data.Rows.Count);
            if (remaining <= 0) { read.Warnings.Add("Limite de lignes atteinte pendant la lecture de la fiche."); break; }
            await AddTicketSectionAsync(loaded.Page, ticket, read, item.Frame, new()
            { Name = section.Name, Selector = section.Selector, Kind = section.Kind }, Math.Min(remaining, options.MaxRowsPerSection), null, ct);
        }
        var home = FormTab(read.Tabs);
        foreach (var tab in read.Tabs.OrderBy(t => !ReferenceEquals(t, home)))
        {
            var warning = await ReadRelaisTabAsync(loaded.Page, read, tab, source, scope, options, rowLimit,
                Math.Clamp(settings.MaxPages, 1, 10000), ct);
            tab.Loaded = warning.Length == 0;
            if (!tab.Loaded) read.Warnings.Add(tab.Name + " · " + warning);
        }
        if (!RelaisInventoryMatches(await ReadLibraryTabInventoryAsync(loaded.Page, ticket, ct), tabs))
            read.Warnings.Add("La liste des onglets ou leur pagination n’a pas pu être confirmée.");
        if (read.Sections.Count == 0 || read.Sections.Any(s => !s.Data.Complete))
            read.Warnings.Add("Une partie de la fiche n’a pas été lue.");
        return read;
    }

    private async Task<string> ReadRelaisTabAsync(IPage page, TicketDetailResult read, TicketDetailTab tab, Uri source,
        string scope, TicketDetailSettings options, int rowLimit, int pageLimit, CancellationToken ct)
    {
        var ticket = read.Ticket;
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        int? total = null;
        var start = 1;
        for (var n = 0; n < pageLimit; n++)
        {
            await CheckLiveScopeAsync(page, source, scope, ct);
            if (read.Sections.Sum(s => s.Data.Rows.Count) >= rowLimit) return "Limite de lignes atteinte.";
            var part = new TicketDetailResult { Ticket = ticket, ReadAt = read.ReadAt };
            tab.Loaded = false;
            await ReadDiscoveredTicketTabAsync(page, ticket, options, part, tab, null, ct);
            await CheckLiveScopeAsync(page, source, scope, ct);
            if (!tab.Loaded) { read.Warnings.AddRange(part.Warnings); return "Onglet indisponible."; }
            var located = await ReadLibraryDetailDomAsync(page, ticket, tab, ct);
            if (located.Frame == null || located.Dom is not { Ready: true } dom) return "Panneau non confirmé.";
            var empty = n == 0 && dom.EmptyPage && !part.Sections.Any(s => s.Kind == "table" && s.Data.Rows.Count > 0);
#if GLPI_PILOT_RUST
            var plan = RustInterop.Call<string>(new
            {
                kind = "glpiPanel", facts = new
                {
                    page = n, limit = pageLimit, expected = start, previousTotal = total,
                    dom.Pager, empty, start = dom.RangeStart, end = dom.RangeEnd, total = dom.RangeTotal,
                    hasNext = dom.NextSelector.Length != 0, dom.NextStart
                }
            });
            if (plan == "range") return "Plage de pagination non confirmée.";
            if (plan == "interrupted") return "Pagination interrompue.";
#endif
            if (dom.Pager)
            {
                total ??= dom.RangeTotal;
#if !GLPI_PILOT_RUST
                if (total is null || dom.RangeTotal != total || dom.RangeStart != (empty ? 0 : start) || dom.RangeEnd is null)
                    return "Plage de pagination non confirmée.";
#endif
                var data = part.Sections.Select(s => new { s.Kind, s.Data.Headers, s.Data.Rows });
                if (!signatures.Add(TicketActionService.Hash(JsonSerializer.Serialize(data)))) return "Page de détail répétée.";
            }
#if !GLPI_PILOT_RUST
            else if (n > 0) return "Pagination interrompue.";
#endif
            MergeLibraryDetailPart(read, part, tab, n > 0);
            if (dom.HiddenEvents || dom.UnverifiedPagination) return "Événements masqués ou pagination non vérifiable.";
            if (part.Warnings.Count > 0 || part.Sections.Any(s => !s.Data.Complete)) return "Lecture partielle.";
            if (read.Sections.Sum(s => s.Data.Rows.Count) > rowLimit) return "Limite de lignes atteinte.";
#if GLPI_PILOT_RUST
            if (plan == "done") return "";
            if (plan == "incomplete") return "Pagination incomplète.";
            if (plan == "limit") break;
            if (plan != "next" || dom.RangeEnd is not int end)
                return "Décalage de la page suivante non confirmé.";
#else
            if (dom.NextSelector.Length == 0)
                return dom.Pager && dom.RangeEnd != dom.RangeTotal ? "Pagination incomplète." : "";
            if (n + 1 >= pageLimit) break;
            if (dom.RangeEnd is not int end || dom.NextStart != end || total is not int count || end >= count)
                return "Décalage de la page suivante non confirmé.";
#endif
            await LibraryCollectionPacer.BeforeNavigationAsync(ct).ConfigureAwait(false);
            await CheckLiveScopeAsync(page, source, scope, ct);
            var again = await ReadLibraryDetailDomAsync(page, ticket, tab, ct);
            if (again.Frame != located.Frame || again.Dom is not { Ready: true } check || check.NextSelector != dom.NextSelector
                || check.NextHref != dom.NextHref || check.RangeStart != dom.RangeStart || check.NextStart != dom.NextStart
                || check.RangeEnd != end || check.RangeTotal != total || check.UnverifiedPagination || check.HiddenEvents)
                return "Contrôle de pagination modifié.";
            EnsureTicketPageIdentity(page, ticket);
            await located.Frame.Locator(dom.NextSelector).ClickAsync(new() { Timeout = _ticketDetailTimeoutMilliseconds }).WaitAsync(ct);
            start = end + 1;
            var timer = Stopwatch.StartNew();
            while (true)
            {
                await Task.Delay(150, ct);
                var next = await ReadLibraryDetailDomAsync(page, ticket, tab, ct);
                if (next.Dom is { Ready: true } changed && changed.RangeStart == start) break;
                if (timer.ElapsedMilliseconds >= _ticketDetailTimeoutMilliseconds) return "Page suivante non confirmée.";
            }
        }
        return "Limite de pages de la fiche atteinte.";
    }
}
