use super::*;
use crate::workspace::{sealed, unseal};

const INVALID_MARKER: &str = "Repère du briefing illisible.";
const LARGE: &str = "Repère de briefing trop volumineux.";
const MAX: usize = 4 * 1024 * 1024;
#[derive(Clone)]
pub(super) struct Marker {
    pub(super) token: String,
    role: Role,
    epoch: i64,
    directory: PathBuf,
    key: String,
    fields: Value,
    source: Value,
}

fn folder(desk: &Desk<'_>) -> PathBuf {
    desk.base
        .join("field-briefings")
        .join(crate::hash(desk.site))
}
fn digest(value: &Value) -> Local<String> {
    Ok(crate::hash(team::wire(value, false)?).to_ascii_uppercase())
}
fn timing(plan: &Value) -> Local<String> {
    // System.Text.Json emits the '+' in a typed DateTimeOffset literally.
    // Only the two typed date fields have this exception, not names or keys.
    let mut raw = String::from_utf8(team::wire(
        &json!({"state":plan["state"],"plannedStart":plan["plannedStart"],
        "plannedEnd":plan["plannedEnd"],"participantKeys":plan["participantKeys"]}),
        false,
    )?)
    .map_err(|_| INVALID)?;
    for key in ["plannedStart", "plannedEnd"] {
        if plan[key].is_null() {
            continue;
        }
        let value = s(plan, key);
        DateTime::parse_from_rfc3339(value).map_err(|_| INVALID)?;
        let coded = String::from_utf8(team::wire(&value, false)?).map_err(|_| INVALID)?;
        raw = raw.replacen(
            &format!("\"{key}\":{coded}"),
            &format!("\"{key}\":\"{value}\""),
            1,
        );
    }
    Ok(crate::hash(raw).to_ascii_uppercase())
}
fn subset(v: &Value, keys: &[&str]) -> Value {
    let mut fields = json!({});
    for &k in keys {
        fields[k] = v[k].clone();
    }
    fields
}
fn fields(desk: &Desk<'_>, docs: &[Value]) -> Local<Value> {
    let mut result = json!({});
    let mut budget = MAX;
    let raw = desk.catalogue;
    let catalogue = raw.get("catalogue").unwrap_or(raw);
    if catalogue.is_null() {
        result["Catalogue non vérifiable"] = json!(digest(&json!("unavailable"))?);
    }
    if raw["conflicts"].as_u64().unwrap_or_default() > 0 {
        result["Catalogue en conflit"] = json!(digest(&raw["revision"])?);
    }
    let references = list(catalogue, "references")
        .iter()
        .map(|r| (s(r, "id"), r))
        .collect::<BTreeMap<_, _>>();
    let categories = list(catalogue, "categories")
        .iter()
        .map(|c| (s(c, "id"), c))
        .collect::<BTreeMap<_, _>>();
    for doc in docs {
        let plan = &doc["plan"];
        let mut target = format!(" · fiche {}", s(plan, "id").get(..8).ok_or(INVALID)?);
        let tickets = list(doc, "tickets");
        if !tickets.is_empty() {
            target.push_str(" · nº ");
            target.push_str(
                &tickets
                    .iter()
                    .map(|t| s(t, "id"))
                    .collect::<Vec<_>>()
                    .join(", "),
            );
        }
        let mut add = |name: &str, hash: String| -> Local<()> {
            budget = budget
                .checked_sub(name.len() + target.len() + hash.len())
                .ok_or(LARGE)?;
            result[format!("{name}{target}")] = json!(hash);
            Ok(())
        };
        add(
            "Consignes de préparation",
            digest(&subset(plan, &["preparationNote", "contact"]))?,
        )?;
        add(
            "Site de la fiche",
            digest(&subset(plan, &["siteId", "siteName", "address"]))?,
        )?;
        add(
            if plan["state"] == "cancelled" {
                "Annulation"
            } else {
                "Horaire et état"
            },
            timing(plan)?,
        )?;
        let lines = list(plan, "lines")
            .iter()
            .map(|l| {
                subset(
                    l,
                    &[
                        "id",
                        "referenceId",
                        "code",
                        "label",
                        "category",
                        "unit",
                        "quantity",
                        "reusable",
                        "preparedQuantity",
                        "preparedBy",
                        "note",
                    ],
                )
            })
            .collect::<Vec<_>>();
        add(
            "Besoins matériels",
            digest(&json!({"noMaterialsRequired":plan["noMaterialsRequired"],"lines":lines}))?,
        )?;
        add(
            "Tickets de la visite",
            digest(&Value::Array(
                tickets
                    .iter()
                    .map(|t| {
                        subset(
                            t,
                            &["id", "title", "description", "status", "type", "requester"],
                        )
                    })
                    .collect(),
            ))?,
        )?;
        let mut seen = BTreeSet::new();
        for line in list(plan, "lines") {
            let id = s(line, "referenceId");
            if id.is_empty() || !seen.insert(id) {
                continue;
            }
            let item = references.get(id);
            let category = item.and_then(|r| categories.get(s(r, "categoryId")));
            let item = item.map(|r| {
                subset(
                    r,
                    &[
                        "id",
                        "categoryId",
                        "code",
                        "label",
                        "unit",
                        "note",
                        "archived",
                    ],
                )
            });
            let category = category.map(|c| subset(c, &["id", "name", "archived"]));
            add(
                &format!("Référence matériel {id}"),
                digest(&json!({"item":item,"category":category}))?,
            )?;
        }
    }
    Ok(result)
}
impl Marker {
    pub(super) fn new(desk: &Desk<'_>, docs: &[Value]) -> Local<Self> {
        let mut ids = docs.iter().map(|d| s(&d["plan"], "id")).collect::<Vec<_>>();
        ids.sort_unstable();
        let key = digest(&json!({"database":crate::hash(desk.site),"sheets":ids}))?;
        Ok(Self {
            token: team::guid()?,
            role: desk.role,
            epoch: desk.epoch,
            directory: folder(desk),
            key,
            fields: fields(desk, docs)?,
            source: desk.source.clone(),
        })
    }
    pub(super) fn belongs(&self, desk: &Desk<'_>) -> bool {
        self.epoch == desk.epoch && self.role == desk.role && self.directory == folder(desk)
    }
    fn path(&self) -> PathBuf {
        self.directory.join(format!("{}.v1", self.key))
    }
    fn previous(&self) -> Local<Option<Value>> {
        let path = self.path();
        // Validate existing ancestors before any read. Missing directories
        // represent first use, not a reason to create a file on preview.
        let parent = self.directory.parent().ok_or(INVALID_MARKER)?;
        let base = parent.parent().ok_or(INVALID_MARKER)?;
        team::directory(base)?;
        for dir in [parent, self.directory.as_path()] {
            match dir.symlink_metadata() {
                Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(None),
                Err(_) => return Err(INVALID_MARKER),
                Ok(_) => team::directory(dir)?,
            }
        }
        match path.symlink_metadata() {
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(None),
            Err(_) => return Err(INVALID_MARKER),
            Ok(m) if m.len() > MAX as u64 + 65536 => return Err(LARGE),
            Ok(_) => {}
        }
        team::directory(&self.directory)?;
        let payload: Value =
            unseal(&team::read(&path, MAX + 65536)?).map_err(|_| INVALID_MARKER)?;
        let baseline = &payload["snapshot"];
        if payload["version"] != 1
            || payload["key"] != self.key
            || baseline["HasPreparation"] != true
            || DateTime::parse_from_rfc3339(s(baseline, "Created")).is_err()
            || baseline["Fields"].as_object().is_none_or(|fields| {
                fields.values().any(|v| {
                    !v.as_str()
                        .is_some_and(|h| h.len() == 64 && h.bytes().all(|b| b.is_ascii_hexdigit()))
                })
            })
        {
            return Err(INVALID_MARKER);
        }
        Ok(Some(baseline.clone()))
    }
    pub(super) fn changes(&self) -> Local<(Value, Value)> {
        let Some(old) = self.previous()? else {
            return Ok((Value::Null, Value::Null));
        };
        let previous = old["Fields"].as_object().ok_or(INVALID_MARKER)?;
        let now = self.fields.as_object().ok_or(INVALID_MARKER)?;
        let mut changes = Vec::new();
        for (k, v) in previous {
            match now.get(k) {
                None => changes.push(format!("Retrait ou recomposition · {k}")),
                Some(value) if v != value => changes.push(format!("Modification · {k}")),
                _ => {}
            }
        }
        for k in now.keys().filter(|k| !previous.contains_key(*k)) {
            changes.push(format!("Ajout · {k}"))
        }
        Ok((json!(changes), old["Created"].clone()))
    }
    pub(super) fn save(
        &self,
        desk: &Desk<'_>,
        origin: &str,
        guard: impl Fn() -> Local<()>,
    ) -> Local<bool> {
        guard()?;
        if !self.belongs(desk) {
            return Ok(false);
        }
        let snapshot = json!({"Created":desk.now.to_rfc3339_opts(chrono::SecondsFormat::AutoSi,false),
            "Source":self.source,"Fields":self.fields,"HasPreparation":true,"Origin":origin});
        if team::wire(&snapshot, false)?.len() > MAX {
            return Ok(false);
        }
        let write = || -> Local<()> {
            team::make_local(&self.directory)?;
            let bytes = sealed(&json!({"version":1,"key":self.key,"snapshot":snapshot}))?;
            if bytes.len() > MAX + 65536 {
                return Err(LARGE);
            }
            team::write_checked(&self.path(), &bytes, true, &guard)
        };
        let saved = write();
        guard()?;
        Ok(saved.is_ok())
    }
}
