//! Preview a collection on the last verified list. No GLPI request, and
//! no selection from a different revision may be reused.
use super::*;
use glpi_pilot::copies::lists::mapping::norm;
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};
mod inventory;
mod selection;
pub(in crate::ui::original) use selection::Selection;
mod review;
#[cfg(test)]
mod tests;

const DATES: [&str; 5] = ["created", "updated", "resolved", "closed", "due"];
const PERSON: [&str; 7] = [
    "assignee",
    "group",
    "requester",
    "updatedBy",
    "followupAuthor",
    "taskAuthor",
    "team",
];
const INITIAL: [&str; 7] = [
    "assignee",
    "group",
    "requester",
    "status",
    "category",
    "entity",
    "team",
];
const INVALID: &str =
    "Le périmètre de collecte contient un filtre invalide, une date incorrecte ou trop de valeurs.";
const STALE: &str = "La sélection a changé. Prévisualiser de nouveau le périmètre.";
const AVAILABLE: &str = "Les filtres portent sur le relevé chargé. Les tickets apparus depuis ce relevé seront proposés après son actualisation.";
const ABSENT: &str = "Charger un relevé de la liste GLPI pour choisir les tickets à collecter. Les filtres utiliseront ses colonnes et sa date d’observation.";
const UNSAFE: &str =
    "Cette action exige un relevé GLPI actuel dont la recherche et le contexte sont confirmés.";
const DEMO: &str = "Les données simulées ne peuvent pas préparer une collecte GLPI réelle.";

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Filter {
    column: String,
    values: Vec<String>,
}
#[derive(Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
struct Scope {
    version: u32,
    enabled: bool,
    date_role: String,
    from_date: String,
    to_date: String,
    ticket_ids: Vec<String>,
    text: String,
    similar_subject: String,
    fields: Vec<Filter>,
}
impl Default for Scope {
    fn default() -> Self {
        Self {
            version: 1,
            enabled: false,
            date_role: "created".into(),
            from_date: String::new(),
            to_date: String::new(),
            ticket_ids: vec![],
            text: String::new(),
            similar_subject: String::new(),
            fields: vec![],
        }
    }
}
impl Scope {
    fn parse(a: &Value) -> Local<Self> {
        let s: Self = serde_json::from_value(a.clone()).map_err(|_| INVALID)?;
        let valid_date = |v: &str| {
            v.is_empty()
                || (v.len() == 10
                    && !v.starts_with("0000")
                    && chrono::NaiveDate::parse_from_str(v, "%Y-%m-%d")
                        .is_ok_and(|d| d.to_string() == v))
        };
        let short = |v: &str| v.encode_utf16().count() <= 2000;
        let mut names = HashSet::new();
        if s.version != 1
            || !DATES.contains(&s.date_role.as_str())
            || !valid_date(&s.from_date)
            || !valid_date(&s.to_date)
            || !s.to_date.is_empty() && s.to_date < s.from_date
            || s.ticket_ids.len() > 10_000
            || s.ticket_ids.iter().any(|id| {
                id.len() > 20
                    || !id.bytes().all(|b| b.is_ascii_digit())
                    || !id.parse::<u64>().is_ok_and(|v| v > 0)
            })
            || !short(&s.text)
            || !short(&s.similar_subject)
            || s.fields.len() > 20
            || s.fields.iter().any(|f| {
                f.column.trim().is_empty()
                    || f.column.encode_utf16().count() > 10_000
                    || !names.insert(&f.column)
                    || f.values.is_empty()
                    || f.values.len() > 2048
                    || f.values.iter().any(|v| v.trim().is_empty() || !short(v))
            })
        {
            return Err(INVALID);
        }
        Ok(s)
    }
}
fn number(a: &Value, key: &str, default: usize, min: usize, max: usize) -> Local<usize> {
    a.get(key).map_or(Ok(default), |v| {
        v.as_u64()
            .and_then(|n| usize::try_from(n).ok())
            .filter(|n| (min..=max).contains(n))
            .ok_or(match key {
                "offset" => "Valeur numérique hors limites : offset",
                "index" => "Valeur numérique hors limites : index",
                _ => "Valeur numérique hors limites : limit",
            })
    })
}
struct Pending {
    token: String,
    revision: u64,
    epoch: i64,
    source: String,
    queues: Vec<review::Group>,
    scope: Value,
    inventory: Value,
    targets: Vec<String>,
}
#[derive(Default)]
pub(super) struct Session {
    pending: Option<Pending>,
}
pub(super) struct Context<'a> {
    pub work: &'a Work<'a>,
    pub source: &'a Value,
    pub zone: &'a str,
    pub order: &'a str,
    pub lookup: &'a dyn Fn(&str) -> Local<Option<crate::document::Doc>>,
    pub deferred: Option<&'a std::collections::BTreeMap<String, crate::library::capture::Deferral>>,
    pub saved: Option<&'a crate::library::capture::desktop::SavedPlan>,
}
impl Context<'_> {
    fn message(&self) -> &'static str {
        match self.work.file {
            None => ABSENT,
            Some(f) if f.test_mode => DEMO,
            _ if !adapters::reference::can_write(self.work, self.source) => UNSAFE,
            _ => AVAILABLE,
        }
    }
    fn preflight(&self, checked: usize, reliable: usize) -> Value {
        let missing = checked - reliable;
        let (state, message) = if checked == 0 {
            ("unknown","Les dates seront contrôlées dans l’index GLPI avant la lecture des fiches. Aucun réglage de fuseau n’est déduit automatiquement.".to_owned())
        } else if reliable == 0 {
            (
                "warning",
                format!(
                    "Aucune des {checked} dates de modification du relevé conservé n’est interprétable. Vérifiez le format et le fuseau dans les réglages de bibliothèque. La collecte vérifiera d’abord l’index GLPI actuel et arrêtera la lecture des fiches si aucune date n’y est fiable."
                ),
            )
        } else if missing > 0 {
            (
                "warning",
                format!(
                    "{missing} date(s) de modification sur {checked} restent non fiables. Les contenus de ces tickets pourront être conservés, mais leur fraîcheur ne pourra pas être confirmée tant que leur date reste absente ou ambiguë."
                ),
            )
        } else {
            (
                "ready",
                format!(
                    "Les {checked} dates de modification sont interprétables. Les versions et le périmètre seront encore contrôlés en ligne avant de confirmer les contenus."
                ),
            )
        };
        json!({"state":state,"checked":checked,"reliableDates":reliable,"unreliableDates":missing,
            "sourceTimeZone":self.zone,"sourceDateOrder":self.order,"messages":[message]})
    }
}
impl Session {
    fn queues(&self, ctx: &Context<'_>, a: &Value) -> Local<Value> {
        let pending = self
            .pending
            .as_ref()
            .filter(|v| !v.queues.is_empty())
            .ok_or(STALE)?;
        let token = field(a, "previewToken", 32, "Champ texte invalide : previewToken")?;
        if token != pending.token
            || pending.epoch != policy::generation()
            || pending.revision != ctx.work.revision
            || ctx.message() != AVAILABLE
            || inventory::identity(ctx)? != pending.source
        {
            return Err(STALE);
        }
        let offset = number(a, "offset", 0, 0, i32::MAX as usize)?;
        if a.get("index").is_some() {
            let i = number(a, "index", 0, 0, pending.queues.len() - 1)?;
            let list: Vec<_> = pending.queues[i]
                .ids
                .iter()
                .skip(offset)
                .take(1000)
                .collect();
            return Ok(json!({"candidates":list}));
        }
        let rows: Vec<_> = pending
            .queues
            .iter()
            .skip(offset)
            .take(25)
            .map(review::Group::view)
            .collect();
        Ok(json!({"rows":rows}))
    }
    pub(super) fn request(
        &mut self,
        ctx: &Context<'_>,
        op: &str,
        a: &Value,
        generate: impl FnOnce() -> Local<String>,
    ) -> Local<Value> {
        if ctx.work.role == Role::User {
            return Err(DENIED);
        }
        if op == "library.collection.queues" {
            return self.queues(ctx, a);
        }
        let msg = ctx.message();
        let available = msg == AVAILABLE;
        let mut response = json!({"scope":Scope::default(),"catalog":null,"coverage":null,"preflight":ctx.preflight(0,0),
            "inventory":null,"available":available,"globalTotal":null,"message":msg,"previewToken":"","warnings":[],
            "teams":[],"queueCount":0,"descriptionAvailable":false,"shortDescriptions":0});
        if op == "library.collection.scope" {
            let col = field(a, "column", 10_000, "Champ texte invalide : column")?;
            if col.is_empty() {
                response["teams"] = demo::tableaux::weather::collection_teams(ctx.work.settings)?;
            }
            if !available {
                return if col.is_empty() {
                    Ok(response)
                } else {
                    Err(msg)
                };
            }
            let input = inventory::Input::new(ctx)?;
            response["catalog"] = input.catalog(
                col,
                field(a, "search", 2000, "Champ texte invalide : search")?,
                number(a, "limit", 200, 1, 500)?,
            )?;
            if col.is_empty() {
                if let Some(saved) = ctx.saved {
                    response["scope"] = saved.scope.clone();
                    response["coverage"] = saved.coverage.clone();
                    response["preflight"] = ctx.preflight(saved.checked, saved.reliable);
                    response["inventory"] = saved.for_list(&input.view());
                } else {
                    response["inventory"] = input.inventory()
                }
            } else {
                response["scope"]["enabled"] = json!(true);
                response["preflight"] = Value::Null;
            }
            return Ok(response);
        }
        if op != "library.collection.preview" {
            return Err(BAD);
        }
        let scope = Scope::parse(&a["scope"])?;
        response["scope"] = json!(scope);
        if !scope.enabled {
            self.pending = None;
            if a["countGlobal"] == true {
                return Err("Le comptage global nécessite une lecture de la liste GLPI.");
            }
            response["available"] = json!(true);
            response["message"] = json!("Le total sera vérifié au démarrage dans la session GLPI.");
            response["previewToken"] = json!(generate()?);
            return Ok(response);
        }
        if !available {
            return Err(msg);
        }
        let input = inventory::Input::new(ctx)?;
        response["teams"] = demo::tableaux::weather::collection_teams(ctx.work.settings)?;
        response["catalog"] = input.catalog("", "", 200)?;
        let mut targets = Vec::new();
        let queues = input.select(&scope, &mut response, &mut targets)?;
        let token = generate()?;
        response["previewToken"] = json!(token);
        response["queueCount"] = json!(queues.len());
        self.pending = Some(Pending {
            token,
            revision: ctx.work.revision,
            epoch: policy::generation(),
            source: input.fingerprint,
            queues,
            scope: json!(scope),
            inventory: response["inventory"].clone(),
            targets,
        });
        Ok(response)
    }
}
