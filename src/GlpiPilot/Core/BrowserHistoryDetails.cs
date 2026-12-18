using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    // A detail form doesn't contain the list's native search controls. Bind the
    // account/profile/entity part of its proof to the exact durable list scope.
    // The full scope is checked again on the final, targeted native search.
    private sealed record HistoryScope(IBrowserContext Context, string Scope, string IdentityHash);
    private HistoryScope? _historyScope;

    private void RememberHistoryScope(IPage page, string durable, string identity) =>
        _historyScope = new(page.Context, durable, TicketActionService.Hash(identity));

    private async Task CheckHistoryIdentityAsync(IPage page, AppSettings settings, string scope, CancellationToken ct)
    {
        if (_historyScope is not { } expected || expected.Scope != scope || expected.Context != _context
            || page.Context != expected.Context || !HasMatchingBrowserContext(settings))
            throw new TicketSyncScopeException("La session GLPI de l’index a changé. Lecture des fiches suspendue.");
        var source = new Uri(ObjectIdentity.Installation(settings.PortalUrl) + "/front/ticket.php");
        var identity = await VerifiedObservedScopeAsync(page, source, "", ct);
        if (identity.Length != 64 || TicketActionService.Hash(identity) != expected.IdentityHash)
            throw new TicketSyncScopeException("Le compte, le profil ou les entités de la fiche diffèrent de l’index. Lecture suspendue.");
    }

    // Background reads must never replace a ticket or edit form displayed by
    // the operator. Reuse an inactive work page for this batch only.
    internal sealed class HistoryDetailBatch(BrowserService browser, string scope) : IAsyncDisposable
    {
        internal string Scope { get; } = scope;
        internal IPage? Page { get; set; }
        internal IPage? Root { get; set; }

        internal async Task RestoreFormAsync(TicketReference ticket, CancellationToken ct)
        {
            await browser._ticketReadGate.WaitAsync(ct);
            try
            {
                if (Page is not { IsClosed: false } page) return;
                EnsureTicketPageIdentity(page, ticket);
                var form = FormTab(await browser.DiscoverTicketTabsAsync(page, ticket, ct));
                if (form is { IsActive: false }) await browser.OpenTicketReadTabAsync(page, ticket, form.Selector, ct);
            }
            finally { browser._ticketReadGate.Release(); }
        }

        public async ValueTask DisposeAsync()
        {
            if (Root is { } owner) await browser.CloseTicketFamilyAsync(owner);
            Root = Page = null;
        }
    }

    private sealed class HistoryReadProof(HistoryDetailBatch batch, bool checkForm, string previousForm)
    {
        public HistoryDetailBatch Batch { get; } = batch;
        public string Scope => Batch.Scope;
        public bool CheckForm { get; } = checkForm;
        public bool Confirmed { get; set; }
        public string PreviousForm { get; } = previousForm;
        public string Form { get; set; } = "";
        public bool Reused { get; set; }
    }

    // Only shortcut a follow-up visit when the form includes the timeline.
    // GLPI versions exposing it in a separate tab still get the full reader.
    // Exclude DOM selectors and observation clocks that vary per navigation.
    private async Task<string> HistoryFormFingerprintAsync(IPage page, TicketDetailResult result, string version, CancellationToken ct)
    {
        if (result.Warnings.Count != 0 || !result.Sections.Any(section => section.Kind == "timeline")
            || result.Sections.Any(section => !section.Data.Complete || section.Data.Warnings.Count > 0)
            || FormTab(result.Tabs) is not { IsActive: true } home) return "";
        var tabs = await ReadLibraryTabInventoryAsync(page, result.Ticket, ct);
        if (tabs.Any(tab => !tab.Ready || tab.Unsupported > 0 || tab.Overflow || tab.UnverifiedPagination)
            || tabs.Sum(tab => tab.Discovered) != result.Tabs.Count
            || !result.Tabs.Select(tab => tab.Key).ToHashSet(StringComparer.Ordinal).SetEquals(tabs.SelectMany(tab => tab.Keys)))
            return "";
        var located = await ReadLibraryDetailDomAsync(page, result.Ticket, home, ct);
        if (located.Dom is not { Ready: true, HiddenEvents: false, Pager: false, UnverifiedPagination: false, LinkOverflow: false } dom)
            return "";
        return TicketActionService.Hash(TicketLibraryRules.Serialize(new
        {
            version, result.Title,
            tabs = result.Tabs.Select(tab => new { tab.Key, tab.Category, tab.Name }),
            data = result.Sections.Select(section => new { section.Kind, section.Name, section.Data.Headers, section.Data.Rows }),
            links = dom.Links.Select(link => new { link.Kind, link.Label, link.Url })
        }));
    }

    // Some lists omit date_mod. A GLPI form may still carry the unambiguous
    // update token used for concurrent edits. Read only this native date from
    // the ticket's own form, never a timestamp in a follow-up or free text.
    private static async Task<string> HistoryFormVersionAsync(IPage page, TicketReference ticket, CancellationToken ct)
    {
        var stamp = await page.EvaluateAsync<string>("""
            id => {
              const versions = [...document.forms].flatMap(f => {
                let target; try { target = new URL(f.action, location.href); } catch { return []; }
                if (target.origin !== location.origin || target.pathname !== location.pathname ||
                    location.pathname.split('/').pop() !== 'ticket.form.php' || f.method.toLowerCase() !== 'post') return [];
                const fields = [...f.elements].filter(e => e instanceof HTMLInputElement && e.type === 'hidden');
                const ids = fields.filter(e => e.name === 'id');
                if (ids.length !== 1 || ids[0].value !== id) return [];
                return fields.filter(e => e.name === '_read_date_mod').map(e => e.value);
              });
              return versions.length === 1 && versions[0].length <= 80 ? versions[0] : '';
            }
            """, ticket.Id).WaitAsync(ct);
        var parsed = ReadLibraryModification(stamp, true, "ymd");
        return parsed.Reliable && parsed.Precision == "seconds" ? stamp : "";
    }

    internal async Task<(TicketLibraryDetailRead? Reading, bool Verified, string Form)> ReadHistoryDetailAsync(TicketReference ticket,
        AppSettings settings, HistoryDetailBatch batch, bool allTabs, bool checkForm, string previousForm, CancellationToken ct)
    {
        var coverage = new TicketLibraryCoverage();
        var proof = new HistoryReadProof(batch, checkForm, previousForm);
        var detail = await ReadTicketDetailsCoreAsync(ticket, settings, null, null, ct, coverage, allTabs, proof);
        if (proof.Reused) return (null, false, proof.Form);
        return (new TicketLibraryDetailRead { Detail = detail, Coverage = coverage,
            ReaderSignature = allTabs ? TicketLibraryAcquisition.AllTabsReader : TicketLibraryAcquisition.ReaderSignature },
            proof.Confirmed, proof.Confirmed ? proof.Form : "");
    }
}
