using System.Globalization;
using System.IO;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    private sealed record NativeChoice(string Value, string Label);
    private sealed record LiveControl(string Field, string Operator, List<NativeChoice> Choices, bool Remote);
    private const string LiveFormSelector = "form[name=searchformticket i],form.search-form-container";

    private sealed record NativeTextField(string Field, string History);

    // Reuse the same interpretation of each native selector on discovery and on the returned page.
    // Read option metadata only. No timeline text from the list is evidence for an answer.
    private const string LiveTextFields = """
        (form, criteria) => {
          const clean = s => (s || '').normalize('NFD').replace(/\p{M}/gu,'').toLowerCase().trim().replace(/\s+/g,' ');
          const fields = select => {
            if (!(select instanceof HTMLSelectElement) || select.multiple || select.matches(':disabled') || select.hidden) return [];
            const options = [...select.options];
            const valid = o => /^[1-9]\d{0,4}$/.test(o.value) && !o.hidden && !o.matches(':disabled') &&
              !o.parentElement?.hidden && !o.parentElement?.disabled &&
              !/\b(priv\w*|intern\w*|confidenti\w*)\b/.test(clean([o.label,o.textContent,o.title,o.parentElement?.label].join(' '))) &&
              options.filter(p => Number(p.value) === Number(o.value)).length === 1;
            const result = [];
            for (const [id,label] of [['21',/^(description|contenu|content)$/],['24',/^solution$/]]) {
              if (options.some(o => o.value === id && valid(o) && label.test(clean(o.label)))) result.push({Field:id,History:''});
            }
            const reserved = new Set(['1','2','3','5','7','8','12','15','19','21','24','80']);
            for (const [kind,group] of [['followup',/^(suivis?(?: du ticket)?|(?:ticket )?follow[ -]?ups?)$/],
                                        ['task',/^(taches?(?: du ticket)?|(?:ticket )?tasks?)$/]]) {
              const matches = options.filter(o => o.parentElement instanceof HTMLOptGroupElement &&
                group.test(clean(o.parentElement.label)) && /^(description|contenu|content|texte|text)$/.test(clean(o.label)));
              if (matches.length !== 1) continue;
              const option = matches[0];
              if (valid(option) && !reserved.has(option.value)) result.push({Field:option.value,History:kind});
            }
            return result;
          };
          const controls = form ? [...form.elements] : [];
          if (criteria) return criteria.filter(c => c.history).every(c => {
            const field = controls.filter(e => e.name === c.name + '[field]' && !e.matches(':disabled'));
            const input = controls.filter(e => [c.name + '[value]',c.name + '[value][]'].includes(e.name) && !e.matches(':disabled'));
            return field.length === 1 && field[0].value === c.field && input.length === 1 &&
              input[0] instanceof HTMLInputElement && ['text','search'].includes(input[0].type) &&
              fields(field[0]).some(o => o.Field === c.field && o.History === c.history);
          });
          const lists = controls.filter(e => e instanceof HTMLSelectElement && !e.matches(':disabled') &&
            /^criteria(?:\[\d+\]\[criteria\])*\[\d+\]\[field\]$/.test(e.name)).map(fields);
          return (lists[0] || []).filter(o => lists.every(list => list.some(p => p.Field === o.Field && p.History === o.History)));
        }
        """;
    private const string LiveTextChoices = "arg => {" + LiveFormHelpers + "return (" + LiveTextFields + ")(f); }";
    private const string LiveHistoryResults = "arg => {" + LiveFormHelpers +
        "if(f && !(" + LiveTextFields + ")(f,arg.criteria)) return {Error:'criteria',Total:0,Size:0,Rows:[]};" +
        "return (" + LiveResultScript + ")(arg); }";

    private async Task<List<LiveCriterion>> ResolveLiveCriteriaAsync(RelaisLiveQuery q, IPage initial, IPage page, Uri source, AppSettings settings,
        string scope, Action changed, CancellationToken ct)
    {
        var criteria = new List<LiveCriterion>();
        if (q.Anywhere)
        {
            var fields = await ReadJsonAsync<NativeTextField[]>(initial.MainFrame, LiveTextChoices, new { url = source.AbsoluteUri }, ct);
            // A plain title search also works on portals that do not support nested criteria.
            if (fields.Length == 0 && q.Text.Length > 0 && q.Also.Length == 0)
                return [new LiveCriterion("1", "contains", q.Text), Status()];
            criteria.Add(Status());
            foreach (var (word, index) in new[] { q.Text, q.Also }.Where(word => word.Length > 0).Select((word, index) => (word, index)))
                criteria.AddRange(fields.Prepend(new NativeTextField("1", "")).Select((field, place) =>
                    new LiveCriterion(field.Field, "contains", word, place == 0 ? "AND" : "OR", Group: index + 1, History: field.History)));
            return criteria;
        }
        if (q.Text.Length != 0 && q.Description)
        {
            // Require GLPI itself to identify its description field, then verify the applied criterion on return.
            var description = await initial.EvaluateAsync<bool>("""
                selector => {
                  const fields = [...document.querySelectorAll(selector)].flatMap(f => [...f.querySelectorAll('select[name="criteria[0][field]"]')]);
                  return fields.length === 1 && [...fields[0].options].some(o => o.value === '21' && !o.disabled &&
                    /^(description|contenu|content)$/i.test(o.label.trim()));
                }
                """, LiveFormSelector).WaitAsync(ct);
            if (!description) throw new InvalidOperationException("Le portail ne confirme pas le champ Description. Recherche limitée aux titres.");
            criteria.Add(new("21", "contains", q.Text));
        }
        else if (q.Text.Length != 0) criteria.Add(new("1", "contains", q.Text));
        // GLPI can reset a search to its default active statuses. A title, ID or
        // description does not imply "all". Always send the native status and let
        // LiveResultsAsync reject a missing or substituted choice on every page.
        var status = Status();
        if (status.Value != "all") criteria.Add(status);
        if (q.Priority != null) criteria.Add(new("3", "equals", q.Priority.Value.ToString(CultureInfo.InvariantCulture)));
        var named = new List<(string, string)> { ("2", q.TicketId), ("5", q.Technician), ("8", q.Group), ("80", q.Entity), ("7", q.Category) };
        foreach (var (value, site) in new[] { (q.Location, true), (q.Equipment, false) })
        {
            if (value.Length == 0) continue;
            // Do not assume a column id for a portal-specific relation. Require a single
            // native labelled field and resolve its authorised dropdown exactly like a group.
            var field = await initial.EvaluateAsync<string>("""
                ({selector,site}) => {
                  const fields=[...document.querySelectorAll(selector)].flatMap(f=>[...f.querySelectorAll('select[name="criteria[0][field]"]')]);
                  if(fields.length!==1)return '';
                  const pattern=site?/^(lieu|site|localisation|location)$/i:/^(équipements?|matériel|éléments? associés?|associated items?|equipment)$/i;
                  const found=[...fields[0].options].filter(o=>!o.disabled&&!o.hidden&&/^\d{1,5}$/.test(o.value)&&pattern.test(o.label.trim()));
                  return found.length===1 ? found[0].value : '';
                }
                """, new { selector = LiveFormSelector, site }).WaitAsync(ct);
            if (field.Length == 0 || field is "1" or "2" or "3" or "5" or "7" or "8" or "12" or "15" or "21" or "80")
                throw new InvalidDataException("Le portail ne confirme pas ce filtre. Les extraits restent filtrés dans l’assistant.");
            named.Add((field, value));
        }
        foreach (var (field, label) in named)
        {
            if (label.Length == 0) continue;
            var id = field == "2";
            var observation = await ReadControl(initial, field);
            if (observation.Field != field || !id && (observation.Remote || observation.Choices.All(c => !SameLabel(c.Label, label))))
            {
                // Ask the verified native GET form to render this criterion. GLPI
                // supplies its number operator or authorized value dropdown.
                changed();
                var control = new LiveCriterion(field, id ? "contains" : "equals", id ? label : "0");
                var probe = source.AbsoluteUri + "?" + string.Join('&', LiveSearchPairs([control, status], 0));
                await LiveGotoAsync(page, probe, settings, ct); await CheckLiveScopeAsync(page, source, scope, ct);
                observation = await ReadControl(page, field);
                if ((observation.Field == "" || !id && !observation.Remote && observation.Choices.All(c => !SameLabel(c.Label, label)))
                    && await LiveFormSettledAsync(page, ct)) observation = await ReadControl(page, field);
                if (!id && observation.Remote)
                {
                    if (!await RelaisFindSelect2Async(page, source, label, ct))
                        throw new InvalidDataException(UnknownLabel(field, label));
                    observation = await ReadControl(page, field);
                }
            }
            if (observation.Field != field || observation.Operator == "")
                throw new InvalidDataException("GLPI ne propose pas ce critère et son opérateur natif.");
            if (id) criteria.Add(new(field, observation.Operator, label));
            else
            {
                var matches = observation.Choices.Where(c => SameLabel(c.Label, label) && c.Value.Length is > 0 and <= 20
                    && c.Value.All(char.IsAsciiDigit)).ToArray();
                if (matches.Length != 1) throw new InvalidDataException(UnknownLabel(field, label));
                criteria.Add(new(field, "equals", matches[0].Value, Label: matches[0].Label));
            }
        }
        // Preserve the first field for native ID and dropdown controls. The status
        // also provides the positive first term required by a lone AND NOT date.
        if (status.Value == "all") criteria.Add(status);
        // GLPI's before is strictly less than. NOT before the first day and
        // before the following midnight include the full interval in GLPI's locale.
        if (q.DateFrom != "") criteria.Add(new("15", "lessthan", q.DateFrom, "AND NOT"));
        if (q.DateTo != "") criteria.Add(new("15", "lessthan", DateOnly.ParseExact(q.DateTo, "yyyy-MM-dd", CultureInfo.InvariantCulture)
            .AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        return criteria;

        LiveCriterion Status() => new("12", "equals", q.StatusCode?.ToString(CultureInfo.InvariantCulture)
            ?? (q.StatusGroup switch { "active" => "notold", "closed" => "old", "" => "all",
                _ => throw new InvalidDataException("Le groupe de statuts GLPI est invalide.") }));
        Task<LiveControl> ReadControl(IPage p, string key) => ReadJsonAsync<LiveControl>(p.MainFrame, LiveControlScript,
            new { field = key, url = source.AbsoluteUri }, ct);
        static bool SameLabel(string a, string b) => string.Equals(a.Trim().Normalize(), b.Trim().Normalize(), StringComparison.OrdinalIgnoreCase);
        // The refusal names the filter and the label, so the operator knows which word GLPI does not offer.
        static string UnknownLabel(string field, string label) => "Le libellé « " + (label.Length <= 80 ? label : label[..80] + "…") + " » demandé pour "
            + field switch { "5" => "le technicien", "8" => "le groupe", "80" => "l’entité", "7" => "la catégorie", _ => "le site ou le matériel" } + " est absent ou ambigu dans les choix GLPI autorisés.";
    }

    private static async Task<bool> RelaisFindSelect2Async(IPage page, Uri source, string label, CancellationToken ct)
    {
        var prefix = source.AbsolutePath[..^"front/ticket.php".Length] + "ajax/";
        bool IsResponse(IResponse response)
        {
            if (!Uri.TryCreate(response.Url, UriKind.Absolute, out var u) || !TicketReferenceResolver.SameOrigin(u, source)
                || !new[] { prefix + "getDropdownUsers.php", prefix + "getDropdownValue.php" }.Contains(u.AbsolutePath, StringComparer.OrdinalIgnoreCase)
                || response.Status != 200 || response.Request.ResourceType is not ("xhr" or "fetch")) return false;
            var query = response.Request.Method == "POST" ? response.Request.PostData : u.Query.TrimStart('?');
            if (query is null || query.Length > 65536) return false;
            return query.Split('&').Any(pair => pair.StartsWith("searchText=", StringComparison.Ordinal)
                && System.Net.WebUtility.UrlDecode(pair["searchText=".Length..]) == label);
        }
        var picker = page.Locator(LiveFormSelector).Locator("select:is([name='criteria[0][value]'],[name='criteria[0][value][]']) + .select2-container .select2-selection");
        if (await picker.CountAsync().WaitAsync(ct) != 1) return false;
        await picker.ClickAsync(new() { Timeout = 3000 }).WaitAsync(ct);
        var menu = page.Locator(".select2-container--open .select2-dropdown");
        if (await menu.CountAsync().WaitAsync(ct) != 1) return false;
        var search = menu.Locator("input.select2-search__field");
        var list = menu.Locator(".select2-results > ul.select2-results__options");
        if (await list.CountAsync().WaitAsync(ct) != 1) return false;
        var more = list.Locator(".select2-results__option--load-more");
        var exact = list.Locator("li.select2-results__option[aria-selected],li.select2-results__option--selectable").Filter(new() {
            HasTextRegex = new System.Text.RegularExpressions.Regex(@"^\s*" + System.Text.RegularExpressions.Regex.Escape(label) + @"\s*$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase) });
        try
        {
            if (await search.CountAsync().WaitAsync(ct) == 1 && await search.IsVisibleAsync().WaitAsync(ct))
            {
                var response = await page.RunAndWaitForResponseAsync(() => search.FillAsync(label, new() { Timeout = 3000 }),
                    IsResponse, new() { Timeout = 5000 }).WaitAsync(ct);
                await response.FinishedAsync().WaitAsync(ct);
            }
            // Select2 appends to this same list. Resolve an exact label across
            // up to three native option pages, including homonyms in later pages.
            for (var optionPage = 1; optionPage <= 3; optionPage++)
            {
                await list.Locator(".loading-results").First.WaitForAsync(new() { State = WaitForSelectorState.Hidden, Timeout = 3500 }).WaitAsync(ct);
                await list.Locator("li.select2-results__option:not(.loading-results)").First.WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = 3500 }).WaitAsync(ct);
                var count = await exact.CountAsync().WaitAsync(ct);
                if (count > 1) return false;
                if (await more.CountAsync().WaitAsync(ct) == 0)
                {
                    if (count != 1 || await exact.Locator("a,button,input").CountAsync().WaitAsync(ct) != 0) return false;
                    await exact.ClickAsync(new() { Timeout = 3000 }).WaitAsync(ct); return true;
                }
                if (optionPage == 3) return false;
                var before = await list.Locator("li[aria-selected],li.select2-results__option--selectable").CountAsync().WaitAsync(ct);
                var response = await page.RunAndWaitForResponseAsync(async () => {
                    await list.EvaluateAsync("e=>{e.scrollTop=e.scrollHeight;e.dispatchEvent(new Event('scroll'));}");
                }, IsResponse, new() { Timeout = 3500 }).WaitAsync(ct);
                await response.FinishedAsync().WaitAsync(ct);
                await using var rendered = await page.WaitForFunctionAsync("""
                    before => { const ul=document.querySelector('.select2-container--open .select2-dropdown .select2-results > ul');
                    return ul && (!ul.querySelector('.select2-results__option--load-more') || ul.querySelectorAll('li[aria-selected],li.select2-results__option--selectable').length>before); }
                    """, before, new() { Timeout = 3500 }).WaitAsync(ct);
            }
        }
        catch (TimeoutException) { return false; }
        return false;
    }

    private static async Task<bool> LiveFormSettledAsync(IPage page, CancellationToken ct)
    {
        // GLPI 9.5 inserts the actual date control from ajax/genericdate.php
        // after DOMContentLoaded. A stable native form with different values fails immediately.
        const string busy = "()=>document.readyState==='loading'||Number(window.jQuery?.active||0)>0||!!document.querySelector('[aria-busy=true]')";
        if (!await page.EvaluateAsync<bool>(busy).WaitAsync(ct)) return false;
        try
        {
            await using var settled = await page.WaitForFunctionAsync("()=>!(" + busy + ")()", null, new() { Timeout = 4000 }).WaitAsync(ct);
            return true;
        }
        catch (TimeoutException) { return false; }
    }

    private sealed record LiveEntry(string Id, string? Status);
    private sealed record LiveReadResult(string Error, int Total, int Size, List<RelaisLiveHit> Rows,
        bool Narrowed = false, int Offset = 0, List<LiveEntry>? Entries = null);
    private static async Task<LiveRows> LiveResultsAsync(IPage page, Uri source, List<LiveCriterion> criteria, int nativeStart, int start, int take, CancellationToken ct,
        bool automatic = false)
    {
        if (!TargetUrlPolicy.SamePage(page.Url, source.AbsoluteUri)) throw new InvalidOperationException("La réponse GLPI ne provient pas de la liste des tickets.");
        var script = criteria.Any(c => c.History.Length > 0) ? LiveHistoryResults : LiveResultScript;
        async Task<LiveReadResult> Read()
        {
            var result = await ReadJsonAsync<LiveReadResult>(page.MainFrame, script, new
            {
#if GLPI_PILOT_RUST
                rust = true,
#endif
                url = source.AbsoluteUri, nativeStart, start,
                take, cap = RelaisNativePageCap, criteria = criteria.Zip(LiveNames(criteria), (c, at) => new
                    { name = at.Name, group = at.Group, field = c.Field, op = c.Operator, value = c.Value, link = c.Link, label = c.Label, history = c.History }).ToArray()
            }, ct);
#if GLPI_PILOT_RUST
            if (result.Error.Length == 0)
            {
                if (result.Entries == null || !TargetUrlPolicy.SamePage(page.Url, source.AbsoluteUri))
                    throw new InvalidOperationException("La liste des tickets a changé.");
                var error = RustInterop.Call<string>(new
                {
                    kind = "glpiList", facts = new
                    {
                        nativeStart, observedStart = result.Offset, start, take, result.Total, result.Size,
                        result.Entries, selected = result.Rows.Select(r => r.Id),
                        ticket = criteria.SingleOrDefault(c => c.Field == "2")?.Value,
                        status = criteria.SingleOrDefault(c => c.Field == "12")?.Value
                    }
                });
                result = result with { Error = error };
            }
#endif
            return result;
        }
        var response = await Read();
        if (response.Error is "criteria" or "pager" or "shift" && await LiveFormSettledAsync(page, ct)) response = await Read();
        if (automatic && response.Error == "shift")
            throw new TicketSyncDriftException("La page renvoyée par GLPI ne correspond plus à la position demandée.");
        if (automatic && response.Error == "rights")
            throw new TicketSyncScopeException("La session GLPI ne permet pas de lire cette liste de tickets.");
        if (response.Error is "criteria" or "mismatch" && criteria.Any(c => c.Field == "19"))
            throw new TicketSyncFilterException("GLPI n’a pas confirmé le filtre de dernière modification. Aucune page de ce filtre n’est validée.");
        if (response.Error != "")
            throw new InvalidOperationException(response.Error switch
            {
                "criteria" => "GLPI n’a pas confirmé les filtres demandés dans son formulaire de recherche.",
                "rights" => "La session GLPI ne permet pas de lire cette liste de tickets.",
                "limit" => "La page GLPI dépasse la limite de consultation de 1 000 lignes.",
                "mismatch" => "Les tickets affichés contredisent les filtres confirmés par GLPI.",
                "search" => "GLPI signale une erreur pendant cette recherche.",
                _ => "Le total ou la plage des tickets ne sont pas vérifiables dans cette page GLPI."
            });
        return new(response.Total, response.Size, response.Rows, response.Narrowed);
    }
}
