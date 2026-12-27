namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    private const string LiveScopeScript = """
        a => {
          if(location.origin!==a.origin || !location.pathname.startsWith(a.prefix) || !(['ticket.php','ticket.form.php'].includes(location.pathname.slice(a.prefix.length)) || a.createForm && location.pathname===a.prefix+'helpdesk.public.php' && location.search==='?create_ticket=1'))return '';
          const visible=e=>e.getClientRects().length&&!e.closest('[hidden],[aria-hidden=true]')&&getComputedStyle(e).visibility!=='hidden';
          if([...document.querySelectorAll('input[type=password],input[autocomplete=one-time-code]')].some(visible))return '';
          const controls=[...document.querySelectorAll('[name=newprofile],[name=active_entity],[name=active_entity_recursive],select[name=profiles_id]')].map(e=>[e.name,e.value]);
          // GLPI replaces its tooltips and its lists just after it shows the page: the title of an element moves to another attribute, and a list gets a box that
          // repeats its value. The menu must read the same before and after, or a session that nobody changed would look like another one.
          const tooltip=x=>x.matches('[data-bs-toggle=tooltip],[data-bs-original-title]');
          const title=x=>tooltip(x)?'':x.title||'';
          const name=x=>x.getAttribute('aria-label')||(!tooltip(x)||x.textContent.trim()?'':x.title||x.getAttribute('data-bs-original-title')||'');
          const says=x=>{const o=x.matches('select')&&x.selectedOptions[0];return o?o.title||o.textContent:title(x)||name(x);};
          const context=[...document.querySelectorAll('#header_top,#global_entity_select,.user-menu,.user-dropdown,.user-actions,[data-testid=user-menu],#profile-selector,.entity-select,.entity-dropdown')].filter(visible)
            .map(e=>[e.innerText.trim(),title(e),name(e),...[...e.querySelectorAll('.user-menu-dropdown-toggle .pe-2,.dropdown-header,.dropdown-item.active[href*="newprofile="]')].map(x=>(x.textContent||'').trim()),...[...e.querySelectorAll('[title],[aria-label],[data-bs-original-title],select')].filter(x=>!x.closest('.select2-container')).map(says).filter(Boolean)]);
          if(!context.length)for(const e of document.querySelectorAll('body>.page>header.navbar,body>.page>aside.navbar')) {
            const user=e.querySelector('.dropdown-toggle-split .avatar,.avatar,.navbar-nav .dropdown-user,.user-menu');
            if(user&&visible(user))context.push([user.closest('.dropdown')?.innerText.trim()||'',title(user),name(user)]);
          }
          if(!controls.some(c=>c[1])&&!context.some(c=>c.some(Boolean)))return '';
          if(a.observed){
            // A stable lookup must bind an account, its profile and entity as
            // well as the ordinary per-session proof. Never take identity from
            // a ticket body, a search result or a free text input.
            const chrome=e=>!e.closest('main,#itil-form,#tabsbody,.timeline-item,.h_item,.rich_text_container,.search-results');
            const menus=[...document.querySelectorAll('#header_top,.user-menu,.user-dropdown,[data-testid=user-menu]')].filter(e=>visible(e)&&chrome(e));
            const label=e=>(e.getAttribute('title')||e.getAttribute('aria-label')||e.textContent||'').trim().replace(/\s+/g,' ');
            const account=menus.flatMap(e=>[e.getAttribute('data-user-id'),e.getAttribute('data-users-id'),e.getAttribute('data-login'),
              ...[...e.querySelectorAll('.dropdown-header,.user-name,[data-testid=user-name],a[href*="preference.php"]')].filter(chrome)
                .flatMap(x=>[label(x),(x.textContent||'').trim(),x.getAttribute('data-user-id')])])
              .filter(x=>x&&x.length<=300&&!/^(preferences?|mes preferences|my settings|my preferences|profil|profile|settings|compte|account|0)$/i.test(x.normalize('NFD').replace(/\p{M}/gu,'')));
            const scopeControls=[...document.querySelectorAll('[name=newprofile],[name=active_entity],[name=active_entity_recursive],select[name=profiles_id]')]
              .filter(chrome).filter(e=>e.value&&(!e.matches('input[type=radio],input[type=checkbox]')||e.checked)).map(e=>[e.name,e.value]);
            const current=selector=>[...document.querySelectorAll(selector)].filter(e=>chrome(e)&&visible(e)).map(label).filter(Boolean);
            const summary=menus.flatMap(e=>[...e.querySelectorAll('.user-menu-dropdown-toggle .pe-2')].filter(chrome).map(label)).filter(Boolean);
            const profile=[...current('#profile-selector'),...scopeControls.filter(([k])=>['newprofile','profiles_id'].includes(k)),
              ...menus.flatMap(e=>[...e.querySelectorAll('.dropdown-item.active[href*="newprofile="],.profile-name')].filter(chrome).map(label)).filter(Boolean),...summary];
            const entity=[...current('#global_entity_select,.entity-select,.entity-dropdown'),...scopeControls.filter(([k])=>k==='active_entity'),
              ...summary.filter(s=>/\S\s+\/\s+\S/.test(s))];
            // The root entity has no parent to show before a slash: from version 10 on, GLPI writes its whole name under the profile.
            if(!entity.length)entity.push(...menus.flatMap(e=>[...e.querySelectorAll('.user-menu-dropdown-toggle .pe-2 > div + div')]).filter(chrome)
              .map(e=>(e.getAttribute('title')||e.getAttribute('data-bs-original-title')||e.textContent||'').trim().replace(/\s+/g,' ')).filter(Boolean));
            if(!account.length||!profile.length||!entity.length)return '';
            return JSON.stringify([JSON.stringify([controls,context]),JSON.stringify([account,profile,entity,scopeControls])]);
          }
          return JSON.stringify([controls,context]);
        }
        """;
    private const string LiveOversizedPager = """
        () => [...document.querySelectorAll('form[data-search-itemtype="Ticket"][data-limit],table.tab_cadre_pager select[name=glpilist_limit]')]
          .some(e=>Number(e.dataset.limit||e.value)>1000)
        """;
    private const string LiveFormHelpers = """
          const visible=e=>e&&e.getClientRects().length&&!e.closest('[hidden],[aria-hidden=true]')&&getComputedStyle(e).visibility!=='hidden';
          const norm=s=>(s||'').normalize('NFKD').replace(/\p{M}/gu,'').replace(/\s+/g,' ').trim().toLowerCase();
          // GLPI 11 and 12 write the search in progress in the address of the form.
          const address=s=>{try{const u=new URL(s,document.baseURI);return u.origin+u.pathname}catch{return ''}};
          const forms=[...document.querySelectorAll('form[name=searchformticket i],form.search-form-container')].filter(f=>f.method.toLowerCase()==='get'&&address(f.getAttribute('action')||location.href)===arg.url);
          const f=forms.length===1?forms[0]:null;
          const controls=n=>f?[...f.elements].filter(e=>e.name===n&&!e.matches(':disabled')):[];
          const only=n=>controls(n).length===1?controls(n)[0]:null;
          const valFor=n=>{const values=[...controls(n),...controls(n+'[]')];return values.length===1?values[0]:null};
          const opt=(e,v)=>e instanceof HTMLSelectElement?[...e.options].filter(o=>o.value===v&&!o.matches(':disabled')&&!o.hidden):[];
          const nativeField=(e,id)=>e instanceof HTMLSelectElement&&e.value===id&&opt(e,id).length===1;
          const equalId=o=>o.value==='equals'||o.value==='contains'&&/^(est|is)$/.test(norm(o.label));
        """;
    private const string LiveControlScript = """
        arg => {
        """ + LiveFormHelpers + """
          const field=only('criteria[0][field]'),type=only('criteria[0][searchtype]'),value=valFor('criteria[0][value]');
          const empty={Field:'',Operator:'',Choices:[],Remote:false};
          if(!f||!nativeField(field,arg.field)||!(type instanceof HTMLSelectElement))return empty;
          if(arg.field==='2'){
            const options=[...type.options].filter(o=>!o.disabled&&!o.hidden&&equalId(o));
            if(!/^(id|identifiant|identifier|ticket id)$/.test(norm(field.selectedOptions[0].label))||!(value instanceof HTMLInputElement)||!['text','number','search'].includes(value.type)||options.length!==1)return empty;
            return {...empty,Field:arg.field,Operator:options[0].value};
          }
          if(!(value instanceof HTMLSelectElement)||value.options.length>2000||opt(type,'equals').length!==1)return empty;
          const widget=typeof window.jQuery==='function'&&window.jQuery(value).data('select2');
          const remote=widget?.options?.get?.('ajax')||value.hasAttribute('data-ajax--url')||
            (!widget&&value.options.length<=1&&value.nextElementSibling?.classList.contains('select2-container'));
          return {Field:arg.field,Operator:'equals',Remote:!!remote,
            Choices:[...value.options].filter(o=>!o.disabled&&!o.hidden).map(o=>({Value:o.value,Label:o.label}))};
        }
        """;
    private const string LiveResultScript = """
        arg => {
        """ + LiveFormHelpers + """
          const fail=Error=>({Error,Total:0,Size:0,Rows:[]});
          if(!f||location.origin+location.pathname!==arg.url)return fail('rights');
          const expected=new Set(), statuses=new Map(), codes=[];
          for(const [i,c] of arg.criteria.entries()){
            const prefix=c.name,field=only(prefix+'[field]'),type=only(prefix+'[searchtype]'),value=valFor(prefix+'[value]'),link=only(prefix+'[link]');
            for(const suffix of ['field','searchtype'])expected.add(prefix+'['+suffix+']');if(value)expected.add(value.name);
            if(!nativeField(field,c.field)||!(type instanceof HTMLSelectElement)||type.value!==c.op||opt(type,c.op).length!==1||!value)return fail('criteria');
            if(i||link){if(!link||link.value!==c.link||!(link instanceof HTMLSelectElement)&&link.type!=='hidden')return fail('criteria');expected.add(prefix+'[link]');}
            if(c.group&&!expected.has(c.group+'[link]')){const joined=only(c.group+'[link]');if(!joined||joined.value!=='AND')return fail('criteria');expected.add(c.group+'[link]');}
            if(value instanceof HTMLSelectElement&&value.selectedOptions.length!==1)return fail('criteria');
            if(c.field==='15'||c.field==='19'){
              if(!new RegExp('^'+c.value+'(?:[ T]00:00(?::00)?)?$').test(value.value))return fail('criteria');
            }else if(value.value!==c.value)return fail('criteria');
            if(c.field==='2'&&(!(value instanceof HTMLInputElement)||!equalId(type.selectedOptions[0])))return fail('criteria');
            if(['1','21','24'].includes(c.field)&&(!(value instanceof HTMLInputElement)||!['text','search'].includes(value.type)))return fail('criteria');
            if(c.label||['3','5','7','8','12','80'].includes(c.field)){
              const choices=opt(value,c.value);if(choices.length!==1||c.label&&norm(choices[0].label)!==norm(c.label))return fail('criteria');
              if(c.field==='12')for(const o of value.options)if(/^[1-6]$/.test(o.value))statuses.set(norm(o.label),o.value);
            }
          }
          if([...f.elements].some(e=>!e.matches(':disabled')&&(/^(?:meta)?criteria\[/.test(e.name)&&!expected.has(e.name)||
             /^(?:is_deleted|as_map|browse|savedsearches_id)$/.test(e.name)&&e.value!==''&&e.value!=='0')))return fail('criteria');
          if([...new URL(location.href).searchParams].some(([k,v])=>/^(?:meta)?criteria\[/.test(k)&&(!expected.has(k)&&!expected.has(k+'[]')||(only(k)||only(k+'[]'))?.value!==v&&!(k.endsWith('[value]')&&arg.criteria.some(c=>(c.field==='15'||c.field==='19')&&c.value===v)))))return fail('criteria');
          // An administrator of GLPI 11 or later can add a filter of theirs to every search. No criterion shows it: only this switch does.
          // As soon as the address asks to lift it, GLPI unticks the switch, even for an account that may not: greyed, the filter still applies.
          const narrowed=!!document.querySelector('input.default-filter:checked,input.default-filter:disabled');
          let owners=[...document.querySelectorAll('form[data-search-itemtype="Ticket"]')].filter(visible);
          const legacy=!owners.length;
          if(legacy)owners=[...document.querySelectorAll('form[name=massformTicket i]')].filter(visible);
          if(owners.length>1)return fail('pager');
          const owner=owners[0]||document;
          const tables=[...owner.querySelectorAll(legacy?'table.tab_cadrehov,table.tab_cadre_fixehov':'table.search-results')].filter(visible);
          if(legacy&&!tables.length&&arg.nativeStart===0&&[...document.querySelectorAll('div.center.b')].filter(visible).filter(e=>/^(no item found|aucun element trouve)$/.test(norm(e.innerText))).length===1)
            return {Error:'',Total:0,Size:1,Rows:[],Offset:0,Entries:[]};
          if(tables.length!==1||tables[0].classList.contains('deleted-results')||tables[0].closest('[aria-busy=true]'))return fail('pager');
          const table=tables[0]; let total,start,size;
          if(legacy){
            const pagers=[...document.querySelectorAll('table.tab_cadre_pager')].filter(visible);
            const ranges=pagers.flatMap(p=>[...p.querySelectorAll('td.b')].map(e=>(e.innerText.match(/\d[\d \u00a0\u202f]*/g)||[]).map(v=>Number(v.replace(/\s/g,''))))).filter(a=>a.length===3);
            const sizes=pagers.flatMap(p=>[...p.querySelectorAll('[name=glpilist_limit]')].map(e=>Number(e.value)));
            if(!ranges.length||!sizes.length||ranges.some(r=>r.join()!==ranges[0].join())||sizes.some(v=>v!==sizes[0]))return fail('pager');
            [start,,total]=ranges[0];start=total===0?0:start-1;size=sizes[0]; if(ranges[0][1]!==Math.min(total,start+size))return fail('pager');
          }else{
            const num=n=>/^\d+$/.test(owner.dataset[n]||'')?Number(owner.dataset[n]):-1;
            start=num('start');total=num('count');size=num('limit');
          }
          if(![start,total,size].every(Number.isSafeInteger)||start<0||total<0||size<1)return fail('pager');
          if(!arg.rust&&(start!==arg.nativeStart||start>total))return fail('shift');
          if(!arg.rust&&(arg.start<start||arg.start>=start+size))return fail('pager');
          if(size>arg.cap)return fail('limit');
          const headings=[...table.querySelectorAll('thead>tr')].filter(r=>r.closest('table')===table);
          if(headings.length!==1)return fail('pager');
          const columns=[...headings[0].cells];
          const colId=e=>{
            if(!visible(e)||e.colSpan!==1)return '';
            if(!legacy)return e.getAttribute('data-searchopt-id');
            const links=[...e.querySelectorAll('a[href]')].map(a=>new URL(a.href)).filter(u=>u.origin+u.pathname===arg.url&&u.searchParams.getAll('sort').length===1);
            return links.length===1?links[0].searchParams.get('sort'):'';
          };
          const optionIds=columns.map(colId),statusIndex=optionIds.indexOf('12'),titled=optionIds.indexOf('1');
          // GLPI search option 19 is the native ticket modification date. A
          // caption, opening date (15), hidden cell or joined field is not proof.
          const modificationColumns=columns.map((e,i)=>optionIds[i]==='19'&&e.getAttribute('data-nosort')!=='true'
            &&(!e.dataset.itemtype||e.dataset.itemtype==='Ticket')?i:-1).filter(i=>i>=0);
          const modified=row=>{
            if(modificationColumns.length!==1||[...row.cells].some(c=>c.colSpan!==1||c.rowSpan!==1))return '';
            const cell=row.cells[modificationColumns[0]];
            if(!visible(cell)||cell.querySelector('table')||cell.dataset.searchoptId&&cell.dataset.searchoptId!=='19')return '';
            const times=[...cell.querySelectorAll('time[datetime]')].filter(visible);
            if(times.length>1)return '';
            const value=times.length?times[0].dateTime.trim():cell.innerText.trim();
            return /^\d{2,4}[-/]\d{2}[-/]\d{2,4}[ T]\d{2}:\d{2}(?::\d{2})?(?:Z|[+-]\d{2}:\d{2})?$/.test(value)?value:'';
          };
          const entries=[...table.querySelectorAll('tbody>tr')].filter(r=>visible(r)&&r.closest('table')===table&&!Array.from(r.cells).every(c=>c.localName==='th'));
          if(total===0&&table.querySelector('.alert-danger'))return fail('search');
          if(total===0){if(entries.some(r=>r.querySelector('a[href*="ticket.form.php"]')))return fail('pager');return {Error:'',Total:0,Size:size,Rows:[],Narrowed:narrowed,Offset:start,Entries:[]};}
          if(entries.length>arg.cap||(!arg.rust&&entries.length!==Math.min(size,total-start)))return fail('pager');
          const summary=[], result=[], ids=new Set(), path=new URL(arg.url).pathname.replace(/\.php$/,'.form.php');
          for(const [ix,row] of entries.entries()){
            let links=[...row.querySelectorAll('a[href]')].filter(a=>visible(a)&&a.closest('tr')===row).map(a=>[a,new URL(a.href)]).filter(([,u])=>u.origin===location.origin&&u.pathname===path&&!u.hash&&!u.username&&!u.password&&u.searchParams.getAll('id').length===1&&/^[1-9]\d{0,19}$/.test(u.searchParams.get('id'))&&[...u.searchParams.keys()].every(k=>['id','forcetab','_glpi_tab'].includes(k)));
            // Another column can name other tickets, those linked to this one. The title opens the ticket of the row.
            const own=titled<0?[]:links.filter(([a])=>a.closest('td,th')===row.cells[titled]);if(own.length)links=own;
            if(!links.length||row.cells.length!==columns.length||new Set(links.map(([,u])=>u.searchParams.get('id'))).size!==1)return fail('pager');
            const id=links[0][1].searchParams.get('id');
            if(!arg.rust){if(ids.has(id))return fail('pager'); ids.add(id);}
            const title=(links.find(([a])=>a.innerText.trim())||links[0])[0].innerText.trim();
            const statusCell=statusIndex<0?null:row.cells[statusIndex];
            const status=statusCell?.innerText.trim()||[...(statusCell?.querySelectorAll('[title]')||[])].filter(visible).map(e=>e.title).filter(Boolean).join(' ');
            // Validate every native row. Only the requested slice carries ticket text.
            if(arg.rust)summary.push({Id:id,Status:statusCell?(statuses.get(norm(status))||''):null});
            for(const c of arg.criteria){
              if(!arg.rust&&c.field==='2'&&id!==c.value||c.field==='1'&&!c.group&&!norm(title).includes(norm(c.value)))return fail('mismatch');
              if(['5','7','8','80'].includes(c.field)){
                const col=optionIds.indexOf(c.field), cell=col<0?null:row.cells[col];
                const relation={'5':'user','7':'itilcategory','8':'group','80':'entity'}[c.field];
                const pathFor=path.replace(/ticket\.form\.php$/,relation+'.form.php');
                const related=cell?[...cell.querySelectorAll('a[href]')].filter(visible).map(a=>new URL(a.href)).filter(u=>u.origin===location.origin&&u.pathname===pathFor&&/^\d+$/.test(u.searchParams.get('id')||'')):[];
                if(related.length&&!related.some(u=>u.searchParams.get('id')===c.value))return fail('mismatch');
              }
              if(!arg.rust&&c.field==='12'&&c.value!=='all'&&statusCell){
                const code=statuses.get(norm(status));
                if(!code||!(c.value==='old'?['5','6']:c.value==='notold'?['1','2','3','4']:[c.value]).includes(code))return fail('mismatch');
              }
            }
            const datum = test => {
              const indices=columns.map((e,i)=>visible(e)&&test(norm(e.innerText),optionIds[i])?i:-1).filter(i=>i>=0);
              const cell=indices.length===1 ? row.cells[indices[0]] : null;
              const value=cell&&visible(cell)?cell.innerText.trim():'';
              return value.length<=100&&!/[\r\n]/.test(value)?value:'';
            };
            // GLPI shows the beginning of a long text, and keeps the whole of it beside.
            const told=id=>{
              if(!arg.criteria.some(c=>c.group&&c.field===id))return null;
              const col=optionIds.indexOf(id);if(col<0)return null;
              const cell=row.cells[col].cloneNode(true);for(const e of cell.querySelectorAll('script,style'))e.remove();
              return cell.textContent.replace(/\s+/g,' ').trim().slice(0,4000);
            };
            if(start+ix>=arg.start&&result.length<arg.take)
              result.push({Told:told('21'),Settled:told('24'),Id:id,Title:title.slice(0,600),Status:status.slice(0,160),Url:location.origin+path+'?id='+id,
                Location:datum(s=>/^(lieu|site|localisation|location)$/.test(s)),
                Equipment:datum(s=>/^(equipements?|materiel|elements? associes?|associated items?|equipment)$/.test(s)),
                Created:datum((_,field)=>field==='15'),LastModifiedRaw:modified(row)});
          }
          if(!arg.rust&&arg.criteria.some(c=>c.field==='2')&&total>1)return fail('mismatch');
          return {Error:'',Total:total,Size:size,Rows:result,Narrowed:narrowed,Offset:start,Entries:summary};
        }
        """;
}
