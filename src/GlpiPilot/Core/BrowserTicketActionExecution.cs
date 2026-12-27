using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    private sealed record PendingTicketAction(IPage Page, IFrame Frame, TicketReference Ticket, TicketActionRequest Request, TicketFormState State, TicketActionPreview Preview, IReadOnlySet<string> ExistingIds);
    private readonly Dictionary<string, PendingTicketAction> _pendingTicketActions = new(StringComparer.Ordinal);

    public async Task<IReadOnlyList<TicketActionCandidate>> LearnTicketActionsAsync(TicketReference ticket, AppSettings settings, CancellationToken ct, string revealKind = "")
    {
        ticket = ValidateTicketReference(ticket, settings);
        await _ticketReadGate.WaitAsync(ct);
        try
        {
            _pendingTicketActions.Clear();
            var page = TicketPage ?? throw new InvalidOperationException("Ouvrez la fiche dans GLPI puis affichez le formulaire correspondant à l’action à inspecter.");
            var forms = await InspectActionFormsAsync(page, ticket, ct);
            if (revealKind is ("followup" or "task" or "solution") && forms.All(item => item.State.Kind != revealKind))
                forms = await RevealTicketFormAsync(page, ticket, revealKind, forms, ct);
            return forms.Select(item => new TicketActionCandidate(new TicketActionAdapter
            {
                Name = TicketActionService.Operation(item.State.Kind) + " · " + item.State.FieldName,
                Kind = item.State.Kind, Installation = TicketActionService.Installation(ticket), FormSelector = item.State.Selector,
                ActionPath = item.State.ActionPath, FieldName = item.State.FieldName, SubmitName = item.State.SubmitName,
                SubmitValue = item.State.SubmitValue, StructureHash = TicketActionService.Hash(item.State.Structure)
            }, item.State.Choices, item.State.Current, item.State.OtherFields)).ToArray();
        }
        catch (PlaywrightException) { throw new InvalidOperationException("Le formulaire a changé pendant l’inspection. Ouvrez-le à nouveau et relancez l’inspection."); }
        finally { _ticketReadGate.Release(); }
    }

    public async Task<TicketActionPreview> PreviewTicketActionAsync(TicketReference ticket, TicketActionRequest request, AppSettings settings, CancellationToken ct)
    {
        ticket = ValidateTicketReference(ticket, settings);
        var adapter = TicketActionService.Validate(request.Adapter, ticket);
        var value = TicketActionService.ValidateValue(adapter.Kind, request.Value);
        await _ticketReadGate.WaitAsync(ct);
        try
        {
            _pendingTicketActions.Clear();
            var page = TicketPage ?? throw new InvalidOperationException("La fiche GLPI n’est plus ouverte. Inspectez à nouveau son formulaire.");
            var forms = await InspectActionFormsAsync(page, ticket, ct);
            var matches = forms.Where(item => MatchesAdapter(item.State, adapter)).ToArray();
            if (matches.Length != 1) throw new InvalidOperationException("Le formulaire mémorisé est absent, ambigu ou a changé de structure. Inspectez le formulaire affiché dans GLPI.");
            var (frame, state) = matches[0];
            var token = Guid.NewGuid().ToString("N");
            var display = value;
            if (TicketActionService.UsesChoices(adapter.Kind))
            {
                var choice = state.Choices.SingleOrDefault(choice => choice.Value == value) ?? throw new InvalidOperationException("Cette valeur ne figure pas parmi les choix actuellement proposés par GLPI.");
                if (adapter.Kind is "status" or "priority" && choice.Value == state.Current)
                    throw new InvalidOperationException("Cette valeur est déjà appliquée à ce ticket.");
                display = choice.Label + " (identifiant " + choice.Value + ")";
            }
            else
            {
                // A visible per-action reference makes readback and manual duplicate checks unambiguous.
                value += "\n\n[Référence GLPI Pilot : " + token[..12] + "]";
                display = value;
            }
            var before = TicketActionService.UsesChoices(adapter.Kind) ? state.Choices.FirstOrDefault(choice => choice.Value == state.Current)?.Label ?? state.Current : state.Current;
            IReadOnlyList<ActionReadbackEntry> evidence = TicketActionService.UsesChoices(adapter.Kind) ? [] : await ReadActionEvidenceAsync(page, ticket, adapter.Kind, ct);
            var preview = new TicketActionPreview(token, ticket, TicketActionService.Operation(adapter.Kind), before.Length == 0 ? "(vide)" : before, display, state.OtherFields, DateTimeOffset.UtcNow.AddMinutes(2)) { Audience = TicketActionService.Audience(adapter.Kind, state.Visibility), Effect = TicketActionService.Effect(adapter.Kind, state.Visibility) };
            _pendingTicketActions[token] = new(page, frame, ticket, new(adapter, value, display), state, preview, evidence.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal));
            return preview;
        }
        catch (PlaywrightException) { throw new InvalidOperationException("Le formulaire n’a pas pu être prévisualisé ; aucune soumission n’a été effectuée."); }
        finally { _ticketReadGate.Release(); }
    }

    private static bool MatchesAdapter(TicketFormState state, TicketActionAdapter adapter) => state.Selector == adapter.FormSelector && state.Kind == adapter.Kind
        && state.FieldName == adapter.FieldName && state.ActionPath == adapter.ActionPath && state.SubmitName == adapter.SubmitName && state.SubmitValue == adapter.SubmitValue
        && TicketActionService.Hash(state.Structure) == adapter.StructureHash;

    private static void CompareActionValues(TicketFormState before, TicketFormState after)
    {
        if (before.Snapshot == after.Snapshot) return;
        static ILookup<string, string> Fields(string snapshot) =>
            System.Text.Json.JsonSerializer.Deserialize<string[][]>(snapshot)!.ToLookup(pair => pair[0], pair => pair[1]);
        var old = Fields(before.Snapshot); var current = Fields(after.Snapshot);
        var differences = old.Select(g => g.Key).Union(current.Select(g => g.Key))
            .Where(name => !old[name].SequenceEqual(current[name])).Select(name => name switch
            {
                "status" or "_status" => "statut", "priority" => "priorité", "name" => "titre",
                "urgency" => "urgence", "content" => "description", "impact" => "impact",
                "date_mod" or "_read_date_mod" => "date de modification",
                "time_to_resolve" or "time_to_own" => "échéance", "locations_id" => "lieu",
                "users_id" or "groups_id" or "_users_id_assign" or "_groups_id_assign" => "attribution",
                _ => name
            }).Distinct().DefaultIfEmpty("ordre des champs");
        throw new InvalidOperationException("Changements depuis l’aperçu — " + string.Join(", ", differences)
            + ". Rechargez le formulaire et reconstruisez l’aperçu.");
    }

    private async Task RevalidateTicketFormAsync(PendingTicketAction pending, AppSettings settings, CancellationToken ct)
    {
        // A form already open in the browser need not reflect another technician's edit.
        if (!pending.State.ActionPath.EndsWith("/ticket.form.php", StringComparison.Ordinal)) return;
        var check = await LiveNewPageAsync(pending.Page.Context, ct); OwnTicketPage(check);
        try
        {
            await NavigateTicketAsync(check, pending.Ticket.Url, ct);
            var loaded = await WaitForTicketAsync(check, pending.Ticket, settings, settings.TicketDetails, null, ct);
            var forms = await InspectActionFormsAsync(loaded.Page, pending.Ticket, ct);
            var fresh = forms.Where(item => item.State.Kind == pending.State.Kind && item.State.FieldName == pending.State.FieldName
                && item.State.ActionPath == pending.State.ActionPath).ToArray();
            if (fresh.Length != 1) throw new InvalidOperationException("Impossible de revalider la fiche dans GLPI. Rechargez le formulaire.");
            CompareActionValues(pending.State, fresh[0].State);
            if (fresh[0].State.Structure != pending.State.Structure)
                throw new InvalidOperationException("Structure modifiée dans GLPI. Rechargez le formulaire.");
        }
        finally { await CloseTicketFamilyAsync(check); }
    }

    public async Task<TicketActionOutcome> ConfirmTicketActionAsync(string previewToken, bool explicitlyConfirmed, AppSettings settings, CancellationToken ct)
    {
        if (!explicitlyConfirmed) throw new InvalidOperationException("Une confirmation explicite de l’aperçu est nécessaire pour cette action.");
        await _ticketReadGate.WaitAsync(ct);
        var submitted = false;
#if GLPI_PILOT_RUST
        WriteGate? gate = null;
        IPage? guarded = null;
#endif
        try
        {
            if (!_pendingTicketActions.Remove(previewToken, out var pending)) throw new InvalidOperationException("Cet aperçu est absent ou a déjà été consommé. Aucun nouvel envoi n’a été effectué.");
            if (pending.Preview.ExpiresAt < DateTimeOffset.UtcNow) throw new InvalidOperationException("Cet aperçu a expiré. Prévisualisez à nouveau le formulaire.");
            _ = ValidateTicketReference(pending.Ticket, settings);
            _ = TicketActionService.Validate(pending.Request.Adapter, pending.Ticket);
            if (!ReferenceEquals(TicketPage, pending.Page)) throw new InvalidOperationException("La fiche a changé depuis l’aperçu. Aucune soumission n’a été effectuée.");
            await RevalidateTicketFormAsync(pending, settings, ct);
            if (pending.Preview.ExpiresAt < DateTimeOffset.UtcNow || !ReferenceEquals(TicketPage, pending.Page))
                throw new InvalidOperationException("Aperçu périmé pendant la relecture. Reconstruisez-le.");
            var forms = await InspectActionFormsAsync(pending.Page, pending.Ticket, ct);
            var matches = forms.Where(item => ReferenceEquals(item.Frame, pending.Frame) && MatchesAdapter(item.State, pending.Request.Adapter)).ToArray();
            if (matches.Length != 1) throw new InvalidOperationException("La structure du formulaire a changé depuis l’aperçu. Prévisualisez-le à nouveau avant confirmation.");
            CompareActionValues(pending.State, matches[0].State);
            var state = matches[0].State; var adapter = pending.Request.Adapter;
#if GLPI_PILOT_RUST
            gate = new WriteGate(pending.Frame, TicketActionService.Installation(pending.Ticket), create: false);
            guarded = pending.Page;
            await guarded.RouteAsync("**/*", gate.Handle);
#endif
            var field = pending.Frame.Locator("css=" + state.FieldSelector);
            if (TicketActionService.UsesChoices(adapter.Kind))
            {
                var proposed = pending.State.Choices.Single(choice => choice.Value == pending.Request.Value);
                if (!state.Choices.Contains(proposed)) throw new InvalidOperationException("Le choix proposé par GLPI a changé. Prévisualisez le formulaire à nouveau.");
                await field.SelectOptionAsync(proposed.Value, new() { Timeout = 10000, Force = state.HiddenSelectWidget }).WaitAsync(ct);
            }
            else if (state.EditorId.Length > 0)
            {
                // The inspector proved the textarea/TinyMCE/iframe association. Locate that same iframe by its DOM id.
                var escaped = await pending.Frame.EvaluateAsync<string>("id => CSS.escape(id + '_ifr')", state.EditorId).WaitAsync(ct);
                await pending.Frame.FrameLocator("css=#" + escaped).Locator("body[contenteditable='true']").FillAsync(pending.Request.Value, new() { Timeout = 10000 }).WaitAsync(ct);
                await pending.Frame.EvaluateAsync("id => { const editor=window.tinymce?.get(id); if(!editor) throw new Error('editor unavailable'); editor.save(); }", state.EditorId).WaitAsync(ct);
            }
            else await field.FillAsync(pending.Request.Value, new() { Timeout = 10000 }).WaitAsync(ct);
            // Filling may fire portal handlers. Recheck the full form, identity, destination and resulting intended value before the one allowed click.
            var finalForms = await InspectActionFormsAsync(pending.Page, pending.Ticket, ct);
            var final = finalForms.Where(item => ReferenceEquals(item.Frame, pending.Frame) && MatchesAdapter(item.State, adapter)).ToArray();
            if (final.Length != 1 || NormalizeActionText(final[0].State.Current) != NormalizeActionText(pending.Request.Value)) throw new InvalidOperationException("Le formulaire n’a pas conservé la valeur prévue. Aucun envoi n’a été déclenché.");
            var beforeFields = System.Text.Json.JsonSerializer.Deserialize<string[][]>(state.Snapshot)!;
            var afterFields = System.Text.Json.JsonSerializer.Deserialize<string[][]>(final[0].State.Snapshot)!;
            bool unchanged = beforeFields.Where(pair => pair[0] != state.FieldName).Select(pair => string.Join("\0", pair)).SequenceEqual(afterFields.Where(pair => pair[0] != state.FieldName).Select(pair => string.Join("\0", pair)));
            if (!unchanged)
                throw new InvalidOperationException("Un autre champ a changé pendant la préparation. Aucun envoi n’a été déclenché ; inspectez le formulaire.");
            ct.ThrowIfCancellationRequested();
            var submit = pending.Frame.Locator("css=" + final[0].State.SubmitSelector).Filter(new() { Visible = true });
            if (await submit.CountAsync().WaitAsync(ct) != 1 || await submit.GetAttributeAsync("value").WaitAsync(ct) is string actual && actual != state.SubmitValue)
                throw new InvalidOperationException("Le bouton de soumission a changé. Aucun envoi n’a été déclenché.");
            var filled = await DocumentAsync(pending.Page, ct); var filledFrame = await pending.Frame.EvaluateAsync<double>(DocumentAge).WaitAsync(ct);
#if GLPI_PILOT_RUST
            gate.Arm(explicitlyConfirmed, pending.Preview.ExpiresAt, ReferenceEquals(TicketPage, pending.Page),
                state.Destination, state.Destination == pending.State.Destination && final[0].State.Destination == state.Destination,
                NormalizeActionText(final[0].State.Current) == NormalizeActionText(pending.Request.Value), unchanged, ct);
#endif
            submitted = true; // From here any interruption is ambiguous and must never trigger an automatic retry.
            var patience = GlpiTransport.Begin("action", settings.DetailTimeoutSeconds).TimeoutMs;
            using var sending = new FormSending(pending.Page, state.ActionPath);
            // The page presses its own button, once. A click of the mouse waits until the page is drawn: where nothing is drawn, it never comes.
            try { await submit.EvaluateAsync("button => { button.focus(); button.click(); }", null, new() { Timeout = patience }).WaitAsync(ct); }
            catch (Exception error) when (error is TimeoutException or PlaywrightException) { /* What left the page tells what happened. */ }
            // To leave the page before GLPI has answered could cut the sending on its way.
            await sending.AnsweredAsync(patience, ct);
#if GLPI_PILOT_RUST
            gate.Revoke();
#endif
            await ReadBackAsync(pending, sending, filled, filledFrame, patience, ct);
            if (!sending.Left)
            {
                submitted = false; // The page that held the form is gone, and nothing left it.
                throw new InvalidOperationException("Le formulaire de GLPI n’a rien envoyé, par exemple parce qu’un champ obligatoire est vide. Ouvrez la fiche dans GLPI pour voir ce qui manque.");
            }
            await WaitForTicketAsync(pending.Page, pending.Ticket, settings, settings.TicketDetails, null, ct);
            var verified = false;
            if (adapter.Kind is "status" or "priority")
                verified = await VerifyTicketFieldAsync(pending.Page, pending.Ticket, adapter.FieldName, pending.Request.Value, ct);
            else if (adapter.Kind == "assignment") verified = await VerifyAssignmentAsync(pending.Page, pending.Ticket, adapter.FieldName, pending.Request.Value, ct);
            else
            {
                var tabs = await DiscoverTicketTabsAsync(pending.Page, pending.Ticket, ct);
                var treatment = tabs.FirstOrDefault(tab => tab.Category == "treatment");
                if (treatment != null && !treatment.IsActive)
                    await ReadDiscoveredTicketTabAsync(pending.Page, pending.Ticket, settings.TicketDetails, new() { Ticket = pending.Ticket }, treatment, null, ct);
                var entries = await ReadActionEvidenceAsync(pending.Page, pending.Ticket, adapter.Kind, ct);
                verified = entries.Any(entry => !pending.ExistingIds.Contains(entry.Id) && entry.Text == NormalizeActionText(pending.Request.Value));
            }
            return verified ? new(true, "Soumission effectuée une fois et résultat vérifié après relecture de la fiche GLPI.")
                : new(false, "Soumission déclenchée une fois, résultat non confirmé par la relecture. Vérifiez la fiche GLPI et la référence de l’aperçu avant toute nouvelle action. Aucune relance automatique.");
        }
        catch (Exception error) when (submitted && error is not OutOfMemoryException)
        {
            return new(false, "Résultat indéterminé après déclenchement de la soumission. Vérifiez la fiche GLPI avant toute nouvelle action ; l’envoi n’a pas été répété.");
        }
        catch (PlaywrightException) { throw new InvalidOperationException("Le formulaire n’est plus exploitable ; aucune soumission n’a été déclenchée. Inspectez-le à nouveau."); }
        finally
        {
#if GLPI_PILOT_RUST
            gate?.Revoke();
            try
            {
                if (gate != null && guarded is { IsClosed: false }) await guarded.UnrouteAsync("**/*", gate.Handle);
            }
            catch (PlaywrightException) { /* A closed page cannot reuse the revoked permit. */ }
            finally { _ticketReadGate.Release(); }
#else
            _ticketReadGate.Release();
#endif
        }
    }
    private static string NormalizeActionText(string value) => Regex.Replace(value, @"\s+", " ").Trim();

    private const string DocumentAge = "() => performance.timeOrigin";
    private static Task<double> DocumentAsync(IPage page, CancellationToken ct) => page.EvaluateAsync<double>(DocumentAge).WaitAsync(ct);

    /// <summary>What leaves a page whose form is being sent. A form that GLPI holds back, for a mandatory field, says so in its page alone.</summary>
    private sealed class FormSending : IDisposable
    {
        private const int Leaving = 10_000;
        private readonly IPage _page;
        private readonly string _path;
        private readonly TaskCompletionSource<IRequest> _form = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _left;

        internal FormSending(IPage page, string path) { (_page, _path) = (page, path); page.Request += Seen; }
        public void Dispose() => _page.Request -= Seen;
        /// <summary>Something that may have changed GLPI left the page.</summary>
        internal bool Left => _left;
        /// <summary>GLPI answers the form with a page, which then opens.</summary>
        internal bool Opens => _form.Task is { IsCompletedSuccessfully: true, Result.IsNavigationRequest: true };

        private void Seen(object? _, IRequest request)
        {
            if (request.Method is "GET" or "HEAD" or "OPTIONS") return;
            _left = true;
            if (Uri.TryCreate(request.Url, UriKind.Absolute, out var sent) && sent.AbsolutePath == _path) _form.TrySetResult(request);
        }

        internal async Task AnsweredAsync(int patience, CancellationToken ct)
        {
            try
            {
                var request = await _form.Task.WaitAsync(TimeSpan.FromMilliseconds(Math.Min(patience, Leaving)), ct);
                await request.ResponseAsync().WaitAsync(TimeSpan.FromMilliseconds(patience), ct);
            }
            catch (TimeoutException) { /* What GLPI did with it is read next. */ }
        }
    }

    // The form just filled still shows the wanted value: read there, a change GLPI refused would pass for done. What is read comes from a page
    // loaded after the sending. GLPI's own answer opens first, so that it does not interrupt the reading; reading again changes nothing in GLPI.
    private async Task ReadBackAsync(PendingTicketAction pending, FormSending sending, double filled, double filledFrame, int patience, CancellationToken ct)
    {
        try
        {
            if (sending.Opens)
                await pending.Frame.WaitForFunctionAsync("before => performance.timeOrigin !== before && document.readyState !== 'loading'", filledFrame, new() { Timeout = patience, PollingInterval = 100 }).WaitAsync(ct);
        }
        catch (TimeoutException) { }
        catch (PlaywrightException) { /* The frame went away with its page. */ }
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await NavigateTicketAsync(pending.Page, pending.Ticket.Url, ct);
            try { if (await DocumentAsync(pending.Page, ct) != filled) return; }
            catch (PlaywrightException) { /* Another page was opening. */ }
        }
        throw new InvalidOperationException("La fiche n’a pas pu être rouverte après l’envoi.");
    }

    private async Task<bool> VerifyTicketFieldAsync(IPage page, TicketReference ticket, string field, string expected, CancellationToken ct)
    {
        // A successful close can make the native form read-only. Read the bound field even when GLPI removed its submit button.
        var values = new List<string>();
        foreach (var frame in await TicketFramesAsync(page, ticket, ct))
        {
            var fields = await frame.EvaluateAsync<string[]>("""
                arg => {
                  const visible=e=>!!e&&!e.closest('[hidden],[aria-hidden="true"]')&&e.getClientRects().length>0&&getComputedStyle(e).visibility!=='hidden';
                  const result=[];
                  for(const form of document.forms) {
                    const url=new URL(form.action,location.href);
                    if(!visible(form)||url.origin!==location.origin||url.pathname!==arg.path||url.username||url.password||url.hash||
                       url.search&&([...url.searchParams].length!==1||url.searchParams.get('id')!==arg.id))continue;
                    const controls=[...form.elements],ids=controls.filter(e=>e.name==='id');
                    if(ids.length!==1||ids[0].value!==arg.id)continue;
                    for(const select of controls.filter(e=>e.name===arg.field&&e.tagName==='SELECT'&&!e.multiple)) {
                      const widgets=[select.previousElementSibling,select.nextElementSibling,select.id?document.getElementById('s2id_'+select.id):null];
                      if(visible(select)||select.matches('.select2-hidden-accessible,.select2-offscreen,[data-select2-id]')&&widgets.some(e=>e?.matches('.select2,.select2-container')&&form.contains(e)&&visible(e)))result.push(select.value);
                    }
                  }
                  return result;
                }
                """, new { id = ticket.Id, field, path = new Uri(ticket.Url).AbsolutePath }).WaitAsync(ct);
            values.AddRange(fields);
        }
        EnsureTicketPageIdentity(page, ticket);
        return values.Count == 1 && values[0] == expected;
    }

    private async Task<bool> VerifyAssignmentAsync(IPage page, TicketReference ticket, string fieldName, string value, CancellationToken ct)
    {
        foreach (var frame in await TicketFramesAsync(page, ticket, ct))
        {
            var verified = await frame.EvaluateAsync<bool>("""
            arg => {
              const visible=e=>!!e&&!e.closest('[hidden],[aria-hidden="true"]')&&!!(e.offsetWidth||e.offsetHeight||e.getClientRects().length);
              const inputs=[...document.querySelectorAll('select')].filter(e=>e.name===arg.field && (visible(e) || e.matches('.select2-hidden-accessible,.select2-offscreen,[data-select2-id]') && [e.previousElementSibling,e.nextElementSibling,e.id?document.getElementById('s2id_'+e.id):null].some(widget=>widget?.matches('.select2,.select2-container')&&visible(widget))));
              if(inputs.length===1 && inputs[0].value===arg.value) return true;
              const type=arg.field.includes('group')?'group':'user';
              return [...document.querySelectorAll('[data-actor-type="2"] a[href],[data-actortype="2"] a[href]')].filter(visible).some(a=> { const u=new URL(a.href,location.href); return u.origin===location.origin && u.pathname===arg.prefix+'front/'+type+'.form.php' && [...u.searchParams].length===1 && u.searchParams.get('id')===arg.value; });
            }
            """, new { field = fieldName, value, prefix = new Uri(TicketActionService.Installation(ticket)).AbsolutePath }).WaitAsync(ct);
            if (verified) return true;
        }
        return false;
    }
}
