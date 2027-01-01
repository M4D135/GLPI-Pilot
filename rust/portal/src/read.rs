//! Bounded projection of one visible document. No navigation or clipboard access.
use crate::site::{Page, Site};
use glpi_pilot::{
    connector, decoding,
    observations::Link,
    ticket::{Search, treatment},
};
use serde::Deserialize;
use serde_json::json;
use std::collections::HashSet;
use url::Url;

pub(crate) mod choices;

const LIST: &str = include_str!("../../../src/GlpiPilot/BrowserScripts/bridge.js");
const DETAILS: &str = include_str!("../../../src/GlpiPilot/BrowserScripts/ticket-details.js");
const MAX_BYTES: usize = 2 * 1024 * 1024;
type Read<T> = Result<T, &'static str>;
const INVALID: &str = "Structure de la page inattendue. Aucune donnée importée.";
const LIMIT: &str = "Page trop volumineuse. Réduisez la sélection dans GLPI.";
const LOGIN: &str = "Terminez la connexion GLPI, puis relancez la lecture.";
const MISMATCH: &str = "La fiche ne correspond pas au numéro demandé.";

pub fn script(site: &Site, page: Page) -> Option<String> {
    build(site, page, "")
}

pub fn build(site: &Site, page: Page, phase: &str) -> Option<String> {
    build_panel(site, page, phase, None)
}
pub(crate) fn build_panel(
    site: &Site,
    page: Page,
    phase: &str,
    panel: Option<&serde_json::Value>,
) -> Option<String> {
    let target = match panel.filter(|p| !p.is_null()) {
        Some(value) if matches!(page, Page::Ticket(_)) && phase.starts_with("private-") => {
            Some(json!({"key":value["key"].as_str()?,"name":value["name"].as_str()?}))
        }
        Some(_) => return None,
        None => None,
    };
    let (adapter, code, id) = match page {
        Page::Portal => return None,
        Page::List => (
            LIST,
            r#"
const api=window.__glpiPilot, state=api.inspect();
if (state.hasPasswordField) return 'login';
const choices=state.tables.filter(t=>t.headers.filter(h=>/^(id|identifiant|n[°o])$/i.test(h.trim())).length===1);
if(choices.length!==1) return 'table';
const {headers,rows,keys,warnings,expectedTotal,next}=api.readTable(choices[0].key);
let total=expectedTotal, more=!!next&&!next.disabled;
if(arg.phase){
    if(next?.ambiguous)return 'pagination';
    const controls=[...document.querySelectorAll('input[name],select[name],textarea[name]')];
    const criteria=controls.filter(e=>/^(meta)?criteria\[/i.test(e.name)&&(!['checkbox','radio'].includes(e.type)||e.checked));
    const expected=new Map([['criteria[0][field]','12'],['criteria[0][searchtype]','equals'],['criteria[0][value]','all']]);
    if([...expected].some(([name,value])=>{
        const matches=criteria.filter(e=>e.name===name);
        return matches.length!==1||matches[0].matches(':disabled')||matches[0].value!==value;
    })||criteria.some(e=>!expected.has(e.name)&&!(e.name==='criteria[0][link]'&&e.value==='AND'))
       ||document.querySelector('input.default-filter:checked,input.default-filter:disabled')
       ||controls.some(e=>/^(savedsearches_id|savedsearch_id|is_deleted)$/.test(e.name)&&!['','0'].includes(e.value)&&(!['checkbox','radio'].includes(e.type)||e.checked)))return 'scope';
    const owners=document.querySelectorAll('form[data-search-itemtype="Ticket"][data-count][data-start]');
    if(owners.length>1)return 'pagination';
    if(owners.length===1){
        const owner=owners[0], count=owner.dataset.count, offset=owner.dataset.start;
        const tables=document.querySelectorAll(choices[0].selector);
        if(tables.length!==1||!owner.contains(tables[0])||tables[0].classList.contains('deleted-results')||
            !/^\d+$/.test(count)||!Number.isSafeInteger(Number(count))||!Number.isSafeInteger(Number(offset))||
            offset!==new URL(location.href).searchParams.get('start')||total!=null&&total!==Number(count))return 'pagination';
        total=Number(count);
        more=Number(offset)+rows.length<total;
    }
}
if(rows.length>1000) return 'limit';
if(headers.some(h=>/password|mot de passe|token|secret|jeton|csrf|cookie|clé api/i.test(h)))return 'sensitive';
return {total,more,sections:[{kind:'list',name:'Tickets',headers,rows,keys,warnings}]};
"#,
            String::new(),
        ),
        Page::Ticket(n) => (
            DETAILS,
            r#"
const api=window.__glpiPilotTicket; let info=api.inspect(arg);
if(info.authentication) return 'login';
if(info.wrongId) return 'id';
if(!info.ready || info.busy) return 'busy';
if(!info.identityConfirmed) return 'unverified';
if(arg.panel){
    // Use only a newly discovered, unique control from this ticket.
    const found=api.tabs(arg).filter(t=>t.key===arg.panel.key);
    if(found.length!==1 || found[0].name!==arg.panel.name)return 'panel';
    const proof=api.tab({...arg,selector:found[0].selector});
    if(!proof.allowed || proof.matches!==1 || proof.key!==arg.panel.key || !proof.targetSelector ||
       !['local-ticket-tab-panel','glpi-common-ticket-tab'].includes(proof.proof))return 'panel';
    if(arg.phase==='landing'){
        if(!proof.alreadyActive){
            const element=document.querySelector(proof.selector);
            if(!element || element.matches('[onclick]'))return 'panel';
            element.click();
        }
        return 'opened';
    }
    if(arg.phase!=='wait' || !proof.alreadyActive)return 'busy';
    const current=api.inspect({...arg,scopeSelector:proof.targetSelector});
    if(current.authentication || current.wrongId)return 'id';
    if(!current.identityConfirmed || !current.ready || current.busy)return 'busy';
    info={...current,title:info.title};
}
if(info.sections.length>48)return 'limit';
let treatment=false,limited=false;
if(arg.phase && !arg.panel){
    const tabs=api.tabs(arg).filter(tab=>tab.category==='treatment');
    const timeline=info.sections.some(s=>s.kind==='timeline');
    if(tabs.length>1) limited=true;
    if(tabs.length===1 && !timeline && !tabs[0].isActive){
        if(arg.phase==='open'){
            const proof=api.tab({...arg,selector:tabs[0].selector});
            if(!proof.allowed || proof.matches!==1 || proof.key!==tabs[0].key ||
               !['local-ticket-tab-panel','glpi-common-ticket-tab'].includes(proof.proof))return 'section';
            const element=document.querySelector(proof.selector);
            if(!element || element.matches('[onclick]'))return 'section';
            element.click();
            return 'opened';
        }
        if(arg.phase==='landing')treatment=true;
    }
    if(arg.phase==='wait'&&!timeline)return 'busy';
    if(document.querySelector('.timeline_history .pagination,.timeline_history [data-load-more],.timeline-load-more'))limited=true;
}
const sections=[];
const detail=arg.workplace?{tabs:api.tabs(arg),items:[],selectors:[]}:null;
let count=0;
for(const {selector,kind,name} of info.sections) {
    if(arg.phase && !detail && (kind!=='fields'&&kind!=='timeline'||arg.phase==='wait'&&kind!=='timeline'))continue;
    const a={...arg, selector,kind,decode:true,maxRows:arg.phase?4000:1000};
    const part=api.read(a);
    if(!part.found || part.matches!==1) return 'section';
    if(arg.phase && (part.warnings.length || part.totalRows>part.rows.length))limited=true;
    if(detail){
        detail.selectors.push(selector);
        for(const item of api.observe(a)) {
            if(detail.items.length>=6000)return 'limit';
            const {kind,identity,relatedType,title,url,due,plannedEnd,status,owner,waitingEnd,waitingStart,
                   waitingReason,requestedAt,completedAt,date,author,authorRole}=item;
            detail.items.push({kind,identity,relatedType,title,url,due,plannedEnd,status,owner,waitingEnd,waitingStart,
                   waitingReason,requestedAt,completedAt,date,author,authorRole,sourceSection:selector});
        }
    }
    const observations=arg.phase?[]:api.observe(a).filter(o=>['document','relation','task','validation','waiting'].includes(o.kind))
        .map(({kind,identity,relatedType,title,url,due,plannedEnd,status,owner,waitingEnd,waitingStart,waitingReason,requestedAt,completedAt})=>
            ({kind,identity,relatedType,title,url,due,plannedEnd,status,owner,waitingEnd,waitingStart,waitingReason,requestedAt,completedAt}));
    count+=part.rows.length+observations.length;
    if(count>4000) return 'limit';
    sections.push({kind,name,headers:part.headers,rows:part.rows,frames:part.frames,warnings:part.warnings,observations});
}
return {title:info.title,sections,limited,treatment,detail};
"#,
            n.to_string(),
        ),
    };
    let body = phase.strip_prefix("private-");
    let arg = json!({"phase":body.unwrap_or(phase),"workplace":body.is_some(),"panel":target,"id":id,"origin":site.origin(),"ticketPath":format!("{}front/ticket.form.php", &site.home()[site.origin().len()..])});
    let path = if page == Page::List {
        "ticket.php"
    } else {
        "ticket.form.php"
    };
    let expected = json!(format!("{}front/{path}", site.home()));
    Some(format!(
        r#"(()=>{{
const arg={arg};
if(location.origin+location.pathname!=={expected})return 'id';
if(arg.id && location.search!=='?id='+arg.id)return 'id';
if([...document.querySelectorAll('input[type=password],input[autocomplete=one-time-code],form#login,input[name=otp]')].some(n=>n.getClientRects().length))return 'login';
if(document.querySelector('[aria-busy=true]'))return 'busy';
{adapter}
const data=(()=>{{{code}}})();
if(arg.phase && data && typeof data==='object'){{
    const context=[...document.querySelectorAll('select[name],input[name]')].filter(e=>/^(active_entity|entities_id|newprofile|profiles_id)$/.test(e.name)&&!e.closest('#itil-form,form[name="form"]')).map(e=>[e.name,e.value]).sort();
    if(context.length>100||context.some(([,v])=>v.length>100))return 'scope';
    data.scope=context;
}}
return JSON.stringify(data).length>{MAX_BYTES}?'limit':data;
}})()"#
    ))
}

#[derive(Deserialize)]
struct Report {
    #[serde(default)]
    title: String,
    sections: Vec<Section>,
}
#[derive(Deserialize)]
struct Section {
    kind: String,
    name: String,
    headers: Vec<String>,
    rows: Vec<Vec<String>>,
    #[serde(default)]
    keys: Vec<String>,
    #[serde(default)]
    frames: Vec<decoding::Frame>,
    #[serde(default)]
    warnings: Vec<String>,
    #[serde(default)]
    observations: Vec<serde_json::Value>,
}

#[derive(Debug, Clone)]
pub struct Reference {
    pub ticket: u64,
    pub target: String,
    pub label: String,
    pub document: bool,
    pub identity: String,
    pub filename: String,
}
#[derive(Debug, Default)]
pub struct Evidence {
    pub stamp: i64,
    pub items: Vec<serde_json::Value>,
}
#[derive(Debug)]
pub struct View {
    pub evidence: Box<Evidence>,
    pub table: Option<crate::analysis::Table>,
    pub title: String,
    pub rows: Vec<Vec<String>>,
    pub links: Vec<Reference>,
    pub sections: Vec<treatment::Section>,
}
pub const MODES: &[&str] = &[
    "Tout le contenu",
    "Synthèse",
    "Historique",
    "Suivi",
    "Tâche",
    "Solution",
    "Validation",
    "Documents et relations",
];
impl View {
    pub fn render(&self, filter: &str, mode: usize) -> String {
        let term = Search::new(filter);
        let mut lines = vec![self.title.clone()];
        let mut used = 0;
        let mut add = |value: String| {
            used += value.len() + 2;
            if used > MAX_BYTES {
                lines.push("Affichage limité. Précisez le filtre.".into());
                return false;
            }
            lines.push(value);
            true
        };
        let format = |row: &[String]| {
            row.iter()
                .filter(|s| !s.is_empty())
                .map(String::as_str)
                .collect::<Vec<_>>()
                .join("  ·  ")
        };
        if mode == 0 && !self.sections.is_empty() && !filter.trim().is_empty() {
            for hit in treatment::search(&self.sections, filter, 2000) {
                if !add(format!(
                    "{} · ligne {}\n{}",
                    hit.data.name,
                    hit.row + 1,
                    hit.text()
                )) {
                    break;
                }
            }
        } else if mode == 7 {
            for link in &self.links {
                if term.matches([link.label.as_str()]) && !add(link.label.clone()) {
                    break;
                }
            }
        } else if (2..=6).contains(&mode) {
            let rows = treatment::select(
                &self.sections,
                treatment::Filter {
                    kind: if mode == 2 { "" } else { MODES[mode] },
                    ..Default::default()
                },
            );
            for row in rows.rows {
                if term.matches(row.iter().map(String::as_str)) && !add(format(row)) {
                    break;
                }
            }
        } else {
            let summary;
            let source = if mode == 1 {
                summary = treatment::summary(&self.sections);
                &summary
            } else {
                &self.rows
            };
            for row in source {
                if term.matches(row.iter().map(String::as_str)) && !add(format(row)) {
                    break;
                }
            }
        }
        if lines.len() == 1 {
            lines.push("Aucune ligne correspondante.".into())
        }
        lines
            .join("\n\n")
            .replace(['\0', '\r'], "")
            .replace('\n', "\r\n")
    }
}

fn list(s: Section) -> Read<View> {
    let indices: Vec<_> = s
        .headers
        .iter()
        .enumerate()
        .filter(|(_, name)| {
            matches!(
                name.trim().to_lowercase().as_str(),
                "id" | "identifiant" | "n°" | "no"
            )
        })
        .map(|(i, _)| i)
        .collect();
    let &[column] = indices.as_slice() else {
        return Err(INVALID);
    };
    if s.kind != "list" || s.rows.len() != s.keys.len() || s.rows.len() > 1000 {
        return Err(INVALID);
    }
    let mut ids = HashSet::new();
    let mut bytes = 0;
    let mut rows = vec![];
    for (row, key) in s.rows.iter().cloned().zip(s.keys) {
        if row.len() != s.headers.len() {
            return Err(INVALID);
        }
        let id = connector::read_id(&row[column]).map_err(|_| INVALID)?;
        let (_, key_id) = key.rsplit_once([':', '=', '_', '-']).ok_or(INVALID)?;
        if !ids.insert(id) || key_id.parse::<u64>() != Ok(id) {
            return Err(INVALID);
        }
        let mut values = vec![format!("#{id}")];
        values.extend(row.into_iter().enumerate().filter_map(|(i, v)| {
            (i != column && !v.is_empty()).then(|| format!("{} • {v}", s.headers[i]))
        }));
        bytes += values.iter().map(String::len).sum::<usize>();
        if bytes > MAX_BYTES {
            return Err(LIMIT);
        }
        rows.push(values);
    }
    let title = format!("{} ticket(s) sur cette page", rows.len());
    rows.extend(s.warnings.into_iter().map(|w| vec![w]));
    Ok(View {
        evidence: Default::default(),
        table: Some(crate::analysis::Table {
            columns: s.headers,
            rows: s.rows,
        }),
        title,
        rows,
        links: vec![],
        sections: vec![],
    })
}

pub(crate) fn observation(site: &Site, id: u64, v: &serde_json::Value) -> Option<Vec<String>> {
    let get = |key: &str| v.get(key).and_then(|v| v.as_str()).unwrap_or("");
    let kind = get("kind");
    if matches!(kind, "task" | "validation" | "waiting") {
        let mut row = vec![
            match kind {
                "task" => "Tâche",
                "validation" => "Validation",
                _ => "Attente",
            }
            .into(),
        ];
        for (field, label) in [
            ("owner", "Responsable"),
            ("status", "État"),
            ("due", "Échéance"),
            ("plannedEnd", "Fin prévue"),
            ("waitingEnd", "Fin d’attente"),
        ] {
            let text = get(field);
            if !text.is_empty() {
                row.push(format!("{label} • {text}"))
            }
        }
        if row.len() == 1 {
            return None;
        }
        row.insert(1, get("title").into());
        return Some(row);
    }
    let resource = match kind {
        "document" => "document",
        "relation" => get("relatedType"),
        _ => return None,
    };
    let route = if kind == "document" {
        "document.send.php".into()
    } else {
        format!("{resource}.form.php")
    };
    let url = Url::parse(get("url")).ok()?;
    if url.fragment().is_some() || site.classify(get("url")).is_none() {
        return None;
    }
    if kind == "relation" && (resource == "document" || resource.is_empty()) {
        return None;
    }
    let query = url.query()?;
    if query.starts_with('?') || query.split('&').any(str::is_empty) {
        return None;
    }
    let proof: Link = serde_json::from_value(json!({
        "ticket":id.to_string(),"resource":resource,"identity":get("identity"),
        "pathMatches":url.as_str().split('?').next()?==format!("{}front/{route}",site.home()),
        "requireTicket":false,"parameters":url.query_pairs().collect::<Vec<_>>()
    }))
    .ok()?;
    proof.allowed().then(|| {
        vec![
            format!(
                "{} • {resource} #{}",
                if kind == "document" {
                    "Document"
                } else {
                    "Relation"
                },
                get("identity")
            ),
            get("title").into(),
        ]
    })
}

#[derive(Deserialize)]
pub(crate) struct TicketPanel {
    pub tabs: Vec<serde_json::Value>,
    pub items: Vec<serde_json::Value>,
    pub selectors: Vec<String>,
}

pub enum Scan {
    Busy,
    Opened,
    Page {
        view: Box<View>,
        total: Option<usize>,
        more: bool,
        limited: bool,
        treatment: bool,
        scope: Vec<[String; 2]>,
        detail: Option<Box<TicketPanel>>,
    },
}
pub fn scan(site: &Site, page: Page, raw: &str) -> Read<Scan> {
    if raw.len() > MAX_BYTES {
        return Err(LIMIT);
    }
    match raw {
        "\"busy\"" => return Ok(Scan::Busy),
        "\"panel\"" => {
            return Err("Cet onglet n’est plus disponible en consultation sur ce ticket.");
        }
        "\"opened\"" => return Ok(Scan::Opened),
        "\"scope\"" => {
            return Err(
                "La liste ne confirme pas le filtre Statut = Tous sans restriction supplémentaire.",
            );
        }
        "\"pagination\"" => return Err("Plusieurs paginations possibles. Collecte interrompue."),
        _ => (),
    }
    #[derive(Deserialize, Default)]
    #[serde(default)]
    struct Coverage {
        total: Option<usize>,
        more: bool,
        limited: bool,
        treatment: bool,
        scope: Vec<[String; 2]>,
        detail: Option<Box<TicketPanel>>,
    }
    let view = parse(site, page, raw, true)?;
    let c: Coverage = serde_json::from_str(raw).map_err(|_| INVALID)?;
    Ok(Scan::Page {
        view: Box::new(view),
        total: c.total,
        more: c.more,
        limited: c.limited,
        treatment: c.treatment,
        scope: c.scope,
        detail: c.detail,
    })
}
pub fn decode(site: &Site, page: Page, raw: &str) -> Read<View> {
    parse(site, page, raw, false)
}
fn parse(site: &Site, page: Page, raw: &str, scanning: bool) -> Read<View> {
    if raw.len() > MAX_BYTES {
        return Err(LIMIT);
    }
    if let Ok(reason) = serde_json::from_str::<String>(raw) {
        return Err(match reason.as_str() {
            "limit" => LIMIT,
            "login" => LOGIN,
            "id" => MISMATCH,
            "busy" => "Chargement en cours. Relancez la lecture après affichage.",
            "unverified" => "Impossible de vérifier le numéro dans le formulaire GLPI.",
            "table" => "Affichez un seul tableau de tickets avec la colonne ID.",
            "sensitive" => "Une colonne sensible empêche la lecture de cette liste.",
            _ => INVALID,
        });
    }
    let mut data: Report = serde_json::from_str(raw).map_err(|_| INVALID)?;
    if (data.sections.is_empty() && (!scanning || !matches!(page, Page::Ticket(_))))
        || data.sections.len() > 48
    {
        return Err(INVALID);
    }
    let id = match page {
        Page::List if data.sections.len() == 1 => return list(data.sections.remove(0)),
        Page::Ticket(id) => id,
        _ => return Err(INVALID),
    };
    let mut rows = vec![];
    let mut seen = HashSet::new();
    let mut links = vec![];
    let mut evidence = Evidence {
        stamp: std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap_or_default()
            .as_secs() as i64,
        items: vec![],
    };
    let mut sections = vec![];
    for s in data.sections {
        if s.rows.len() > (if scanning { 4000 } else { 1000 })
            || s.kind == "timeline" && s.frames.len() != s.rows.len()
        {
            return Err(INVALID);
        }
        rows.push(vec![s.name.clone()]);
        let mut content = treatment::Section {
            kind: s.kind.clone(),
            name: s.name,
            headers: s.headers.clone(),
            rows: vec![],
        };
        if s.kind == "table" {
            rows.push(s.headers.clone());
        }
        for (i, row) in s.rows.into_iter().enumerate() {
            let decoded = match s.kind.as_str() {
                "timeline" => decoding::timeline_row(&row, &s.frames[i]),
                "fields" => decoding::field_row(&row),
                "table" | "text" if row.len() == s.headers.len() => Some(row),
                _ => None,
            }
            .ok_or(INVALID)?;
            content.rows.push(decoded.clone());
            rows.push(decoded);
        }
        sections.push(content);
        for item in s.observations {
            if matches!(
                item["kind"].as_str(),
                Some("task" | "validation" | "waiting")
            ) {
                if let Some(row) = observation(site, id, &item)
                    && seen.insert(row.clone())
                {
                    rows.push(row)
                }
                evidence.items.push(item);
                continue;
            }
            if let Some(row) = observation(site, id, &item)
                && seen.insert(row.clone())
            {
                if matches!(item["kind"].as_str(), Some("document" | "relation"))
                    && links.len() < 100
                {
                    let filename = item["title"].as_str().unwrap_or("").to_owned();
                    let label = format!(
                        "{} · {}",
                        row[0],
                        filename
                            .chars()
                            .filter(|c| !c.is_control())
                            .take(100)
                            .collect::<String>()
                    );
                    links.push(Reference {
                        ticket: id,
                        target: item["url"].as_str().ok_or(INVALID)?.into(),
                        label,
                        document: item["kind"] == "document",
                        identity: item["identity"].as_str().ok_or(INVALID)?.into(),
                        filename,
                    });
                }
                rows.push(row)
            }
        }
        rows.extend(s.warnings.into_iter().map(|s| vec![s]));
        if rows.len() > 4200 {
            return Err(LIMIT);
        }
    }
    Ok(View {
        evidence: Box::new(evidence),
        table: None,
        title: format!("Ticket #{id}   {}", data.title),
        rows,
        links,
        sections,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    fn site() -> Site {
        Site::parse("https://a/support/").unwrap()
    }

    #[test]
    fn private_scan_preserves_tab_observations_and_selectors_together() {
        let detail = json!({"tabs":[{"key":"local:#treatment","name":"Suivis"}],
           "items":[{"kind":"followup","title":"Contrôle synthétique"}],
           "selectors":["#treatment"]});
        let mut input = json!({"sections":[],"detail":detail});
        let parse_panel =
            |raw: &serde_json::Value| scan(&site(), Page::Ticket(42), &raw.to_string());
        let Ok(Scan::Page {
            detail: Some(panel),
            ..
        }) = parse_panel(&input)
        else {
            panic!("missing private panel")
        };
        assert_eq!(json!(panel.tabs), detail["tabs"]);
        assert_eq!(json!(panel.items), detail["items"]);
        assert_eq!(json!(panel.selectors), detail["selectors"]);
        input["detail"]["selectors"] = json!([42]);
        assert!(parse_panel(&input).is_err());
    }

    #[test]
    fn scope_and_wait_states_are_separate_from_regular_reads() {
        let s = site();
        let data = json!({"total":2,"more":true,"sections":[{"kind":"list","name":"Ticket","headers":["ID","Titre"],"rows":[["1","Poste"]],"keys":["Ticket:1"]}]});
        assert!(matches!(
            scan(&s, Page::List, &data.to_string()),
            Ok(Scan::Page {
                total: Some(2),
                more: true,
                ..
            })
        ));
        assert!(matches!(
            scan(&s, Page::Ticket(1), "\"busy\""),
            Ok(Scan::Busy)
        ));
        assert!(scan(&s, Page::Ticket(1), "\"login\"").is_err());
        assert!(decode(&s, Page::Ticket(1), r#"{"sections":[]}"#).is_err());
        assert!(matches!(
            scan(&s, Page::Ticket(1), r#"{"sections":[],"treatment":true}"#),
            Ok(Scan::Page {
                treatment: true,
                ..
            })
        ));
    }
    #[test]
    fn stable_id_is_checked_for_every_row() {
        let mut data = json!({"sections":[{"kind":"list","name":"Ticket","headers":["ID","Titre"],"rows":[["1 042","Réseau"],["3","Copie"]],"keys":["Ticket:1042","id:3"]}]});
        let run = |v: &serde_json::Value| decode(&site(), Page::List, &v.to_string());
        let list = run(&data).unwrap();
        assert_eq!(list.evidence.stamp, 0);
        assert!(list.render("reseau", 0).contains("#1042"));
        data["sections"][0]["keys"][1] = json!("id:1042");
        assert!(run(&data).is_err());
        data["sections"][0]["rows"][1][0] = json!("1042");
        assert!(run(&data).is_err());
    }
    #[test]
    fn no_partial_read_with_a_malformed_section() {
        let v = json!({"sections":[
            {"kind":"fields","name":"Ticket","headers":[],"rows":[["Champ","checked",""]]},
            {"kind":"timeline","name":"Traitement","headers":[],"rows":[["date","nom","text","",""]],"frames":[]}
        ]});
        assert!(decode(&site(), Page::Ticket(7), &v.to_string()).is_err());
        for v in [r#""login""#, r#""id""#, "null", "{}"] {
            assert!(decode(&site(), Page::Ticket(7), v).is_err())
        }
    }
    #[test]
    fn only_a_validated_link_can_populate_the_native_picker() {
        let v = json!({"sections":[{"kind":"fields","name":"Ticket","headers":["Champ","Valeur"],
        "rows":[["Titre","text","Panne"]],
        "observations":[
          {"kind":"document","identity":"7","url":"https://a/support/front/document.send.php?docid=7&tickets_id=3","title":"preuve.pdf"},
          {"kind":"document","identity":"8","url":"https://a/support/front/document.send.php?docid=8&tickets_id=4","title":"autre.pdf"},
          {"kind":"relation","identity":"3","url":"https://a/support/front/ticket.form.php?id=3","relatedType":"ticket","title":"soi"}
        ]}]});
        let view = decode(&site(), Page::Ticket(3), &v.to_string()).unwrap();
        assert!(view.evidence.stamp > 0);
        assert_eq!(view.links.len(), 1);
        let link = &view.links[0];
        assert_eq!(link.ticket, 3);
        assert!(link.document);
        assert_eq!(link.identity, "7");
        assert_eq!(link.filename, "preuve.pdf");
        assert_eq!(
            link.target,
            "https://a/support/front/document.send.php?docid=7&tickets_id=3"
        );
        assert!(!view.render("", 7).contains("autre.pdf"));
    }

    #[test]
    fn references_are_verified_in_rust_too() {
        let mut v = json!({"kind":"document","identity":"7","url":"https://a/support/front/document.send.php?docid=7&tickets_id=3","title":"A"});
        assert!(observation(&site(), 3, &v).is_some());
        assert!(observation(&site(), 5, &v).is_none());
        for url in [
            "https://b/support/front/document.send.php?docid=7",
            "https://a/support/front/document.send.php?docid=7&docid=7",
            "https://a/support/front/document.send.php?docid=7&update=1",
            "https://a/support/front/ticket.form.php?id=7",
        ] {
            v["url"] = json!(url);
            assert!(observation(&site(), 3, &v).is_none())
        }
    }
    #[test]
    fn no_injection_on_portal_or_unknown_routes() {
        assert!(script(&site(), Page::Portal).is_none());
        let code = script(&site(), Page::Ticket(42)).unwrap();
        assert!(code.contains("/support/front/ticket.form.php"));
        assert!(!code.contains("document.cookie"));
    }
}

#[cfg(test)]
mod fixture_pages;
