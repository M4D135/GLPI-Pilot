using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    // Match the native GLPI 10 footer/collapse pair or the GLPI 9.5 timeline's
    // viewAddSubitem command and its empty AJAX container. The requested kind is
    // mapped locally, never interpreted as a selector, URL or JavaScript.
    private const string RevealTicketFormScript = """
    arg => {
      const identity = window.__glpiPilotTicket.inspect({id:arg.id,origin:arg.origin});
      const legacyTab = arg.mainTimeline && document.querySelector('#tabsbody .timeline_form > ul.timeline_choices');
      if (identity.wrongId || identity.authentication || !identity.identityConfirmed && !legacyTab) return 0;
      const types = {followup:'ITILFollowup',task:'TicketTask',solution:'ITILSolution'};
      const type = types[arg.kind], legacyType = arg.kind === 'solution' ? 'Solution' : type;
      if (!type || !/^[1-9][0-9]*$/.test(arg.id)) return 0;
      const visible = e => !!e && !e.closest('[hidden],[inert],[aria-hidden=true]') &&
        e.getClientRects().length > 0 && getComputedStyle(e).visibility === 'visible';
      const disabled = e => e.closest('.disabled,[disabled],[aria-disabled=true],[hidden],[inert],[aria-hidden=true]');
      const inMessage = e => e.closest('.rich_text_container,.timeline-content,.item_content,[contenteditable=true]');
      const modals = [...document.querySelectorAll('dialog[open],[role=dialog][aria-modal=true],.modal.show,.ui-dialog[aria-modal=true]')].filter(visible);
      const available = e => modals.every(dialog => dialog.contains(e));
      const permitted = [];
      const target = '#new-'+type+'-block';
      const panels = document.querySelectorAll('#new-itilobject-form > .timeline-item.collapse'+target);
      if (identity.identityConfirmed && panels.length === 1 && !panels[0].matches('.show,.collapsing')) {
        const panel = panels[0];
        const forms = [...panel.querySelectorAll('form')].filter(f => {
          const expected = new URL('front/'+type.toLowerCase()+'.form.php',arg.installation);
          const ids = [...f.elements].filter(e => e.name === 'items_id' || e.name === 'tickets_id');
          return f.method === 'post' && f.action === expected.href && ids.length === 1 && ids[0].value === arg.id
            && f.querySelector('[name=itemtype]')?.value === 'Ticket';
        });
        if (forms.length === 1) {
          const selector = '#itil-footer .timeline-buttons .main-actions .answer-action[data-bs-toggle="collapse"]';
          for (const e of document.querySelectorAll(selector)) {
            if (e.getAttribute('data-bs-target') !== target || e.getAttribute('aria-expanded') === 'true'
                || !available(e) || disabled(e) || inMessage(e) || e.hasAttribute('onclick') || e.hasAttribute('form') || e.hasAttribute('formaction')) continue;
            const button = e.matches('button') && (e.type === 'button' || !e.form && !e.hasAttribute('type'));
            const link = e.matches('a.dropdown-item[href="#"]') && !e.hasAttribute('target');
            if (!(button || link)) continue;
            const menu = link && e.closest('ul.dropdown-menu');
            // With GLPI's split button the menu is initially collapsed. Only its
            // native item with a visible, enabled disclosure button can be activated.
            const toggle = menu?.previousElementSibling;
            const inMenu = link && menu && toggle?.matches('button[type=button][data-bs-toggle=dropdown]')
                && !disabled(toggle) && visible(toggle) && !disabled(menu) && getComputedStyle(menu).display === 'none'
                && [e,e.parentElement].every(n=>getComputedStyle(n).display!=='none' && getComputedStyle(n).visibility==='visible');
            if (visible(e) || inMenu) permitted.push(e);
          }
        }
      }
      const pattern = /^\s*(?:javascript:)?viewAddSubitem([0-9]+)\((["'])(ITILFollowup|TicketTask|Solution)\2\);?\s*$/;
      for (const e of document.querySelectorAll('.timeline_form > ul.timeline_choices > li.'+arg.kind)) {
        const command = pattern.exec(e.getAttribute('onclick') || '');
        if (!command || command[3] !== legacyType || !command[1].startsWith(arg.id) || command[1].length <= arg.id.length
            || !visible(e) || !available(e) || disabled(e) || inMessage(e) || e.closest('form') || e.querySelector('a,button,input')) continue;
        const box = e.closest('.timeline_form').nextElementSibling;
        if (box?.matches('.ajax_box') && box.id === 'viewitem'+command[1] && !box.children.length) permitted.push(e);
      }
      if (arg.activate && permitted.length === 1) permitted[0].click();
      return permitted.length;
    }
    """;

    private async Task<List<(IFrame Frame, TicketFormState State)>> RevealTicketFormAsync(IPage page, TicketReference ticket, string kind,
        List<(IFrame Frame, TicketFormState State)> existing, CancellationToken ct)
    {
        var installation = TicketActionService.Installation(ticket);
        var origin = Origin(ticket.Url);
        object Args(IFrame frame, bool activate) => new { id = ticket.Id, kind, origin, installation, activate, mainTimeline = frame == page.MainFrame };
        var matches = new List<IFrame>();
        foreach (var frame in await TicketFramesAsync(page, ticket, ct))
        {
            var count = await frame.EvaluateAsync<int>(RevealTicketFormScript, Args(frame, false)).WaitAsync(ct);
            if (count > 1) return existing;
            if (count == 1) matches.Add(frame);
        }
        if (matches.Count != 1) return existing;
        var active = matches[0];
        var requestType = kind switch { "task" => "TicketTask", "solution" => "Solution", _ => "ITILFollowup" };
        async Task Guard(IRoute route)
        {
            var req = route.Request;
            var url = new Uri(req.Url);
            var allowed = !req.IsNavigationRequest && url.GetLeftPart(UriPartial.Authority) == origin
                && req.Method == "GET" && req.ResourceType is ("image" or "font" or "stylesheet" or "script")
                && !url.AbsolutePath.Contains(".php", StringComparison.OrdinalIgnoreCase);
            if (!allowed && req.Frame == active && req.Method == "POST" && req.ResourceType is ("xhr" or "fetch")
                && url == new Uri(new Uri(installation), "ajax/timeline.php") && req.PostData is { Length: < 2000 } data)
            {
                try
                {
                    var fields = TicketReferenceResolver.ParseQuery(new Uri(origin + "/?" + data));
                    fields.RemoveAll(f => f.Key == "_glpi_csrf_token");
                    allowed = fields.Count == 5 && fields.Contains(new("action", "viewsubitem")) && fields.Contains(new("type", requestType))
                        && fields.Contains(new("parenttype", "Ticket")) && fields.Contains(new("tickets_id", ticket.Id)) && fields.Contains(new("id", "-1"));
                }
                catch (Exception ex) when (ex is InvalidOperationException or UriFormatException) { allowed = false; }
            }
            if (allowed) await route.FallbackAsync(); else await route.AbortAsync();
        }
        Func<IRoute, Task> guard = Guard;
        ct.ThrowIfCancellationRequested();
        await page.RouteAsync("**/*", guard);
        try
        {
            ct.ThrowIfCancellationRequested();
            EnsureTicketPageIdentity(page, ticket);
            if (await active.EvaluateAsync<int>(RevealTicketFormScript, Args(active, true)).WaitAsync(ct) != 1) return existing;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                existing = await InspectActionFormsAsync(page, ticket, ct);
                if (existing.Any(item => item.State.Kind == kind)) break;
                await Task.Delay(100, ct);
            } while (timer.ElapsedMilliseconds < Math.Min(5000, _ticketDetailTimeoutMilliseconds));
            return existing;
        }
        finally { if (!page.IsClosed) await page.UnrouteAsync("**/*", guard); }
    }
}
