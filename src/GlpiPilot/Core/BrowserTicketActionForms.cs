using System.Text.Json;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    private sealed class TicketFormState
    {
        public string Selector { get; set; } = "";
        public string Kind { get; set; } = "";
        public string ActionPath { get; set; } = "";
        public string Destination { get; set; } = "";
        public string FieldName { get; set; } = "";
        public string SubmitSelector { get; set; } = "";
        public string FieldSelector { get; set; } = "";
        public string SubmitName { get; set; } = "";
        public string SubmitValue { get; set; } = "";
        public string Current { get; set; } = "";
        public string Structure { get; set; } = "";
        public string Snapshot { get; set; } = "";
        public string OtherFields { get; set; } = "";
        public string Visibility { get; set; } = "";
        public string EditorId { get; set; } = "";
        public bool HiddenSelectWidget { get; set; }
        public List<TicketActionChoice> Choices { get; set; } = new();
    }
    private static readonly JsonSerializerOptions ActionJson = new() { PropertyNameCaseInsensitive = true };
    // Fixed implementation; neither settings nor adapters may supply JavaScript.
    private const string InspectActionFormsScript = """
    arg => {
      const visible = e => !!e && !e.closest('[hidden],[aria-hidden="true"]') && !!(e.offsetWidth || e.offsetHeight || e.getClientRects().length) && getComputedStyle(e).visibility !== 'hidden';
      const norm = s => String(s ?? '').replace(/\s+/g,' ').trim();
      const installation = new URL(arg.installation);
      if (location.origin !== installation.origin) return JSON.stringify([]);
      const destinations = {
        'ticket.form.php': 'ticket', 'ticket_user.form.php': 'assignment', 'ticket_group.form.php': 'assignment',
        'tickettask.form.php': 'task', 'itilfollowup.form.php': 'followup', 'itilsolution.form.php': 'solution'
      };
      const actorFields = ['users_id','groups_id','_users_id_assign','_groups_id_assign'];
      const ticketFields = ['status','priority','name','content','type','impact','urgency','actiontime','date','date_mod','solvedate','closedate',
        'time_to_resolve','time_to_own','internal_time_to_resolve','internal_time_to_own','locations_id','itilcategories_id',
        'requesttypes_id','tickettemplates_id','_tickettemplates_id','_skip_default_actor','_read_date_mod','global_validation',
        'slas_id_tto','slas_id_ttr','olas_id_tto','olas_id_ttr','is_recursive','_from_helpdesk','_predefined_fields',...actorFields];
      const fieldsByForm = {
        ticket: ticketFields, assignment: ['type', ...actorFields], followup: ['content','is_private','requesttypes_id','itilfollowuptemplates_id','_no_message_link','_status','pending','pendingreasons_id','followup_frequency','followups_before_resolution','kb_linked_id','_fup_to_kb'],
        task: ['content','is_private','taskcategories_id','actiontime','state','users_id_tech','groups_id_tech','plan[begin]','plan[end]','_no_message_link','date','tasktemplates_id','_status','pending','pendingreasons_id','followup_frequency','followups_before_resolution','kb_linked_id','_task_to_kb'],
        solution: ['content','solutiontypes_id','solutiontemplates_id','_no_message_link','_sol_to_kb','kb_linked_id']
      };
      const css = e => { const id=e.getAttribute('id'); if(id && document.querySelectorAll('#'+CSS.escape(id)).length===1) return '#'+CSS.escape(id); const parts=[]; for(let p=e;p && p!==document.documentElement;p=p.parentElement) { const siblings=[...p.parentElement.children].filter(x=>x.tagName===p.tagName); parts.unshift(p.tagName.toLowerCase()+':nth-of-type('+(siblings.indexOf(p)+1)+')'); } return 'html>'+parts.join('>'); };
      const result=[];
      for(const form of [...document.forms].slice(0,100)) {
        if (!visible(form) || form.target && form.target !== '_self') continue;
        // On 9.5 the processing tab can replace the ticket header form. A
        // new subform must then belong to the native timeline's AJAX container.
        if (arg.timelineOnly && !form.closest('#tabsbody .ajax_box[id^="viewitem"]')) continue;
        let url;
        try { url = new URL(form.action, location.href); } catch { continue; }
        if(url.origin!==installation.origin || url.username || url.password || url.hash || form.method.toLowerCase()!=='post') continue;
        const file=url.pathname.split('/').pop(), formKind=destinations[file];
        if(!Object.hasOwn(destinations,file) || url.pathname!==installation.pathname+'front/'+file) continue;
        if(url.search && !(formKind==='ticket' && [...url.searchParams].length===1 && url.searchParams.get('id')===arg.id)) continue;
        let controls=[...form.elements].filter(e=>e.name && !e.matches(':disabled'));
        if(controls.length>500 || controls.some(e=>e.type==='password' || e.type==='file' && e.files.length)) continue;
        const field=n=>controls.filter(e=>e.name===n);
        const raw=n=>field(n).length===1 ? field(n)[0].value : '';
        const ticketIds = ['tickets_id', ...(raw('itemtype')==='Ticket'?['items_id']:[]), ...(formKind==='ticket'?['id']:[])].flatMap(n=>field(n).map(e=>String(e.value)));
        if(!ticketIds.length || ticketIds.some(id=>id!==arg.id) || formKind==='ticket' && raw('id')!==arg.id) continue;
        if(field('itemtype').some(e=>e.value!=='Ticket') || formKind!=='ticket' && field('id').some(e=>!['','0'].includes(e.value))) continue;
        if(formKind==='assignment' && raw('type')!=='2') continue;
        const allowed=new Set(['id','tickets_id','items_id','itemtype','entities_id', ...fieldsByForm[formKind]]);
        const submitNames=formKind==='ticket'?['update']:formKind==='solution'?['add']:formKind==='assignment'?['add','update','_add']:['add','_add'];
        const submit=controls.filter(e=>e.type==='submit' && (e.tagName==='BUTTON'||e.tagName==='INPUT') && visible(e)
          && submitNames.includes(e.name) && e.getAttribute('aria-disabled')!=='true'
          && !/delete|purge|supprimer|remove/i.test(e.value+' '+e.innerText)
          && (formKind==='solution' || !/résoudre|solve/i.test(e.value+' '+e.innerText)));
        if(submit.length!==1 || submit[0].hasAttribute('formaction') && new URL(submit[0].formAction).href!==url.href || submit[0].getAttribute('formmethod') || submit[0].getAttribute('formtarget') && submit[0].getAttribute('formtarget')!=='_self') continue;
        controls=controls.filter(e=>!['submit','button','reset','file'].includes(e.type));
        if(controls.some(e=>!allowed.has(e.name) && !/^(?:_glpi_csrf_token|csrf(?:_token)?|_token|token)$/i.test(e.name))) continue;
        const publicFields=controls.filter(e=>allowed.has(e.name));
        const statusRadios=publicFields.filter(e=>e.name==='_status');
        if(statusRadios.length && (statusRadios.filter(e=>e.checked).length!==1
          || statusRadios.some(e=>e.type!=='radio'|| !e.closest('.x-split-button .x-button-drop-menu') || e.checked!==e.defaultChecked))) continue;
        if(publicFields.some(e=>['_sol_to_kb','_fup_to_kb','_task_to_kb','kb_linked_id','pending'].includes(e.name)
          && (!['checkbox','radio'].includes(e.type) || e.checked) && !['','0'].includes(e.value))) continue;
        // GLPI sends a hidden 0, then the ticked box: the last value sent is the one it keeps.
        const privacy=publicFields.filter(e=>e.name==='is_private'), sent=privacy.filter(e=>!['checkbox','radio'].includes(e.type) || e.checked).map(e=>e.value).at(-1);
        const visibility=!privacy.length ? '' : sent==='1' ? 'private' : sent===undefined || sent==='0' ? 'public' : '';
        const isSelect=e=>e.tagName==='SELECT' && !e.multiple;
        const actors=publicFields.filter(e=>actorFields.includes(e.name) && isSelect(e));
        const primary=formKind==='ticket' ? publicFields.filter(e=>['status','priority'].includes(e.name) && isSelect(e)).concat(actors.length===1 ? actors : [])
          : formKind==='assignment' ? actors : publicFields.filter(e=>e.name==='content' && e.tagName==='TEXTAREA');
        if(formKind!=='ticket' && primary.length!==1) continue;
        for(const input of primary) {
          if(field(input.name).length!==1 || input.readOnly || input.getAttribute('aria-disabled')==='true' || input.hasAttribute('onchange') && /submit\s*\(/i.test(input.getAttribute('onchange'))) continue;
          const kind=formKind==='ticket' ? (actorFields.includes(input.name)?'assignment':input.name) : formKind;
          let editorId='', hiddenSelectWidget=false;
          if(!visible(input) && input.tagName==='SELECT') {
            const widgets=[input.previousElementSibling,input.nextElementSibling,input.id?document.getElementById('s2id_'+input.id):null].filter(Boolean);
            hiddenSelectWidget=input.matches('.select2-hidden-accessible,.select2-offscreen,[data-select2-id]') && widgets.some(widget=>widget.matches('.select2,.select2-container')&&form.contains(widget)&&visible(widget));
            if(!hiddenSelectWidget) continue;
          }
          if(!visible(input) && !hiddenSelectWidget) {
            if(input.tagName!=='TEXTAREA' || !input.id) continue;
            const editor=window.tinymce?.get(input.id), iframe=document.getElementById(input.id+'_ifr');
            if(!editor || !iframe || !visible(iframe) || !form.contains(iframe) || !iframe.contentDocument?.body?.isContentEditable) continue;
            editorId=input.id;
          }
          const value=e=>e===input && editorId ? window.tinymce.get(editorId).getContent({format:'text'}) : e.type==='checkbox'||e.type==='radio' ? (e.checked?e.value:'(non coché)') : e.multiple ? JSON.stringify([...e.selectedOptions].map(o=>o.value)) : e.value;
          const choices=input.tagName==='SELECT' ? [...input.options].filter(o=>!o.disabled && !o.hidden && !o.closest('optgroup[disabled]') && /^\d+$/.test(o.value) && o.value!=='0').slice(0,2000).map(o=>({value:o.value,label:norm(o.textContent)})) : [];
          if(new Set(choices.map(c=>c.value)).size!==choices.length) continue;
          const structure=JSON.stringify({kind,path:url.pathname,...(url.search ? {query:'ticket-id'} : {}),fields:publicFields.map(e=>[e.name,e.tagName,e.type,!!e.multiple, ['itemtype','type'].includes(e.name)?e.value:'']).sort(),submit:[submit[0].name,submit[0].value]});
          const snapshot=JSON.stringify(publicFields.map(e=>[e.name,value(e)]));
          const other=publicFields.filter(e=>e!==input && !['id','tickets_id','items_id','itemtype','type'].includes(e.name)).map(e=>e.name+' : '+(e.tagName==='SELECT'?norm(e.selectedOptions[0]?.textContent):value(e))).join('\n') || 'Aucun autre champ métier.';
          if(other.length>18000 || value(input).length>20000) continue;
          result.push({selector:css(form),kind,actionPath:url.pathname,destination:url.href,submitSelector:css(submit[0]),fieldSelector:css(input),fieldName:input.name,submitName:submit[0].name,submitValue:submit[0].value,current:value(input),structure,snapshot,otherFields:other,visibility,editorId,hiddenSelectWidget,choices});
        }
      }
      return JSON.stringify(result);
    }
    """;

    private async Task<List<(IFrame Frame, TicketFormState State)>> InspectActionFormsAsync(IPage page, TicketReference ticket, CancellationToken ct)
    {
        EnsureTicketPageIdentity(page, ticket);
        var output = new List<(IFrame, TicketFormState)>();
        foreach (var frame in await TicketFramesAsync(page, ticket, ct))
        {
            var inspection = await ReadTicketJsonAsync<TicketDomInspection>(frame, "arg => window.__glpiPilotTicket.inspect(arg)", new { id = ticket.Id, origin = Origin(ticket.Url), selectors = Array.Empty<string>() }, ct);
            if (inspection.WrongId || inspection.Authentication || !inspection.IdentityConfirmed && frame != page.MainFrame) continue;
            var json = await frame.EvaluateAsync<string>(InspectActionFormsScript,
                new { id = ticket.Id, installation = TicketActionService.Installation(ticket), timelineOnly = !inspection.IdentityConfirmed }).WaitAsync(ct);
            var forms = JsonSerializer.Deserialize<List<TicketFormState>>(json, ActionJson) ?? new();
            output.AddRange(forms.Where(state => inspection.IdentityConfirmed || state.Kind is "followup" or "task" or "solution").Select(state => (frame, state)));
        }
        EnsureTicketPageIdentity(page, ticket);
        return output;
    }

    private const string ActionReadbackScript = """
    arg => {
      const norm = s => String(s??'').replace(/\s+/g,' ').trim();
      const visible=e=>!!e&&!e.closest('[hidden],[aria-hidden="true"]')&&!!(e.offsetWidth||e.offsetHeight||e.getClientRects().length);
      const legacy = { followup:'.ITILFollowup', task:'.ITILTask,.TicketTask', solution:'.ITILSolution,.Solution' }[arg.kind];
      const modern = { followup:'ITILFollowup', task:'TicketTask', solution:'ITILSolution' }[arg.kind];
      if (!legacy || !modern) return JSON.stringify([]);
      const nodes = [...document.querySelectorAll('.h_item')].filter(item => item.querySelector(legacy))
        .map(item => [...item.children].find(e => e.matches('.h_content') && e.matches(legacy)) || item);
      const selector = '.timeline-item[data-itemtype="'+modern+'"],.timeline-item[data-type="'+arg.kind+'"]'
        + (arg.kind === 'solution' ? ',.timeline-item.ITILSolution' : '');
      nodes.push(...document.querySelectorAll(selector));
      return JSON.stringify(nodes.filter(visible).map(e => {
        const id=e.getAttribute('data-items-id') || e.getAttribute('data-id') || e.id || (e.matches('.h_content') ? e.parentElement.id : '');
        const body=e.querySelector('.rich_text_container') || e.querySelector('.item_content') || e.querySelector('.timeline-content');
        return {id, text:norm(body?.innerText)};
      }).filter(entry => entry.id && entry.text));
    }
    """;
    private sealed record ActionReadbackEntry(string Id, string Text);
    private async Task<IReadOnlyList<ActionReadbackEntry>> ReadActionEvidenceAsync(IPage page, TicketReference ticket, string kind, CancellationToken ct)
    {
        var entries = new List<ActionReadbackEntry>();
        foreach (var frame in await TicketFramesAsync(page, ticket, ct))
        {
            var json = await frame.EvaluateAsync<string>(ActionReadbackScript, new { kind }).WaitAsync(ct);
            entries.AddRange(JsonSerializer.Deserialize<List<ActionReadbackEntry>>(json, ActionJson) ?? new());
        }
        EnsureTicketPageIdentity(page, ticket); return entries;
    }
}
