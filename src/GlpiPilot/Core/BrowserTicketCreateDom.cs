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
          const els=f=>[...f.elements].filter(e=>e.name&&!e.matches(':disabled'));
          const safePage=location.href===a.base+'ticket.form.php' || location.href===a.base+'helpdesk.public.php?create_ticket=1';
          if(!safePage||document.querySelector('input[type=password]:not([hidden])'))return null;
          const destination=location.pathname.endsWith('/helpdesk.public.php')?'tracking.injector.php':'ticket.form.php';
          const forms=[...document.forms].map(f=>({f,c:els(f)})).filter(({f,c})=>f.method.toLowerCase()==='post'
            &&f.action===a.base+destination&&(!f.target||f.target==='_self')&&visible(f)
            &&c.filter(e=>e.name==='id').every(e=>['','0','-1'].includes(e.value))
            &&!c.some(e=>['update','delete','purge','restore'].includes(e.name))
            &&c.filter(e=>e.name==='_glpi_csrf_token').length===1&&c.some(e=>e.name==='_glpi_csrf_token'&&e.type==='hidden'&&e.value)
            &&['name','content','add'].every(n=>c.filter(e=>e.name===n).length===1));
          if(forms.length!==1)return null;
          const {f,c}=forms[0],get=n=>c.find(e=>e.name===n);
          const title=get('name'),body=get('content'),submit=get('add');
          const ed=body.id&&window.tinymce?.get(body.id),frame=body.id&&document.getElementById(body.id+'_ifr');
          const rich=!!ed&&!!frame&&f.contains(frame)&&visible(frame)&&frame.contentDocument?.body?.isContentEditable;
          if(title.tagName!=='INPUT'||title.type!=='text'||!visible(title)||title.readOnly||body.tagName!=='TEXTAREA'
            ||body.readOnly||(!visible(body)&&!rich)||!visible(submit)||submit.type!=='submit'
            ||!['BUTTON','INPUT'].includes(submit.tagName)||submit.hasAttribute('formaction')||submit.hasAttribute('formtarget')
            ||submit.hasAttribute('formmethod')||submit.hasAttribute('formenctype')||submit.form!==f)return null;
          const labels={entities_id:'Entité',itilcategories_id:'Catégorie',type:'Type',requesttypes_id:'Source de la demande',
            priority:'Priorité',urgency:'Urgence',impact:'Impact',status:'Statut',date:"Date d’ouverture",
            locations_id:'Lieu',_users_id_requester:'Demandeur',_users_id_recipient:'Auteur',
            _users_id_assign:'Technicien',_groups_id_assign:'Groupe attribué',_users_id_observer:'Observateur'};
          const fs=[],snapshot=[];
          const roles={requester:'Demandeur',assign:'Attribué à',observer:'Observateur'};
          for(const actor of f.querySelectorAll('select[data-actor-type]')) {
            const label=roles[actor.dataset.actorType];
            if(!label||actor.matches(':disabled'))continue;
            if(actor.required&&!actor.selectedOptions.length)return {Problem:'Champ obligatoire : '+label};
            for(const option of actor.selectedOptions) {
              if(option.disabled||option.hidden)continue;
              const value=clean(option.dataset.text||option.label);
              if(value)fs.push({Label:label,Value:value.slice(0,350)});
            }
          }
          if([...f.elements].some(e=>e!==title&&e!==body&&e.willValidate&&!e.validity.valid&&!e.name))
            return {Problem:'Le formulaire GLPI comporte un champ obligatoire non renseigné.'};
          const textBody=()=>rich?ed.getContent({format:'text'}):body.value;
          const read=e=>e.type==='checkbox'||e.type==='radio'?(e.checked?e.value:''):e.multiple?JSON.stringify([...e.selectedOptions].map(o=>o.value)):e.value;
          for(const e of c) {
            if(e.type==='file'&&e.files.length||e.type==='password'||e.name==='_type'&&e.value==='Helpdesk')return null;
            if((['_promoted_fup_id','_from_items_id','_tickets_id','tickets_id','problems_id','_link[tickets_id_2]'].includes(e.name)
              ||/^_(?:filename|tag_filename)(?:\[.*\])?$/.test(e.name))&&e.value&&e.value!=='0')
              return {Problem:'Le formulaire inclut une relation ou un document supplémentaire. Ouvrez un formulaire de nouveau ticket vierge.'};
            if(/token|password|secret|authentic|nonce|credential|api.?key/i.test(e.name))continue;
            const key=e.name.replace(/\[\]$/,''); const raw=read(e)??'';
            if(!['name','content'].includes(e.name))snapshot.push([e.name,e.tagName,e.type,raw]);
            if(['name','content','add'].includes(e.name)||e.type==='submit'||e.type==='file')continue;
            if(!e.validity?.valid&&e.willValidate || e.getAttribute('aria-required')==='true'&&!raw)return {Problem:'Champ obligatoire : '+(labels[key]||clean(e.labels?.[0]?.innerText)||key)};
            const rendered=visible(e)||[e.nextElementSibling,e.previousElementSibling].some(w=>w?.matches('.select2,.select2-container')&&visible(w));
            const label=labels[key]||(rendered&&clean(e.labels?.[0]?.innerText));
            if(!label||!raw)continue;
            const value=e.tagName==='SELECT'?[...e.selectedOptions].map(o=>clean(o.label)).join(', '):raw;
            if(value)fs.push({Label:label,Value:value.slice(0,350)});
          }
          if(a.mode==='fill') {
            if(title.maxLength>=0&&a.title.length>title.maxLength||body.maxLength>=0&&a.description.length>body.maxLength)return {Problem:'Le modèle GLPI limite la longueur du texte.'};
            title.value=a.title;
            if(rich) {
              const lines=a.description.split('\n'),host=document.createElement('div');
              for(let i=0;i<lines.length;i++){if(i)host.append(document.createElement('br'));host.append(document.createTextNode(lines[i]));}
              ed.setContent(host.innerHTML);ed.save();
            } else body.value=a.description;
          }
          const data={Problem:'',Action:f.action,Snapshot:JSON.stringify(snapshot),Fields:fs,Title:title.value,Description:textBody(),TitleMax:title.maxLength,BodyMax:body.maxLength};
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
