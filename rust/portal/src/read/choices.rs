//! A document handle is private to the controller. Never export its URL query,
//! CSS selectors, or the document's own table keys to the local UI.
use super::{HashSet, INVALID, LIST, MAX_BYTES, Read, Site, json};
use serde::Deserialize;
use serde_json::Value;
use sha2::{Digest, Sha256};

const STALE: &str = "La sélection du navigateur a changé. Actualisez les onglets et inspectez de nouveau le tableau.";
const SEARCH: &str = "Le tableau a changé de recherche ; inspectez de nouveau l’onglet.";
const CHANGED: &str = "Le tableau a changé. Inspectez de nouveau l’onglet.";
const ROLE: &str = "Cette opération nécessite le profil Technicien ou Administrateur.";

#[derive(Clone, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct Table {
    key: String,
    label: String,
    headers: Vec<String>,
    column_count: usize,
    row_count: usize,
    header_fingerprint: String,
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Inventory {
    title: String,
    tables: Vec<Table>,
}

pub(crate) struct Observation {
    binding: [u8; 32],
    url: String,
    inventory: Inventory,
}

fn safe(s: &str) -> bool {
    let lower = s.to_lowercase();
    s.len() <= 1024
        && !s.contains(char::is_control)
        && ![
            "password",
            "mot de passe",
            "token",
            "secret",
            "jeton",
            "csrf",
            "cookie",
            "clé api",
            "://",
            "?",
            "&amp;",
        ]
        .iter()
        .any(|needle| lower.contains(needle))
}
impl Observation {
    pub(crate) fn new(
        site: &Site,
        session: &str,
        generation: u64,
        source: &str,
        v: Value,
    ) -> Read<Self> {
        let url = format!("{}front/ticket.php", site.home());
        if source.split(['?', '#']).next() != Some(url.as_str()) || v.to_string().len() > MAX_BYTES
        {
            return Err(INVALID);
        }
        let mut inventory: Inventory = serde_json::from_value(v).map_err(|_| INVALID)?;
        if inventory.title.trim().is_empty()
            || !safe(&inventory.title)
            || inventory.title.chars().count() > 256
        {
            inventory.title.clone_from(&url);
        }
        let mut keys = HashSet::new();
        if inventory.tables.len() > 100
            || inventory.tables.iter().any(|t| {
                t.column_count != t.headers.len()
                    || t.column_count > 256
                    || t.row_count > 100_000
                    || !safe(&t.label)
                    || !t.headers.iter().all(|s| safe(s))
                    || t.header_fingerprint.len() > 128
                    || t.header_fingerprint.is_empty()
                    || !t.key.strip_prefix("table-").is_some_and(|n| {
                        !n.is_empty() && n.len() <= 12 && n.bytes().all(|b| b.is_ascii_digit())
                    })
                    || !keys.insert(&t.key)
            })
        {
            return Err(INVALID);
        }
        let binding = Sha256::new()
            .chain_update(session)
            .chain_update(generation.to_be_bytes())
            .chain_update(source)
            .finalize()
            .into();
        Ok(Self {
            binding,
            url,
            inventory,
        })
    }
}

pub(crate) fn inspect_script(site: &Site) -> String {
    let path = json!(format!("{}front/ticket.php", site.home()));
    format!(
        r#"(()=>{{
if(location.origin+location.pathname!=={path} || document.querySelector('[aria-busy=true]'))return null;
if([...document.querySelectorAll('input[type=password],input[autocomplete=one-time-code],form#login,input[name=otp]')].some(n=>n.getClientRects().length))return null;
{LIST}
const state=window.__glpiPilot.inspect();
if(state.hasPasswordField || state.tables.length>100)return null;
const tables=state.tables.map(({{key,label,headers,rowCount,columnCount,headerFingerprint}})=>({{key,label,headers,rowCount,columnCount,headerFingerprint}}));
const data={{title:document.title,tables}};
return JSON.stringify(data).length>{MAX_BYTES}?null:data;
}})()"#
    )
}

#[derive(Clone, Default)]
pub(crate) struct Choices {
    revision: u64,
    binding: Option<[u8; 32]>,
    tables: Vec<Table>,
    selected: Option<usize>,
    remembered: Option<(String, String)>,
}
fn index(a: &Value, name: &str, count: usize) -> Read<usize> {
    let value = a.get(name).map_or(Some(0), Value::as_u64);
    value
        .and_then(|n| usize::try_from(n).ok())
        .filter(|n| *n < count)
        .ok_or(if name == "page" {
            "Valeur numérique hors limites : page"
        } else {
            "Valeur numérique hors limites : index"
        })
}
impl Choices {
    pub(crate) fn visibility(show: bool, open: bool) -> Read<Value> {
        if show && !open {
            return Err("Le navigateur piloté n’est pas encore ouvert.");
        }
        Ok(json!({"visible":show}))
    }
    pub(crate) fn unique(&self) -> bool {
        self.tables.len() == 1 && self.selected == Some(0)
    }
    pub(crate) fn clear(&mut self) {
        *self = Self {
            revision: self.revision,
            ..Default::default()
        };
    }
    fn advance(&mut self, n: u64) -> Read<u64> {
        self.revision = self.revision.checked_add(n).ok_or(STALE)?;
        Ok(self.revision)
    }
    pub(crate) fn apply(
        &mut self,
        tech: bool,
        op: &str,
        a: &Value,
        page: Option<&Observation>,
    ) -> Read<Value> {
        if !tech {
            return Err(ROLE);
        }
        if matches!(op, "collect.hide" | "collect.show") {
            return Self::visibility(op == "collect.show", page.is_some());
        }
        if matches!(op, "collect.pages" | "collect.connect") {
            let revision = self.advance(1)?;
            self.tables.clear();
            self.selected = None;
            self.binding = page.map(|p| p.binding);
            let Some(p) = page else {
                return Ok(
                    json!({"pages":[],"status":{"text":"Navigateur fermé","tableAvailable":false,"explicitReady":false}}),
                );
            };
            return Ok(
                json!({"pages":[{"index":0,"revision":revision,"title":p.inventory.title,"url":p.url}],
                "status":{"text":"Page disponible · « Extraire tout » lance le parcours complet.","tableAvailable":!p.inventory.tables.is_empty(),"explicitReady":false}}),
            );
        }
        if a["revision"].as_u64() != Some(self.revision) {
            return Err(STALE);
        }
        if op == "collect.inspect" {
            let bound = self.binding.ok_or("Ouvrez d’abord la connexion GLPI.")?;
            index(a, "page", 1)?;
            let p = page
                .filter(|p| p.binding == bound)
                .ok_or("Cet onglet a changé de recherche. Actualisez la liste des onglets.")?;
            let revision = self.advance(1)?;
            self.selected = None;
            self.tables.clone_from(&p.inventory.tables);
            return Ok(Value::Array(self.tables.iter().enumerate().map(|(i,t)|
                json!({"index":i,"revision":revision,"label":t.label,"headers":t.headers,"rowCount":t.row_count,"columnCount":t.column_count})).collect()));
        }
        let i = match op {
            "collect.table" if self.tables.is_empty() => {
                return Err("Inspectez les tableaux de l’onglet.");
            }
            "collect.table" => index(a, "index", self.tables.len())?,
            "collect.manual" => self.selected.ok_or("Inspectez et choisissez un tableau.")?,
            _ => return Err(INVALID),
        };
        let p = page
            .filter(|p| Some(p.binding) == self.binding)
            .ok_or(SEARCH)?;
        let t = self.tables.get(i).ok_or(CHANGED)?;
        if p.inventory.tables.len() != self.tables.len() || p.inventory.tables.get(i) != Some(t) {
            return Err(CHANGED);
        }
        if op == "collect.manual" {
            // The caller commits this revision only after a verified publication.
            self.advance(1)?;
            return Ok(Value::Null);
        }
        let recipe = (t.key.clone(), t.header_fingerprint.clone());
        let delta = if self.remembered.as_ref() == Some(&recipe) {
            1
        } else {
            2
        };
        let revision = self.advance(delta)?;
        self.selected = Some(i);
        self.remembered = Some(recipe);
        Ok(json!({"selected":true,"revision":revision,"label":self.tables[i].label}))
    }

    pub(crate) fn selected_script(&self, site: &Site, highlight: bool) -> Read<String> {
        let i = self.selected.ok_or(CHANGED)?;
        let t = self.tables.get(i).ok_or(CHANGED)?;
        let proof = json!({"index":i,"count":self.tables.len(),"key":t.key,"fingerprint":t.header_fingerprint,"headers":t.headers,
            "rows":t.row_count,"url":format!("{}front/ticket.php",site.home())});
        Ok(format!(
            r#"(()=>{{
const p={proof};
if(location.origin+location.pathname!==p.url || document.querySelector('[aria-busy=true]'))return null;
if([...document.querySelectorAll('input[type=password],input[autocomplete=one-time-code],form#login,input[name=otp]')].some(n=>n.getClientRects().length))return null;
{LIST}
const api=window.__glpiPilot, state=api.inspect(), t=state.tables[p.index];
if(state.hasPasswordField || state.tables.length!==p.count || !t || t.key!==p.key || t.headerFingerprint!==p.fingerprint || t.rowCount!==p.rows ||
    JSON.stringify(t.headers)!==JSON.stringify(p.headers) || state.tables.filter(x=>x.key===p.key).length!==1)return null;
if({highlight})return api.highlightTable(t.key).key===t.key;
const {{headers,rows,keys,warnings,expectedTotal,next}}=api.readTable(t.key);
if(rows.length>1000 || rows.length!==p.rows || next?.ambiguous || JSON.stringify(headers)!==JSON.stringify(p.headers))return null;
const result={{total:expectedTotal,more:!!next&&!next.disabled,sections:[{{kind:'list',name:'Tickets',headers,rows,keys,warnings}}]}};
return JSON.stringify(result).length>{MAX_BYTES}?null:result;
}})()"#
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn case() -> Value {
        serde_json::from_str(include_str!("../../../parity/browserchoices-session.json")).unwrap()
    }
    fn site() -> Site {
        Site::parse("https://session-glpi.test/glpi/").unwrap()
    }
    fn inventory(c: &Value, phase: &str) -> Value {
        let mut tables = c["tables"].clone();
        for t in tables.as_array_mut().unwrap() {
            t.as_object_mut().unwrap().remove("selector");
        }
        if phase == "empty" {
            tables = json!([])
        }
        json!({"title":if phase=="untitled"{""}else{"Mes tickets"},"tables":tables})
    }
    #[test]
    fn browserchoices_640_real_handlers_and_selection_revisions() {
        let c = case();
        let mut state = Choices::default();
        assert_eq!(c["initial"], state.revision);
        let calls = c["calls"].as_array().unwrap();
        assert_eq!(calls.len(), 31);
        for (i, s) in calls.iter().enumerate() {
            let phase = s["phase"].as_str().unwrap();
            let url = if phase == "changed" {
                &c["second"]
            } else {
                &c["first"]
            };
            let page = (phase != "closed").then(|| {
                Observation::new(
                    &site(),
                    "one",
                    1,
                    url.as_str().unwrap(),
                    inventory(&c, phase),
                )
                .unwrap()
            });
            let op = format!("collect.{}", s["name"].as_str().unwrap());
            let result = state.apply(s["role"] == "tech", &op, &s["input"], page.as_ref());
            assert_eq!(
                result.as_ref().err().copied().unwrap_or(""),
                s["error"],
                "step {i}"
            );
            assert_eq!(result.unwrap_or(Value::Null), s["answer"], "step {i}");
            assert_eq!(state.revision, s["revision"], "step {i}");
        }
    }
    #[test]
    fn browserchoices_rejects_replaced_dom_reconnection_and_hidden_fields() {
        let c = case();
        let observe = |session: &str, v: Value| {
            Observation::new(&site(), session, 1, c["first"].as_str().unwrap(), v)
        };
        let mut data = inventory(&c, "list");
        let p = observe("one", data.clone()).unwrap();
        let q = observe("two", data.clone()).unwrap();
        let mut state = Choices::default();
        let pages = state
            .apply(true, "collect.connect", &json!({}), Some(&p))
            .unwrap();
        assert!(!pages.to_string().contains("query="));
        assert!(
            state
                .apply(true, "collect.inspect", &json!({"revision":1}), Some(&q))
                .is_err()
        );
        let reply = state
            .apply(true, "collect.inspect", &json!({"revision":1}), Some(&p))
            .unwrap()
            .to_string();
        assert!(!reply.contains("table-1") && !reply.contains("selector"));
        data["tables"][0]["headers"][0] = json!("Utilisateur");
        let changed = observe("one", data.clone()).unwrap();
        let choose = json!({"revision":2});
        assert!(
            state
                .apply(true, "collect.table", &choose, Some(&changed))
                .is_err()
        );
        state
            .apply(true, "collect.table", &choose, Some(&p))
            .unwrap();
        assert!(
            !state
                .selected_script(&site(), true)
                .unwrap()
                .contains("query=A")
        );
        assert!(
            state
                .selected_script(&site(), false)
                .unwrap()
                .contains("api.readTable(t.key)")
        );
        let read = json!({"revision":4});
        assert!(
            state
                .apply(true, "collect.manual", &read, Some(&q))
                .is_err()
        );
        assert!(
            state
                .apply(true, "collect.manual", &read, Some(&changed))
                .is_err()
        );
        assert!(state.apply(true, "collect.manual", &read, Some(&p)).is_ok());
        state.clear();
        assert!(state.selected_script(&site(), true).is_err());
        assert!(inspect_script(&site()).contains("location.origin+location.pathname"));
        data["tables"][0]["headers"][0] = json!("jeton");
        assert!(observe("one", data).is_err());
        let mut data = inventory(&c, "list");
        data["tables"][0]["selector"] = json!("#evil");
        assert!(observe("one", data).is_err());
    }
}
