//! In-memory simulation wiring for field.* material preparation operations against Demo.
use super::{BAD, Demo, Local, team};
use crate::{analytics::site_id, ical::printable};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};
use std::fmt::Write as _;
use std::time::{Duration, Instant};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "field.get",
    "field.options",
    "field.open",
    "field.close",
    "field.save",
    "field.kits",
    "field.catalogue.get",
    "field.catalogue.save",
    "field.report",
    "field.printed",
    "field.versions",
    "field.conflict.resolve",
];

const CATALOGUE_ID: &str = "field-catalogue";
const DRAFT_TTL: Duration = Duration::from_secs(1800);
const STALE_REV: &str = "Le relevé ou le contexte a changé. Rouvrez la préparation avant d’enregistrer ; saisie conservée.";
const DRAFT_EXPIRED: &str =
    "Cette préparation doit être rouverte avant enregistrement. Saisie non envoyée.";
const ARCHIVE_ONLY: &str = "Archivez une référence ou une catégorie au lieu de la retirer.";
const NOT_FOUND: &str = "Cette préparation n’existe plus. Actualisez la liste.";
const BAD_PLAN: &str = "Vérifiez la préparation, les références et les quantités.";
const BAD_PRINT_TOKEN: &str = "Cet aperçu n’est plus le dernier affiché.";

#[derive(Default)]
pub(super) struct State {
    catalogue: Option<Catalogue>,
    catalogue_rev: u64,
    plans: BTreeMap<String, StoredPlan>,
    drafts: BTreeMap<String, Draft>,
    print_markers: BTreeMap<String, PrintMarker>,
    briefings: BTreeMap<String, BriefingSaved>,
}

#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Category {
    id: String,
    name: String,
    archived: bool,
}

#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Reference {
    id: String,
    category_id: String,
    code: String,
    label: String,
    unit: String,
    note: String,
    archived: bool,
}

#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Catalogue {
    schema_version: u32,
    categories: Vec<Category>,
    references: Vec<Reference>,
}

#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Owner {
    kind: String,
    key: String,
}

#[derive(Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct MaterialLine {
    id: String,
    reference_id: String,
    #[serde(default)]
    code: String,
    label: String,
    #[serde(default)]
    category: String,
    unit: String,
    quantity: f64,
    #[serde(default)]
    prepared_quantity: f64,
    #[serde(default)]
    reusable: bool,
    #[serde(default)]
    note: String,
}

#[derive(Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Plan {
    id: String,
    owner: Owner,
    title: String,
    #[serde(default)]
    site_id: String,
    #[serde(default)]
    site_name: String,
    #[serde(default)]
    address: String,
    #[serde(default)]
    contact: String,
    #[serde(default)]
    planned_start: Option<String>,
    #[serde(default)]
    planned_end: Option<String>,
    #[serde(default)]
    participant_keys: Vec<String>,
    #[serde(default)]
    tour_ids: Vec<String>,
    state: String,
    #[serde(default)]
    lines: Vec<MaterialLine>,
    #[serde(default)]
    no_materials_required: bool,
    #[serde(default)]
    preparation_note: String,
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct TicketSnap {
    key: String,
    id: String,
    title: String,
    description: String,
    status: String,
    #[serde(rename = "type")]
    kind: String,
    requester: String,
    observed_at: String,
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct PlanDoc {
    plan: Plan,
    tickets: Vec<TicketSnap>,
    participant_labels: Vec<String>,
    observed_at_utc: String,
    source_stamp: String,
    #[serde(default)]
    resolved_conflict_keys: Vec<String>,
}

#[derive(Clone)]
struct ConflictVersion {
    id: String,
    recorded_at: String,
    author: String,
    updated_at: String,
    incoming: PlanDoc,
}

#[derive(Clone)]
struct StoredPlan {
    doc: PlanDoc,
    revision: u64,
    updated_at: String,
    conflicts: Vec<ConflictVersion>,
}

#[derive(Clone)]
struct SourceReq {
    ticket_key: String,
    occurrence_key: String,
    from: String,
    to: String,
}

struct Draft {
    doc: PlanDoc,
    source_req: Option<SourceReq>,
    source_rev: u64,
    expected_rev: u64,
    created: Instant,
}

#[derive(Clone)]
struct PrintMarker {
    key: String,
    fields: BTreeMap<String, String>,
}

#[derive(Clone)]
struct BriefingSaved {
    created_at: String,
    fields: BTreeMap<String, String>,
}

fn valid_text(s: &str, max_utf16: usize, required: bool) -> bool {
    (!required || !s.trim().is_empty())
        && s.encode_utf16().count() <= max_utf16
        && !s
            .chars()
            .any(|c| matches!(c, '\0' | '\u{202a}'..='\u{202e}' | '\u{2066}'..='\u{2069}'))
}

fn valid_key(s: &str) -> bool {
    !s.is_empty()
        && s.len() <= 100
        && s.bytes()
            .all(|b| b.is_ascii_alphanumeric() || b"-_.".contains(&b))
}

fn valid_unit(u: &str) -> bool {
    matches!(u, "piece" | "metre" | "lot")
}

fn valid_qty(q: f64, p: f64, unit: &str) -> bool {
    if !valid_unit(unit)
        || !q.is_finite()
        || !p.is_finite()
        || q <= 0.0
        || q > 10_000.0
        || p < 0.0
        || p > q
    {
        return false;
    }
    if unit != "metre" && (q.fract() != 0.0 || p.fract() != 0.0) {
        return false;
    }
    ((q * 1000.0).round() - q * 1000.0).abs() < 1e-6
        && ((p * 1000.0).round() - p * 1000.0).abs() < 1e-6
}

impl Catalogue {
    fn defaults() -> Self {
        Self {
            schema_version: 1,
            categories: vec![
                Category {
                    id: "cablage".into(),
                    name: "Câblage (démonstration)".into(),
                    archived: false,
                },
                Category {
                    id: "poste".into(),
                    name: "Poste et affichage (démonstration)".into(),
                    archived: false,
                },
            ],
            references: vec![
                Reference {
                    id: "rj45-3m".into(),
                    category_id: "cablage".into(),
                    code: "DEMO-RJ45".into(),
                    label: "Cordon réseau RJ45 3 m (fictif)".into(),
                    unit: "piece".into(),
                    note: "Référence de démonstration uniquement.".into(),
                    archived: false,
                },
                Reference {
                    id: "cable-bobine".into(),
                    category_id: "cablage".into(),
                    code: "DEMO-CAB".into(),
                    label: "Câble réseau au mètre (fictif)".into(),
                    unit: "metre".into(),
                    note: "Référence de démonstration uniquement.".into(),
                    archived: false,
                },
                Reference {
                    id: "adaptateur-dp".into(),
                    category_id: "poste".into(),
                    code: "DEMO-DP".into(),
                    label: "Adaptateur vidéo DisplayPort (fictif)".into(),
                    unit: "piece".into(),
                    note: "Référence de démonstration uniquement.".into(),
                    archived: false,
                },
            ],
        }
    }

    fn validate(&self) -> Local<()> {
        if self.schema_version != 1 || self.categories.len() > 100 || self.references.len() > 2000 {
            return Err(BAD_PLAN);
        }
        let mut cats = BTreeSet::new();
        let mut refs = BTreeSet::new();
        for c in &self.categories {
            if !valid_key(&c.id) || !valid_text(&c.name, 120, true) || !cats.insert(c.id.as_str()) {
                return Err(BAD_PLAN);
            }
        }
        for r in &self.references {
            if !valid_key(&r.id)
                || !refs.insert(r.id.as_str())
                || !cats.contains(r.category_id.as_str())
                || !valid_text(&r.label, 180, true)
                || !valid_text(&r.code, 100, false)
                || !valid_text(&r.note, 2000, false)
                || !valid_unit(&r.unit)
            {
                return Err(BAD_PLAN);
            }
        }
        Ok(())
    }

    fn replaces(&self, old: &Self) -> Local<()> {
        self.validate()?;
        if old
            .categories
            .iter()
            .any(|a| !self.categories.iter().any(|b| b.id == a.id))
            || old
                .references
                .iter()
                .any(|a| !self.references.iter().any(|b| b.id == a.id))
        {
            return Err(ARCHIVE_ONLY);
        }
        Ok(())
    }

    fn active_ref(&self, id: &str) -> Option<(&Reference, &Category)> {
        let r = self.references.iter().find(|r| r.id == id && !r.archived)?;
        let c = self
            .categories
            .iter()
            .find(|c| c.id == r.category_id && !c.archived)?;
        Some((r, c))
    }
}

impl Plan {
    fn validate(&self) -> Local<()> {
        if !matches!(self.owner.kind.as_str(), "ticket" | "intervention")
            || self.owner.key.is_empty()
            || !valid_text(&self.title, 300, true)
            || !valid_text(&self.site_name, 200, false)
            || !valid_text(&self.preparation_note, 4000, false)
            || !matches!(self.state.as_str(), "planned" | "done" | "cancelled")
            || self.lines.len() > 100
            || (self.no_materials_required && !self.lines.is_empty())
        {
            return Err(BAD_PLAN);
        }
        let mut ids = BTreeSet::new();
        for l in &self.lines {
            if !valid_key(&l.id)
                || !ids.insert(l.id.as_str())
                || !valid_key(&l.reference_id)
                || !valid_text(&l.label, 180, true)
                || !valid_text(&l.code, 100, false)
                || !valid_text(&l.category, 120, false)
                || !valid_text(&l.note, 2000, false)
                || !valid_qty(l.quantity, l.prepared_quantity, &l.unit)
            {
                return Err(BAD_PLAN);
            }
        }
        Ok(())
    }

    fn readiness(&self) -> &'static str {
        match self.state.as_str() {
            "done" => "done",
            "cancelled" => "cancelled",
            _ if self.no_materials_required => "none",
            _ if self.lines.is_empty() => "unspecified",
            _ if self
                .lines
                .iter()
                .all(|l| (l.prepared_quantity - l.quantity).abs() < 1e-6) =>
            {
                "ready"
            }
            _ if self.lines.iter().any(|l| l.prepared_quantity > 0.0) => "partial",
            _ => "to-prepare",
        }
    }
}

fn id_for(owner: &Owner) -> String {
    crate::document::hash(
        serde_json::to_vec(&[
            "glpi-pilot.preparation.v1",
            owner.kind.as_str(),
            owner.key.as_str(),
            "",
        ])
        .expect("strings"),
    )[..32]
        .to_owned()
}

fn opt_text<'a>(a: &'a Value, k: &str, max: usize) -> Local<&'a str> {
    match a.get(k) {
        None | Some(Value::Null) => Ok(""),
        Some(Value::String(s)) if s.encode_utf16().count() <= max => Ok(s.trim()),
        _ => Err(BAD),
    }
}

fn opt_bool(a: &Value, k: &str, default: bool) -> Local<bool> {
    match a.get(k) {
        None | Some(Value::Null) => Ok(default),
        Some(Value::Bool(b)) => Ok(*b),
        _ => Err(BAD),
    }
}

fn opt_usize(a: &Value, k: &str, default: usize, min: usize, max: usize) -> Local<usize> {
    match a.get(k) {
        None | Some(Value::Null) => Ok(default),
        Some(v) => {
            let n = usize::try_from(v.as_u64().ok_or(BAD)?).map_err(|_| BAD)?;
            (min..=max).contains(&n).then_some(n).ok_or(BAD)
        }
    }
}

fn req_rev(a: &Value, k: &str) -> Local<u64> {
    a.get(k).and_then(Value::as_u64).ok_or(BAD)
}

fn now_utc() -> String {
    chrono::DateTime::<chrono::Utc>::from(std::time::SystemTime::now()).to_rfc3339()
}

fn summarize(plans: &[&Plan], warnings: Vec<String>) -> Value {
    let (mut unspec, mut to_prep, mut partial, mut ready, mut none) =
        (0usize, 0usize, 0usize, 0usize, 0usize);
    type MaterialTotal = (String, String, f64, f64, f64, Vec<String>);
    let mut totals: BTreeMap<(String, String), MaterialTotal> = BTreeMap::new();
    for p in plans {
        match p.readiness() {
            "unspecified" => unspec += 1,
            "to-prepare" => to_prep += 1,
            "partial" => partial += 1,
            "ready" => ready += 1,
            "none" => none += 1,
            _ => {}
        }
        for l in &p.lines {
            let entry = totals
                .entry((l.reference_id.clone(), l.unit.clone()))
                .or_insert_with(|| (l.code.clone(), l.label.clone(), 0.0, 0.0, 0.0, Vec::new()));
            entry.2 += l.quantity;
            entry.3 += l.prepared_quantity;
            if l.reusable {
                entry.4 += l.quantity;
            }
            if !p.site_name.is_empty() {
                entry
                    .5
                    .push(format!("{} · {} {}", p.site_name, l.quantity, l.unit));
            }
        }
    }
    let materials: Vec<Value> = totals
        .into_iter()
        .map(
            |((reference_id, unit), (code, label, qty, prep, reuse, site_needs))| {
                json!({
                    "referenceId": reference_id,
                    "code": code,
                    "label": label,
                    "unit": unit,
                    "quantity": qty,
                    "preparedQuantity": prep,
                    "remainingQuantity": (qty - prep).max(0.0),
                    "loadQuantity": qty,
                    "reusableQuantity": reuse,
                    "siteNeeds": site_needs
                })
            },
        )
        .collect();
    json!({
        "planCount": plans.len(),
        "unspecifiedCount": unspec,
        "toPrepareCount": to_prep,
        "partlyPreparedCount": partial,
        "readyCount": ready,
        "noMaterialsCount": none,
        "materials": materials,
        "warnings": warnings
    })
}

fn briefing_fields(docs: &[&PlanDoc]) -> BTreeMap<String, String> {
    let mut fields = BTreeMap::new();
    for d in docs {
        let p = &d.plan;
        let tag = format!(" · fiche {}", &p.id[..8.min(p.id.len())]);
        fields.insert(
            format!("Consignes de préparation{tag}"),
            crate::document::hash(format!("{}|{}", p.preparation_note, p.contact)),
        );
        fields.insert(
            format!("Site de la fiche{tag}"),
            crate::document::hash(format!("{}|{}|{}", p.site_id, p.site_name, p.address)),
        );
        fields.insert(
            format!("Horaire et état{tag}"),
            crate::document::hash(
                serde_json::to_vec(&(
                    &p.state,
                    &p.planned_start,
                    &p.planned_end,
                    &p.participant_keys,
                ))
                .unwrap_or_default(),
            ),
        );
        fields.insert(
            format!("Besoins matériels{tag}"),
            crate::document::hash(
                serde_json::to_vec(&(p.no_materials_required, &p.lines)).unwrap_or_default(),
            ),
        );
    }
    fields
}

impl Demo {
    fn catalogue_ref(&mut self) -> &Catalogue {
        self.materiel
            .catalogue
            .get_or_insert_with(Catalogue::defaults)
    }

    fn catalogue_reply(&mut self) -> Value {
        let rev = self.materiel.catalogue_rev;
        let cat = self.catalogue_ref().clone();
        json!({
            "catalogue": cat,
            "revision": rev,
            "pending": false,
            "conflicts": 0,
            "readOnly": false,
            "id": CATALOGUE_ID
        })
    }

    fn resolve_source(&self, req: &SourceReq, rev: u64) -> Local<PlanDoc> {
        let has_t = !req.ticket_key.is_empty();
        let has_o = !req.occurrence_key.is_empty();
        if has_t == has_o {
            return Err("Choisissez exactement un ticket ou une visite.");
        }
        let observed = self.opened.format("%Y-%m-%dT%H:%M:%S").to_string();
        if has_t {
            let idx = (0..self.table.rows().len())
                .find(|&i| self.key(i) == req.ticket_key)
                .ok_or("Le ticket est absent du relevé courant.")?;
            let r = &self.table.rows()[idx];
            let owner = Owner {
                kind: "ticket".into(),
                key: req.ticket_key.clone(),
            };
            let sid = if r[19].is_empty() {
                String::new()
            } else {
                site_id(&r[19])
            };
            let pkeys = if r[7].is_empty() {
                vec![]
            } else {
                vec![r[7].to_uppercase()]
            };
            let plabels = if r[7].is_empty() {
                vec![]
            } else {
                vec![r[7].clone()]
            };
            let active = !matches!(r[2].as_str(), "Résolu" | "Clos");
            let plan = Plan {
                id: id_for(&owner),
                owner,
                title: r[1].chars().take(300).collect(),
                site_id: sid,
                site_name: r[19].chars().take(200).collect(),
                address: String::new(),
                contact: String::new(),
                planned_start: None,
                planned_end: None,
                participant_keys: pkeys,
                tour_ids: vec![],
                state: if active { "planned" } else { "done" }.into(),
                lines: vec![],
                no_materials_required: false,
                preparation_note: String::new(),
            };
            let ticket = TicketSnap {
                key: req.ticket_key.clone(),
                id: r[0].clone(),
                title: r[1].clone(),
                description: r[18].clone(),
                status: r[2].clone(),
                kind: r[13].clone(),
                requester: r[6].clone(),
                observed_at: observed.clone(),
            };
            let stamp = crate::document::hash(
                serde_json::to_vec(&(&plan, &ticket, &plabels)).map_err(|_| BAD)?,
            );
            return Ok(PlanDoc {
                plan,
                tickets: vec![ticket],
                participant_labels: plabels,
                observed_at_utc: now_utc(),
                source_stamp: stamp,
                resolved_conflict_keys: vec![],
            });
        }
        let from = if req.from.is_empty() {
            (self.opened.date() - chrono::Duration::days(14)).to_string()
        } else {
            req.from.clone()
        };
        let to = if req.to.is_empty() {
            (self.opened.date() + chrono::Duration::days(45)).to_string()
        } else {
            req.to.clone()
        };
        let cal = self.diary(
            "calendar.get",
            &json!({ "from": from, "to": to, "scope": "all" }),
            rev,
            None,
            self.opened,
        )?;
        let occ = cal["occurrences"]
            .as_array()
            .and_then(|arr| arr.iter().find(|o| o["key"] == req.occurrence_key))
            .ok_or("L’intervention est absente du planning sur cette période.")?;
        if occ["kind"] == "unavailability" {
            return Err("Cette entrée est une indisponibilité, pas une intervention à préparer.");
        }
        let owner = Owner {
            kind: "intervention".into(),
            key: req.occurrence_key.clone(),
        };
        let location = occ["location"].as_str().unwrap_or("").to_owned();
        let sid = if location.is_empty() {
            String::new()
        } else {
            site_id(&location)
        };
        let pkeys: Vec<String> = occ["participantKeys"]
            .as_array()
            .map(|a| {
                a.iter()
                    .filter_map(|v| v.as_str().map(str::to_owned))
                    .collect()
            })
            .unwrap_or_default();
        let plabels: Vec<String> = pkeys
            .iter()
            .map(|k| {
                self.seed_people
                    .get(k)
                    .cloned()
                    .unwrap_or_else(|| k.clone())
            })
            .collect();
        let st = match occ["state"].as_str().unwrap_or("planned") {
            "done" => "done",
            "cancelled" => "cancelled",
            _ => "planned",
        };
        let mut tickets = Vec::new();
        if let Some(arr) = occ["tickets"].as_array() {
            for t in arr {
                let tk = t["key"].as_str().unwrap_or("");
                if let Some(idx) = (0..self.table.rows().len()).find(|&i| self.key(i) == tk) {
                    let r = &self.table.rows()[idx];
                    tickets.push(TicketSnap {
                        key: tk.to_owned(),
                        id: r[0].clone(),
                        title: r[1].clone(),
                        description: r[18].clone(),
                        status: r[2].clone(),
                        kind: r[13].clone(),
                        requester: r[6].clone(),
                        observed_at: observed.clone(),
                    });
                }
            }
        }
        let plan = Plan {
            id: id_for(&owner),
            owner,
            title: occ["title"]
                .as_str()
                .unwrap_or("Intervention")
                .chars()
                .take(300)
                .collect(),
            site_id: sid,
            site_name: location.chars().take(200).collect(),
            address: occ["address"].as_str().unwrap_or("").to_owned(),
            contact: occ["contact"].as_str().unwrap_or("").to_owned(),
            planned_start: occ["startUtc"].as_str().map(str::to_owned),
            planned_end: occ["endUtc"].as_str().map(str::to_owned),
            participant_keys: pkeys,
            tour_ids: vec![],
            state: st.into(),
            lines: vec![],
            no_materials_required: false,
            preparation_note: String::new(),
        };
        let occ_rev = occ["revision"].as_u64().unwrap_or(0);
        let stamp = crate::document::hash(
            serde_json::to_vec(&(&plan, &tickets, &plabels, occ_rev)).map_err(|_| BAD)?,
        );
        Ok(PlanDoc {
            plan,
            tickets,
            participant_labels: plabels,
            observed_at_utc: now_utc(),
            source_stamp: stamp,
            resolved_conflict_keys: vec![],
        })
    }

    fn observe(&self, recorded: &PlanDoc, rev: u64) -> (PlanDoc, &'static str, &'static str, bool) {
        let req = if recorded.plan.owner.kind == "ticket" {
            SourceReq {
                ticket_key: recorded.plan.owner.key.clone(),
                occurrence_key: String::new(),
                from: String::new(),
                to: String::new(),
            }
        } else {
            SourceReq {
                ticket_key: String::new(),
                occurrence_key: recorded.plan.owner.key.clone(),
                from: String::new(),
                to: String::new(),
            }
        };
        match self.resolve_source(&req, rev) {
            Ok(mut fresh) => {
                fresh.plan.lines = recorded.plan.lines.clone();
                fresh.plan.no_materials_required = recorded.plan.no_materials_required;
                fresh.plan.preparation_note = recorded.plan.preparation_note.clone();
                fresh.resolved_conflict_keys = recorded.resolved_conflict_keys.clone();
                let changed = fresh.source_stamp != recorded.source_stamp;
                (
                    fresh,
                    if changed { "updated" } else { "current" },
                    if changed {
                        "Contexte rapproché du planning ou du relevé. Matériel conservé ; aucune écriture GLPI."
                    } else {
                        "Contexte rapproché des données de simulation."
                    },
                    true,
                )
            }
            Err(msg) => (recorded.clone(), "missing", msg, false),
        }
    }

    pub(in crate::ui::original) fn materiel(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        match op {
            "field.catalogue.get" => Ok(self.catalogue_reply()),
            "field.catalogue.save" => self.field_catalogue_save(a),
            "field.options" => self.field_options(rev),
            "field.open" => self.field_open(a, rev),
            "field.close" => {
                let token = opt_text(a, "token", 64)?;
                self.materiel.drafts.remove(token);
                Ok(json!({ "closed": true }))
            }
            "field.save" => self.field_save(a, rev),
            "field.get" => self.field_get(a, rev),
            "field.kits" => self.field_kits(a),
            "field.report" => self.field_report(a, rev),
            "field.printed" => self.field_printed(a),
            "field.versions" => self.field_versions(a),
            "field.conflict.resolve" => self.field_conflict_resolve(a),
            _ => Err(BAD),
        }
    }

    fn field_catalogue_save(&mut self, a: &Value) -> Local<Value> {
        let expected = req_rev(a, "expectedRevision")?;
        if expected != self.materiel.catalogue_rev {
            return Err("Le catalogue a changé. Rechargez-le avant d’enregistrer.");
        }
        let next: Catalogue = serde_json::from_value(a.get("catalogue").cloned().ok_or(BAD)?)
            .map_err(|_| BAD_PLAN)?;
        let old = self.catalogue_ref().clone();
        next.replaces(&old)?;
        self.materiel.catalogue = Some(next);
        self.materiel.catalogue_rev += 1;
        Ok(self.catalogue_reply())
    }

    fn field_options(&mut self, rev: u64) -> Local<Value> {
        let mut sites_map: BTreeMap<String, String> = BTreeMap::new();
        for r in self.table.rows() {
            let name = r[19].trim();
            if !name.is_empty() {
                sites_map
                    .entry(site_id(name))
                    .or_insert_with(|| name.to_owned());
            }
        }
        for p in self.materiel.plans.values() {
            if !p.doc.plan.site_id.is_empty() {
                sites_map
                    .entry(p.doc.plan.site_id.clone())
                    .or_insert_with(|| p.doc.plan.site_name.clone());
            }
        }
        let sites: Vec<Value> = sites_map
            .into_iter()
            .map(|(id, label)| json!({ "id": id, "label": label }))
            .collect();
        let technicians: Vec<Value> = self
            .seed_people
            .iter()
            .map(|(id, label)| json!({ "id": id, "label": label }))
            .collect();
        let tours_page = self.tours("terrain.tours.list", &json!({ "limit": 200 }), rev, None)?;
        let tours: Vec<Value> = tours_page["items"]
            .as_array()
            .map(|arr| {
                arr.iter()
                    .map(|t| json!({ "id": t["id"], "label": t["name"] }))
                    .collect()
            })
            .unwrap_or_default();
        Ok(json!({
            "sites": sites,
            "technicians": technicians,
            "teams": [],
            "tours": tours,
            "revision": rev
        }))
    }

    fn field_open(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let id = opt_text(a, "id", 32)?;
        let (doc, source_req, stored_rev, conflicts, source_blocked, msg) = if !id.is_empty() {
            let stored = self.materiel.plans.get(id).ok_or(NOT_FOUND)?.clone();
            let (obs_doc, _st, obs_msg, verified) = self.observe(&stored.doc, rev);
            let req = verified.then(|| SourceReq {
                ticket_key: if obs_doc.plan.owner.kind == "ticket" {
                    obs_doc.plan.owner.key.clone()
                } else {
                    String::new()
                },
                occurrence_key: if obs_doc.plan.owner.kind == "intervention" {
                    obs_doc.plan.owner.key.clone()
                } else {
                    String::new()
                },
                from: String::new(),
                to: String::new(),
            });
            let blocked = !verified && obs_doc.plan.owner.kind == "intervention";
            (
                obs_doc,
                req,
                stored.revision,
                stored.conflicts.len(),
                blocked,
                obs_msg,
            )
        } else {
            if a.get("revision").and_then(Value::as_u64) != Some(rev) {
                return Err(STALE_REV);
            }
            let req = SourceReq {
                ticket_key: opt_text(a, "ticketKey", 300)?.to_owned(),
                occurrence_key: opt_text(a, "occurrenceKey", 300)?.to_owned(),
                from: opt_text(a, "from", 10)?.to_owned(),
                to: opt_text(a, "to", 10)?.to_owned(),
            };
            let mut fresh = self.resolve_source(&req, rev)?;
            let (s_rev, conf) = if let Some(stored) = self.materiel.plans.get(&fresh.plan.id) {
                fresh.plan.lines = stored.doc.plan.lines.clone();
                fresh.plan.no_materials_required = stored.doc.plan.no_materials_required;
                fresh.plan.preparation_note = stored.doc.plan.preparation_note.clone();
                fresh.resolved_conflict_keys = stored.doc.resolved_conflict_keys.clone();
                (stored.revision, stored.conflicts.len())
            } else {
                (0, 0)
            };
            (
                fresh,
                Some(req),
                s_rev,
                conf,
                false,
                "Le contexte affiché sera conservé à l’enregistrement. Aucune modification du ticket GLPI ni du stock.",
            )
        };
        self.materiel
            .drafts
            .retain(|_, d| d.created.elapsed() < DRAFT_TTL);
        if self.materiel.drafts.len() >= 32 {
            return Err(
                "Trop de préparations sont ouvertes. Fermez un éditeur avant de continuer.",
            );
        }
        let token = team::guid()?;
        let snapshot_only = source_req.is_none();
        let read_only = source_blocked || conflicts > 0 || doc.plan.state != "planned";
        self.materiel.drafts.insert(
            token.clone(),
            Draft {
                doc: doc.clone(),
                source_req,
                source_rev: rev,
                expected_rev: stored_rev,
                created: Instant::now(),
            },
        );
        let cat_rev = self.materiel.catalogue_rev;
        let cat = self.catalogue_ref().clone();
        Ok(json!({
            "token": token,
            "document": doc,
            "expectedRevision": stored_rev,
            "sourceRevision": rev,
            "catalogue": cat,
            "catalogueRevision": cat_rev,
            "pending": false,
            "conflicts": conflicts,
            "readOnly": read_only,
            "snapshotOnly": snapshot_only,
            "message": msg
        }))
    }

    fn field_save(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let token = opt_text(a, "token", 64)?;
        let draft = self
            .materiel
            .drafts
            .get(token)
            .filter(|d| d.created.elapsed() < DRAFT_TTL)
            .ok_or(DRAFT_EXPIRED)?;
        if draft.source_rev != rev {
            return Err(STALE_REV);
        }
        if draft.doc.plan.owner.kind == "intervention" && draft.source_req.is_none() {
            return Err(
                "La visite n’est plus vérifiable dans le planning. Sa préparation reste conservée sans pouvoir être modifiée.",
            );
        }
        if draft.doc.plan.state != "planned" {
            return Err(
                "Rouvrez d’abord l’intervention dans le planning avant de modifier son matériel.",
            );
        }
        if let Some(req) = &draft.source_req {
            let current = self.resolve_source(req, rev)?;
            if current.plan.id != draft.doc.plan.id
                || current.source_stamp != draft.doc.source_stamp
            {
                return Err(
                    "L’intervention ou ses participants ont changé. Rouvrez la visite avant d’enregistrer ; saisie conservée.",
                );
            }
        }
        let edit: Plan =
            serde_json::from_value(a.get("plan").cloned().ok_or(BAD)?).map_err(|_| BAD_PLAN)?;
        edit.validate()?;
        if edit.id != draft.doc.plan.id || edit.owner != draft.doc.plan.owner {
            return Err("La saisie ne correspond pas à la préparation ouverte.");
        }
        let current_rev = self.materiel.plans.get(&edit.id).map_or(0, |s| s.revision);
        if current_rev != draft.expected_rev {
            return Err(
                "Cette préparation a changé depuis son ouverture. Rouvrez-la avant d’enregistrer.",
            );
        }
        let mut next_doc = draft.doc.clone();
        next_doc.plan.lines = edit.lines;
        next_doc.plan.no_materials_required = edit.no_materials_required;
        next_doc.plan.preparation_note = edit.preparation_note;
        let next_rev = current_rev + 1;
        let id = next_doc.plan.id.clone();
        let conflicts = self
            .materiel
            .plans
            .get(&id)
            .map(|s| s.conflicts.clone())
            .unwrap_or_default();
        self.materiel.plans.insert(
            id.clone(),
            StoredPlan {
                doc: next_doc,
                revision: next_rev,
                updated_at: now_utc(),
                conflicts,
            },
        );
        self.materiel.drafts.remove(token);
        Ok(json!({ "saved": true, "id": id, "revision": next_rev, "pending": false }))
    }

    fn field_get(&self, a: &Value, rev: u64) -> Local<Value> {
        let scope = opt_text(a, "scope", 20)?;
        let scope = if scope.is_empty() { "all" } else { scope };
        if !matches!(scope, "all" | "mine") {
            return Err("Périmètre inconnu.");
        }
        let search = opt_text(a, "search", 300)?.to_lowercase();
        let site = opt_text(a, "siteId", 80)?;
        let tour = opt_text(a, "tourId", 100)?;
        let readiness_filter = opt_text(a, "readiness", 30)?;
        let include_closed = opt_bool(a, "includeClosed", false)?;
        let include_unscheduled = opt_bool(a, "includeUnscheduled", true)?;
        let select_all = opt_bool(a, "selectAll", false)?;
        let from = opt_text(a, "from", 10)?;
        let to = opt_text(a, "to", 10)?;
        let offset = opt_usize(a, "offset", 0, 0, 1_000_000)?;
        let limit = opt_usize(a, "limit", 50, 1, 200)?;

        let person = if scope == "mine" {
            self.people.identity.as_str()
        } else {
            opt_text(a, "technicianKey", 400)?
        };
        let identity_required = scope == "mine" && person.is_empty();

        let mut rows = Vec::new();
        for stored in self.materiel.plans.values() {
            let (doc, src_status, src_msg, verified) = self.observe(&stored.doc, rev);
            let p = &doc.plan;
            if identity_required {
                continue;
            }
            if !person.is_empty() && !p.participant_keys.iter().any(|k| k == person) {
                continue;
            }
            if !site.is_empty() && p.site_id != site {
                continue;
            }
            if !tour.is_empty() && !p.tour_ids.iter().any(|t| t == tour) {
                continue;
            }
            if !include_closed && p.state != "planned" {
                continue;
            }
            if !readiness_filter.is_empty() && p.readiness() != readiness_filter {
                continue;
            }
            if !from.is_empty() && !to.is_empty() {
                if let Some(start) = &p.planned_start {
                    let day = start.get(..10).unwrap_or("");
                    if day < from || day >= to {
                        continue;
                    }
                } else if !include_unscheduled {
                    continue;
                }
            }
            if !search.is_empty() {
                let hay = format!(
                    "{} {} {} {}",
                    p.title,
                    p.site_name,
                    doc.tickets
                        .iter()
                        .map(|t| t.id.as_str())
                        .collect::<Vec<_>>()
                        .join(" "),
                    p.lines
                        .iter()
                        .map(|l| format!("{} {}", l.label, l.code))
                        .collect::<Vec<_>>()
                        .join(" ")
                )
                .to_lowercase();
                if !hay.contains(&search) {
                    continue;
                }
            }
            let excluded = !stored.conflicts.is_empty() || !verified;
            rows.push((stored, doc, src_status, src_msg, excluded));
        }
        rows.sort_by(|a, b| {
            a.1.plan
                .planned_start
                .cmp(&b.1.plan.planned_start)
                .then_with(|| a.0.doc.plan.id.cmp(&b.0.doc.plan.id))
        });

        if select_all && rows.len() > 200 {
            return Err(
                "Plus de 200 préparations correspondent. Affinez les filtres avant de sélectionner toutes les fiches.",
            );
        }
        let mut warnings = Vec::new();
        if rows.iter().any(|r| !r.0.conflicts.is_empty()) {
            warnings.push("Les préparations en conflit sont exclues des totaux. Comparez leurs versions pour les réintégrer.".into());
        }
        if rows.iter().any(|r| r.4 && r.0.conflicts.is_empty()) {
            warnings.push("Les fiches dont la source a disparu ou reste non vérifiée sont conservées mais exclues des besoins de départ vérifiés.".into());
        }
        let counted: Vec<&Plan> = rows.iter().filter(|r| !r.4).map(|r| &r.1.plan).collect();
        let summary = summarize(&counted, warnings);
        let selections = select_all.then(|| {
            rows.iter()
                .filter(|r| r.0.conflicts.is_empty())
                .map(|r| json!({ "id": r.0.doc.plan.id, "expectedRevision": r.0.revision }))
                .collect::<Vec<_>>()
        });
        let total = rows.len();
        let page_rows: Vec<Value> = rows
            .into_iter()
            .skip(offset)
            .take(limit)
            .map(|(stored, doc, src_status, src_msg, excluded)| {
                let p = &doc.plan;
                json!({
                    "id": p.id,
                    "revision": stored.revision,
                    "pending": false,
                    "conflicts": stored.conflicts.len(),
                    "updatedAt": stored.updated_at,
                    "title": p.title,
                    "owner": p.owner,
                    "siteName": p.site_name,
                    "plannedStart": p.planned_start,
                    "plannedEnd": p.planned_end,
                    "participantKeys": p.participant_keys,
                    "participantLabels": doc.participant_labels,
                    "tourIds": p.tour_ids,
                    "observedAtUtc": doc.observed_at_utc,
                    "sourceStatus": src_status,
                    "sourceMessage": src_msg,
                    "sourceStamp": doc.source_stamp,
                    "readiness": p.readiness(),
                    "lines": p.lines.len(),
                    "excludedFromTotals": excluded
                })
            })
            .collect();
        let conflict_count = self
            .materiel
            .plans
            .values()
            .filter(|s| !s.conflicts.is_empty())
            .count();
        Ok(json!({
            "revision": rev,
            "total": total,
            "outsideSearch": 0,
            "offset": offset,
            "limit": limit,
            "summary": summary,
            "identityRequired": identity_required,
            "selections": selections,
            "rows": page_rows,
            "coverage": "Besoins des préparations enregistrées, rapprochés du planning et du relevé de simulation.",
            "sync": {
                "enabled": false,
                "simulated": true,
                "mode": "local",
                "state": "local",
                "lastSuccess": null,
                "pending": 0,
                "conflicts": conflict_count,
                "label": "Préparations enregistrées dans la simulation"
            }
        }))
    }

    fn field_kits(&mut self, a: &Value) -> Local<Value> {
        let token = opt_text(a, "token", 64)?;
        let draft_plan_id = self
            .materiel
            .drafts
            .get(token)
            .filter(|d| d.created.elapsed() < DRAFT_TTL)
            .map(|d| d.doc.plan.id.clone())
            .ok_or("Rouvrez la préparation pour obtenir des suggestions.")?;
        let cat_rev = self.materiel.catalogue_rev;
        let cat = self.catalogue_ref().clone();
        let mut grouped: BTreeMap<String, (usize, &Plan)> = BTreeMap::new();
        for stored in self.materiel.plans.values() {
            if !stored.conflicts.is_empty()
                || stored.doc.plan.id == draft_plan_id
                || stored.doc.plan.lines.is_empty()
            {
                continue;
            }
            let p = &stored.doc.plan;
            if !p.lines.iter().all(|l| {
                cat.active_ref(&l.reference_id)
                    .is_some_and(|(r, _)| r.unit == l.unit)
            }) {
                continue;
            }
            let mut sig: Vec<String> = p
                .lines
                .iter()
                .map(|l| format!("{}:{}", l.reference_id, l.quantity))
                .collect();
            sig.sort();
            let key = sig.join("|");
            grouped
                .entry(key)
                .and_modify(|e| e.0 += 1)
                .or_insert((1, p));
        }
        let mut ordered: Vec<(usize, &Plan)> = grouped.into_values().collect();
        ordered.sort_by_key(|a| std::cmp::Reverse(a.0));
        let suggestions: Vec<Value> = ordered
            .into_iter()
            .take(6)
            .map(|(count, p)| {
                let lines: Vec<Value> = p
                    .lines
                    .iter()
                    .filter_map(|l| {
                        let (r, c) = cat.active_ref(&l.reference_id)?;
                        Some(json!({
                            "referenceId": r.id,
                            "code": r.code,
                            "label": r.label,
                            "unit": r.unit,
                            "quantity": l.quantity,
                            "reusable": l.reusable,
                            "category": c.name,
                            "note": r.note
                        }))
                    })
                    .collect();
                json!({
                    "id": p.id,
                    "label": p.title,
                    "reason": format!("Matériel déjà prévu ensemble dans {count} préparation(s) récente(s). Vérifiez quantités et compatibilité avant l’ajout."),
                    "lines": lines
                })
            })
            .collect();
        Ok(json!({
            "suggestions": suggestions,
            "catalogueRevision": cat_rev,
            "message": "Suggestions locales issues des préparations, sans IA distante, sans ajout automatique ni garantie de compatibilité."
        }))
    }

    fn field_report(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let tour_id = opt_text(a, "tourId", 100)?;
        if !tour_id.is_empty() {
            return Err("Impression de tournée complète non disponible dans ce module isolé.");
        }
        let archive = opt_bool(a, "archive", false)?;
        let title = opt_text(a, "title", 300)?;
        let title = if title.is_empty() {
            "Fiches de préparation terrain"
        } else {
            title
        };
        let selections = a
            .get("selections")
            .and_then(Value::as_array)
            .filter(|arr| (1..=200).contains(&arr.len()))
            .ok_or("Sélectionnez de 1 à 200 préparations à imprimer.")?;
        let mut seen = BTreeSet::new();
        let mut docs = Vec::new();
        let mut excluded = BTreeSet::new();
        for entry in selections {
            let id = opt_text(entry, "id", 32)?;
            if id.is_empty() || !seen.insert(id.to_owned()) {
                return Err("Une fiche est sélectionnée plusieurs fois.");
            }
            let expected = req_rev(entry, "expectedRevision")?;
            let stored = self.materiel.plans.get(id).ok_or(NOT_FOUND)?.clone();
            if stored.revision != expected || !stored.conflicts.is_empty() {
                return Err(
                    "Une fiche a changé ou possède des versions en conflit. Actualisez la sélection avant d’imprimer.",
                );
            }
            let (mut doc, _st, msg, verified) = self.observe(&stored.doc, rev);
            if !verified {
                if !archive {
                    return Err(
                        "Une source n’est plus vérifiable. Choisissez explicitement l’impression d’archives datées, ou actualisez les données avant le départ.",
                    );
                }
                excluded.insert(doc.plan.id.clone());
                doc.plan.preparation_note = format!(
                    "ARCHIVE NON VÉRIFIÉE : {msg}\n{}",
                    doc.plan.preparation_note
                );
            }
            docs.push(doc);
        }
        let mut body = String::new();
        let _ = writeln!(
            body,
            "{title} · {} fiche(s) (simulation locale)",
            docs.len()
        );
        if !excluded.is_empty() {
            let _ = writeln!(
                body,
                "ARCHIVES : {} fiche(s) non vérifiée(s) exclue(s) des totaux de départ.",
                excluded.len()
            );
        }
        for d in &docs {
            let p = &d.plan;
            let _ = writeln!(
                body,
                "\n# {} · {} [{}]",
                p.title,
                p.site_name,
                p.readiness()
            );
            for l in &p.lines {
                let _ = writeln!(
                    body,
                    "  - {} ({}) : {}/{} {}",
                    l.label, l.code, l.prepared_quantity, l.quantity, l.unit
                );
            }
            if !p.preparation_note.is_empty() {
                let _ = writeln!(body, "  Note : {}", p.preparation_note);
            }
        }
        let html = String::from_utf8(printable(title, &body)?).map_err(|_| BAD)?;
        let doc_refs: Vec<&PlanDoc> = docs.iter().collect();
        let fields = briefing_fields(&doc_refs);
        let mut ids: Vec<&str> = docs.iter().map(|d| d.plan.id.as_str()).collect();
        ids.sort_unstable();
        let marker_key = crate::document::hash(ids.join(","));
        let (changes, previous) = if let Some(prev) = self.materiel.briefings.get(&marker_key) {
            let mut diff = Vec::new();
            for k in prev
                .fields
                .keys()
                .chain(fields.keys())
                .collect::<BTreeSet<_>>()
            {
                match (prev.fields.get(k), fields.get(k)) {
                    (Some(_), None) => diff.push(format!("Retrait ou recomposition · {k}")),
                    (None, Some(_)) => diff.push(format!("Ajout · {k}")),
                    (Some(a), Some(b)) if a != b => diff.push(format!("Modification · {k}")),
                    _ => {}
                }
            }
            (Some(diff), Some(prev.created_at.clone()))
        } else {
            (None, None)
        };
        let token = team::guid()?;
        self.materiel.print_markers.clear();
        self.materiel.print_markers.insert(
            token.clone(),
            PrintMarker {
                key: marker_key,
                fields,
            },
        );
        Ok(json!({
            "html": html,
            "token": token,
            "changes": changes,
            "previous": previous,
            "source": self.opened.format("%Y-%m-%dT%H:%M:%S").to_string(),
            "lastSync": null
        }))
    }

    fn field_printed(&mut self, a: &Value) -> Local<Value> {
        let token = opt_text(a, "token", 32)?;
        let marker = self
            .materiel
            .print_markers
            .get(token)
            .ok_or(BAD_PRINT_TOKEN)?
            .clone();
        self.materiel.briefings.insert(
            marker.key,
            BriefingSaved {
                created_at: now_utc(),
                fields: marker.fields,
            },
        );
        Ok(json!({ "saved": true }))
    }

    fn field_versions(&self, a: &Value) -> Local<Value> {
        let id = opt_text(a, "id", 32)?;
        let offset = opt_usize(a, "offset", 0, 0, 1_000_000)?;
        if id == CATALOGUE_ID {
            return Ok(json!({
                "items": [],
                "current": { "id": CATALOGUE_ID, "revision": self.materiel.catalogue_rev, "payload": self.materiel.catalogue },
                "expectedRevision": self.materiel.catalogue_rev,
                "offset": offset,
                "total": 0,
                "message": "Les deux versions sont conservées. Aucun choix automatique ne remplace une préparation en conflit."
            }));
        }
        let stored = self
            .materiel
            .plans
            .get(id)
            .ok_or("Document de préparation introuvable.")?;
        let total = stored.conflicts.len();
        let items: Vec<Value> = stored
            .conflicts
            .iter()
            .skip(offset)
            .take(5)
            .map(|c| {
                json!({
                    "id": c.id,
                    "recordedAt": c.recorded_at,
                    "current": { "author": "Opérateur de simulation", "updatedAt": stored.updated_at, "payload": stored.doc },
                    "incoming": { "author": c.author, "updatedAt": c.updated_at, "payload": c.incoming }
                })
            })
            .collect();
        Ok(json!({
            "items": items,
            "current": { "id": id, "revision": stored.revision, "author": "Opérateur de simulation", "updatedAt": stored.updated_at, "payload": stored.doc },
            "expectedRevision": stored.revision,
            "offset": offset,
            "total": total,
            "message": "Les deux versions sont conservées. Aucun choix automatique ne remplace une préparation en conflit."
        }))
    }

    fn field_conflict_resolve(&mut self, a: &Value) -> Local<Value> {
        if !opt_bool(a, "confirmed", false)? {
            return Err("Confirmez le choix après avoir comparé les deux versions.");
        }
        let id = opt_text(a, "id", 32)?;
        let expected = req_rev(a, "expectedRevision")?;
        let conflict_id = opt_text(a, "conflictId", 64)?;
        let choice = opt_text(a, "choice", 20)?;
        if !matches!(choice, "current" | "incoming") {
            return Err("Choix de résolution inconnu.");
        }
        let stored = self.materiel.plans.get_mut(id).ok_or(NOT_FOUND)?;
        if stored.revision != expected {
            return Err("La préparation a changé. Rouvrez la comparaison des versions.");
        }
        let pos = stored
            .conflicts
            .iter()
            .position(|c| c.id == conflict_id)
            .ok_or("Conflit introuvable ou déjà résolu.")?;
        // A rejected version must remain available for the other choice.
        if choice == "incoming" {
            let plan = &stored.conflicts[pos].incoming.plan;
            plan.validate()?;
            if plan.id != stored.doc.plan.id || plan.owner != stored.doc.plan.owner {
                return Err(BAD_PLAN);
            }
        }
        let resolved = stored.conflicts.remove(pos);
        let mut keys = stored.doc.resolved_conflict_keys.clone();
        if choice == "incoming" {
            stored.doc = resolved.incoming;
        }
        keys.extend(std::mem::take(&mut stored.doc.resolved_conflict_keys));
        keys.push(resolved.id);
        keys.sort();
        keys.dedup();
        stored.doc.resolved_conflict_keys = keys;
        stored.revision += 1;
        stored.updated_at = now_utc();
        Ok(json!({
            "saved": true,
            "id": id,
            "revision": stored.revision,
            "conflicts": stored.conflicts.len(),
            "pending": false
        }))
    }
}

#[cfg(test)]
mod tests {
    use super::super::time;
    use super::*;

    fn demo() -> Demo {
        Demo::at(Value::Null, time("01/03/2024 08:00").unwrap()).unwrap()
    }

    #[test]
    fn open_save_get_kits_report_and_printed_flow() {
        let mut d = demo();
        let t0 = d.key(0);
        // Stale revision rejected on open.
        assert_eq!(
            d.materiel("field.open", &json!({ "ticketKey": t0, "revision": 6 }), 7)
                .unwrap_err(),
            STALE_REV
        );
        let opened = d
            .materiel("field.open", &json!({ "ticketKey": t0, "revision": 7 }), 7)
            .unwrap();
        let token = opened["token"].as_str().unwrap().to_owned();
        let mut plan = opened["document"]["plan"].clone();
        plan["lines"] = json!([{
            "id": "line-1",
            "referenceId": "rj45-3m",
            "code": "DEMO-RJ45",
            "label": "Cordon réseau RJ45 3 m (fictif)",
            "category": "Câblage (démonstration)",
            "unit": "piece",
            "quantity": 2.0,
            "preparedQuantity": 1.0,
            "reusable": false,
            "note": "Test"
        }]);
        // Save rejects stale revision and succeeds on matching revision.
        assert_eq!(
            d.materiel("field.save", &json!({ "token": token, "plan": plan }), 8)
                .unwrap_err(),
            STALE_REV
        );
        let saved = d
            .materiel("field.save", &json!({ "token": token, "plan": plan }), 7)
            .unwrap();
        assert_eq!(saved["saved"], true);
        assert_eq!(saved["revision"], 1);
        let plan_id = saved["id"].as_str().unwrap().to_owned();
        // Token is single-use.
        assert!(
            d.materiel("field.save", &json!({ "token": token, "plan": plan }), 7)
                .is_err()
        );

        let list = d
            .materiel("field.get", &json!({ "scope": "all" }), 7)
            .unwrap();
        assert_eq!(list["total"], 1);
        assert_eq!(list["summary"]["partlyPreparedCount"], 1);
        assert_eq!(list["rows"][0]["readiness"], "partial");

        // Kits suggested when opening a second ticket.
        let t1 = d.key(1);
        let open2 = d
            .materiel("field.open", &json!({ "ticketKey": t1, "revision": 7 }), 7)
            .unwrap();
        let kits = d
            .materiel("field.kits", &json!({ "token": open2["token"] }), 7)
            .unwrap();
        assert_eq!(kits["suggestions"].as_array().unwrap().len(), 1);
        d.materiel("field.close", &json!({ "token": open2["token"] }), 7)
            .unwrap();

        // Report + printed + change tracking on second report.
        let rep = d
            .materiel(
                "field.report",
                &json!({ "selections": [{ "id": plan_id, "expectedRevision": 1 }] }),
                7,
            )
            .unwrap();
        assert!(
            rep["html"]
                .as_str()
                .unwrap()
                .contains("Content-Security-Policy")
        );
        let ptok = rep["token"].as_str().unwrap();
        assert_eq!(
            d.materiel("field.printed", &json!({ "token": "wrong" }), 7)
                .unwrap_err(),
            BAD_PRINT_TOKEN
        );
        assert_eq!(
            d.materiel("field.printed", &json!({ "token": ptok }), 7)
                .unwrap()["saved"],
            true
        );
    }

    #[test]
    fn catalogue_archive_rule_and_conflict_resolution() {
        let mut d = demo();
        let cat = d.materiel("field.catalogue.get", &json!({}), 7).unwrap();
        let mut bad = cat["catalogue"].clone();
        bad["references"].as_array_mut().unwrap().pop();
        assert_eq!(
            d.materiel(
                "field.catalogue.save",
                &json!({ "catalogue": bad, "expectedRevision": 0 }),
                7
            )
            .unwrap_err(),
            ARCHIVE_ONLY
        );
        let mut archived = cat["catalogue"].clone();
        archived["references"][0]["archived"] = json!(true);
        let saved = d
            .materiel(
                "field.catalogue.save",
                &json!({ "catalogue": archived, "expectedRevision": 0 }),
                7,
            )
            .unwrap();
        assert_eq!(saved["revision"], 1);

        // Inject a conflict and verify versions + explicit resolution.
        let t0 = d.key(0);
        let opened = d
            .materiel("field.open", &json!({ "ticketKey": t0, "revision": 7 }), 7)
            .unwrap();
        let plan = opened["document"]["plan"].clone();
        let s = d
            .materiel(
                "field.save",
                &json!({ "token": opened["token"], "plan": plan }),
                7,
            )
            .unwrap();
        let pid = s["id"].as_str().unwrap().to_owned();
        let mut incoming = d.materiel.plans.get(&pid).unwrap().doc.clone();
        incoming.plan.no_materials_required = true;
        d.materiel
            .plans
            .get_mut(&pid)
            .unwrap()
            .conflicts
            .push(ConflictVersion {
                id: "conf-1".into(),
                recorded_at: now_utc(),
                author: "Collègue fictif".into(),
                updated_at: now_utc(),
                incoming,
            });
        let vers = d
            .materiel("field.versions", &json!({ "id": pid }), 7)
            .unwrap();
        assert_eq!(vers["total"], 1);
        assert!(
            d.materiel(
                "field.conflict.resolve",
                &json!({ "id": pid, "conflictId": "conf-1", "choice": "incoming", "expectedRevision": 1, "confirmed": false }),
                7
            )
            .is_err()
        );
        d.materiel.plans.get_mut(&pid).unwrap().conflicts[0]
            .incoming
            .plan
            .id = "another".into();
        assert!(d.materiel("field.conflict.resolve",&json!({"id":pid,"conflictId":"conf-1","choice":"incoming","expectedRevision":1,"confirmed":true}),7).is_err());
        assert_eq!(d.materiel.plans[&pid].conflicts.len(), 1);
        assert_eq!(d.materiel.plans[&pid].revision, 1);
        d.materiel.plans.get_mut(&pid).unwrap().conflicts[0]
            .incoming
            .plan
            .id = pid.clone();
        let res = d
            .materiel(
                "field.conflict.resolve",
                &json!({ "id": pid, "conflictId": "conf-1", "choice": "incoming", "expectedRevision": 1, "confirmed": true }),
                7
            )
            .unwrap();
        assert_eq!(res["conflicts"], 0);
        assert_eq!(res["revision"], 2);
        assert!(
            d.materiel
                .plans
                .get(&pid)
                .unwrap()
                .doc
                .plan
                .no_materials_required
        );
    }

    #[test]
    fn occurrence_link_and_validation_errors() {
        let mut d = demo();
        let cal = d
            .diary(
                "calendar.get",
                &json!({ "from": "2024-03-01", "to": "2024-03-10", "scope": "all" }),
                7,
                None,
                d.opened,
            )
            .unwrap();
        let occ_key = cal["occurrences"]
            .as_array()
            .unwrap()
            .iter()
            .find(|o| o["kind"] == "intervention" && o["state"] == "planned")
            .unwrap()["key"]
            .as_str()
            .unwrap()
            .to_owned();
        let opened = d
            .materiel(
                "field.open",
                &json!({ "occurrenceKey": occ_key, "revision": 7, "from": "2024-03-01", "to": "2024-03-10" }),
                7,
            )
            .unwrap();
        assert_eq!(opened["document"]["plan"]["owner"]["kind"], "intervention");
        let opts = d.materiel("field.options", &json!({}), 7).unwrap();
        assert!(!opts["sites"].as_array().unwrap().is_empty());
        assert!(!opts["technicians"].as_array().unwrap().is_empty());
        assert!(
            d.materiel("field.open", &json!({ "revision": 7 }), 7)
                .is_err()
        );
    }
}
