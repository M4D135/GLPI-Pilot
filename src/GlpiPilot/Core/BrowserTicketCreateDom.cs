namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    // Both the central interface and the self-service form use the native "add" submitter.
    // Inspect only the ticket form in the main document. Other forms on this page include searches,
    // massive actions and actor changes, including in an ordinary GLPI 10 installation.
    private const string CreateFormScript = """
        a => {
          const visible=e=>!!e&&!!e.getClientRects().length&&!e.closest('[hidden],[aria-hidden=true]')&&getComputedStyle(e).visibility!=='hidden';
          const clean=s=>(s||'').replace(/\s+/g,' ').trim();
          // Return only fixed codes for errors. During inspection, wait for the native redirect,
          // asynchronous tabs and TinyMCE. A final read distinguishes missing controls from a slow page.
          const fail=Problem=>{
            if(a.mode==='submit')throw Error('Formulaire modifié');
            return {Problem};
          };
          const wait=code=>a.mode==='inspect'?null:fail(code);
          const help=location.href===a.base+'helpdesk.public.php?create_ticket=1';
          const central=['','?id=0','?id=-1'].some(q=>location.href===a.base+'ticket.form.php'+q);
          if(document.querySelector('input[type=password]:not([hidden]),input[autocomplete=one-time-code]:not([hidden])'))return fail('session');
          if(!central&&!help)return wait(location.origin!==new URL(a.base).origin||/\/(?:index|login|login_sso)\.php$/.test(location.pathname)?'session':'redirect');
          if(document.readyState==='loading')return wait('loading');
          const destination=help?'tracking.injector.php':'ticket.form.php';
          // Named controls can shadow form.action and form.elements. Native getters include
          // the footer button linked through form="itil-form" without searching unrelated forms.
          const native=(f,key)=>Object.getOwnPropertyDescriptor(HTMLFormElement.prototype,key).get.call(f);
          const renderedForm=f=>visible(f)||getComputedStyle(f).display==='contents'&&!f.closest('[hidden],[aria-hidden=true]')&&getComputedStyle(f).visibility!=='hidden';
          const forms=[...document.forms].filter(renderedForm).map(f=>({f,c:[...native(f,'elements')].filter(e=>e.name&&!e.matches(':disabled'))}))
            .filter(({f,c})=>f.getAttribute('id')==='itil-form'||['name','content','add'].filter(n=>c.some(e=>e.name===n)).length>=2);
          if(!forms.length) {
            if([...document.querySelectorAll('.alert-danger,.error_msg,[role=alert]')].some(e=>visible(e)&&/pas (?:les? )?droits?|accès refusé|permission denied|access denied|no permission/i.test(e.innerText)))return fail('denied');
            return wait(document.readyState!=='complete'||window.jQuery?.active>0?'loading':'missing');
          }
          if(forms.length!==1)return fail('ambiguous');
          const {f,c}=forms[0],get=n=>c.find(e=>e.name===n),count=n=>c.filter(e=>e.name===n).length;
          const action=native(f,'action'),target=native(f,'target');
          if(native(f,'method')!=='post'||action!==a.base+destination||(target&&target!=='_self'))return fail('destination');
          if(c.some(e=>e.name==='id'&&!['','0','-1'].includes(e.value)||['update','delete','purge','restore'].includes(e.name)))return fail('existing');
          if(['id','name','content','add','_glpi_csrf_token'].some(n=>count(n)>1))return fail('ambiguous');
          const token=get('_glpi_csrf_token');
          if(!token||token.type!=='hidden'||!token.value.trim())return wait('csrf');
          if(f.matches('[aria-busy=true]')||[...f.querySelectorAll('[aria-busy=true]')].some(visible))return wait('loading');
          const title=get('name'),body=get('content'),submit=get('add');
          if(!title||!body||title.form!==f||body.form!==f||!title.matches('input,textarea')||title.tagName==='INPUT'&&title.type!=='text'
            ||!visible(title)||title.readOnly||body.tagName!=='TEXTAREA'||body.readOnly)return wait('fields');
          if(!visible(submit)||submit.type!=='submit'||submit.getAttribute('aria-disabled')==='true')return wait('button');
          if(submit.hasAttribute('formnovalidate')
            ||!['BUTTON','INPUT'].includes(submit.tagName)||submit.hasAttribute('formaction')||submit.hasAttribute('formtarget')
            ||submit.hasAttribute('formmethod')||submit.hasAttribute('formenctype')||submit.form!==f)return fail('destination');
          const ed=body.id&&(window.tinymce||window.tinyMCE)?.get?.(body.id);
          const frame=ed&&(ed.iframeElement||document.getElementById(body.id+'_ifr'));
          const rich=!!frame&&f.contains(frame)&&visible(frame)&&frame.contentDocument?.body?.isContentEditable
            &&ed.getElement?.()===body&&ed.getBody?.()===frame.contentDocument.body&&ed.initialized!==false;
          if(!rich&&(ed||!visible(body)))return wait('editor');
          const labels={entities_id:'Entité',itilcategories_id:'Catégorie',type:'Type',requesttypes_id:'Source de la demande',
            priority:'Priorité',urgency:'Urgence',impact:'Impact',status:'Statut',date:"Date d’ouverture",
            locations_id:'Lieu',_users_id_requester:'Demandeur',_users_id_recipient:'Auteur',
            _users_id_assign:'Technicien',_groups_id_assign:'Groupe attribué',_users_id_observer:'Observateur'};
          const fs=[],snapshot=[];
          const roles={requester:'Demandeur',assign:'Attribué à',observer:'Observateur'};
          for(const actor of f.querySelectorAll('select[data-actor-type]')) {
            const label=roles[actor.dataset.actorType];
            if(!label||actor.matches(':disabled'))continue;
            if(actor.required&&![...actor.selectedOptions].some(o=>!o.disabled&&!o.hidden&&o.value))return fail('required.actor');
            for(const option of actor.selectedOptions) {
              if(option.disabled||option.hidden)continue;
              const value=clean(option.dataset.text||option.label);
              if(value)fs.push({Label:label,Value:value.slice(0,350)});
            }
          }
          if([...native(f,'elements')].some(e=>e!==title&&e!==body&&e.willValidate&&!e.validity.valid&&!e.name))
            return fail('required');
          const textBody=()=>rich?ed.getContent({format:'text'}):body.value;
          // File pickers (including GLPI's empty multiple attachment control) and email
          // inputs can also have the "multiple" attribute. Only selects have selectedOptions.
          const read=e=>e.type==='checkbox'||e.type==='radio'?(e.checked?e.value:''):e.tagName==='SELECT'&&e.multiple?JSON.stringify([...e.selectedOptions].map(o=>o.value)):e.value;
          for(const e of c) {
            if(e.type==='password')return fail('session');
            if(e.name==='_type'&&e.value==='Helpdesk')return fail('fields');
            if(e.type==='file'&&e.files.length||(['_promoted_fup_id','_promoted_task_id','_from_items_id','_tickets_id','tickets_id','_problems_id','problems_id','_projecttasks_id','_link[tickets_id_2]'].includes(e.name)
              ||/^_(?:filename|tag_filename)(?:\[.*\])?$/.test(e.name))&&e.value&&e.value!=='0')
              return fail('linked');
            if(/token|password|secret|authentic|nonce|credential|api.?key/i.test(e.name))continue;
            const key=e.name.replace(/\[\]$/,''); const raw=read(e)??'';
            if(!['name','content'].includes(e.name))snapshot.push([e.name,e.tagName,e.type,raw]);
            if(['name','content','add'].includes(e.name)||e.type==='submit')continue;
            const mandatory=e.required||e.getAttribute('aria-required')==='true';
            if(!e.validity?.valid&&e.willValidate || mandatory&&key==='itilcategories_id'&&raw==='0'
              ||e.getAttribute('aria-required')==='true'&&(!raw||e.tagName==='SELECT'&&e.multiple&&!e.selectedOptions.length))
              return fail(key==='itilcategories_id'?'required.category':key==='_users_id_requester'?'required.actor':'required');
            if(e.type==='file')continue;
            const rendered=visible(e)||[e.nextElementSibling,e.previousElementSibling].some(w=>w?.matches('.select2,.select2-container')&&visible(w));
            const label=labels[key]||(rendered&&clean(e.labels?.[0]?.innerText));
            if(!label||!raw)continue;
            const value=e.tagName==='SELECT'?[...e.selectedOptions].map(o=>clean(o.label)).join(', '):raw;
            if(value)fs.push({Label:label,Value:value.slice(0,350)});
          }
          if(a.mode==='fill') {
            if(title.maxLength>=0&&a.title.length>title.maxLength||body.maxLength>=0&&a.description.length>body.maxLength)return fail('length');
            title.value=a.title;
            if(rich) {
              const lines=a.description.split('\n'),host=document.createElement('div');
              for(let i=0;i<lines.length;i++){if(i)host.append(document.createElement('br'));host.append(document.createTextNode(lines[i]));}
              ed.setContent(host.innerHTML);ed.save();
            } else body.value=a.description;
          }
          const data={Problem:'',Action:action,Snapshot:JSON.stringify(snapshot),Fields:fs,Title:title.value,Description:textBody(),TitleMax:title.maxLength,BodyMax:body.maxLength};
          if(a.mode==='submit') {
            if(!f.checkValidity()||data.Title!==a.title||data.Description.replace(/\r\n/g,'\n')!==a.description||data.Snapshot!==a.snapshot)
              throw Error('Formulaire modifié');
            submit.click(); // native handler, browser validation, CSRF, encoding and clicked submitter all stay intact.
          }
          return data;
        }
        """;

    private const string CreateReceiptLinkScript = """
        base => {
          const eligible=[...document.querySelectorAll('.alert-success a[href],.toast.bg-success a[href],.info_msg [id^="message_after_redirect_"] a[href]')]
            .filter(e=>e.getClientRects().length).map(e=>e.href);
          return [...new Set(eligible.filter(s=>s.startsWith(base+'ticket.form.php?id=')))];
        }
        """;

    private const string CreateReceiptDetailScript = """
        a => {
          if(location.href!==a.url)return false;
          const visible=e=>!!e&&!!e.getClientRects().length&&!e.closest('[hidden],[aria-hidden=true]');
          const normalize=s=>(s||'').replace(/\s+/g,' ').trim();
          return [...document.forms].some(f=>{
            if(!visible(f)||![a.base+'ticket.form.php',a.url].includes(f.action))return false;
            const controls=[...f.elements],pick=n=>controls.filter(e=>e.name===n);
            if(pick('id').length!==1||pick('id')[0].value!==a.id||pick('name').length!==1||pick('content').length!==1)return false;
            const title=pick('name')[0],body=pick('content')[0];
            if(!visible(title)||title.value!==a.title)return false;
            if(visible(body)&&normalize(body.value)===normalize(a.description))return true;
            const ed=window.tinymce?.get(body.id),frame=document.getElementById(body.id+'_ifr');
            if(ed&&visible(frame)&&f.contains(frame)&&normalize(ed.getContent({format:'text'}))===normalize(a.description))return true;
            if(!visible(body)&&!visible(f.querySelector('.rich_text_container,.rich_text')))return false;
            // GLPI stores rich descriptions as HTML even when the editor is read-only.
            if(!/<[a-z][\s\S]*>/i.test(body.value))return false;
            const tmp=new DOMParser().parseFromString(body.value,'text/html');
            for(const line of tmp.querySelectorAll('p,br,div'))line.append(' ');
            return normalize(tmp.body.textContent)===normalize(a.description);
          });
        }
        """;
}
