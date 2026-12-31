//! Store digests, not copies of contact details or ticket bodies. The
//! register lock covers marker reads/writes. Dialogs never run under it.
use super::*;
use crate::workspace;
use serde::{Deserialize, Serialize};
const BAD: &str = "Repère du briefing illisible.";
const MAX: usize = 4 * 1024 * 1024;
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(super) struct Snapshot {
    tag: String,
    created: String,
    source: String,
    fields: Vec<(String, String)>,
    pub(super) preparation: bool,
}
fn tag(t: &Value) -> String {
    format!(
        "tour-briefing-{}.v1",
        crate::hash(json!([t["sourceKey"], t["id"]]).to_string())
    )
}
fn fingerprint(v: &Value) -> String {
    crate::hash(v.to_string())
}
impl Snapshot {
    pub(super) fn load(root: &Path, t: &Value) -> Local<Option<Self>> {
        let name = tag(t);
        let path = root.join(&name);
        if !path.try_exists().map_err(|_| team::IO)? {
            return Ok(None);
        }
        let data = team::read(&path, MAX).map_err(|_| BAD)?;
        let snap: Self = workspace::unseal(&data).map_err(|_| BAD)?;
        if snap.tag != name
            || chrono::DateTime::parse_from_rfc3339(&snap.created).is_err()
            || chrono::DateTime::parse_from_rfc3339(&snap.source).is_err()
            || snap.fields.iter().any(|(k, v)| {
                k.is_empty() || v.len() != 64 || !v.bytes().all(|b| b.is_ascii_hexdigit())
            })
        {
            return Err(BAD);
        }
        Ok(Some(snap))
    }
    pub(super) fn persist(mut self, root: &Path, guard: impl FnOnce() -> Local<()>) -> Local<()> {
        self.created = team::stamp();
        let data = workspace::sealed(&self)?;
        if data.len() > MAX {
            return Err("Repère de briefing trop volumineux.");
        }
        team::write_checked(&root.join(self.tag), &data, true, guard)
    }
    pub(super) fn build(
        ctx: &Context<'_>,
        t: &Value,
        src: Option<&Source>,
        matching: &[schedule::Recon],
        saved: Option<&Value>,
    ) -> Local<Self> {
        let mut fields = Vec::new();
        let mut seen = BTreeSet::new();
        let mut add = |key: String, value: &Value| {
            if seen.insert(key.clone()) {
                fields.push((key, fingerprint(value)))
            }
        };
        add("Consignes de la tournée".into(), &t["notes"]);
        add(
            "État et horaires".into(),
            &json!([
                t["state"],
                t["date"],
                t["startTime"],
                t["endTime"],
                t["technicianKey"]
            ]),
        );
        for item in rows(t, "stops")? {
            let mut ids = rows(item, "ticketIds")?
                .iter()
                .map(|x| x.as_str().ok_or(BAD))
                .collect::<Local<Vec<_>>>()?;
            ids.sort_unstable();
            let suffix = format!(" · tickets {}", ids.join(", "));
            add(
                format!("Lieu{suffix}"),
                &json!([item["cityId"], item["siteId"]]),
            );
            add(
                format!("Consignes{suffix}"),
                &json!([item["contact"], item["notes"]]),
            );
            add(format!("Matériel{suffix}"), &item["equipment"]);
            add(
                format!("Horaire et affectation{suffix}"),
                &json!([
                    item["date"],
                    item["earliest"],
                    item["latest"],
                    item["technicianKey"],
                    item["durationMinutes"],
                    item["travelMinutes"]
                ]),
            );
        }
        if src.is_some_and(|s| s.info["sourceKey"] == t["sourceKey"]) {
            let file = ctx.file.ok_or(source::MISSING)?;
            let (_, sites) = schedule::build_maps(ctx.effective);
            for site in rows(t, "stops")?
                .iter()
                .map(|x| s(x, "siteId"))
                .filter(|v| !v.is_empty())
            {
                add(
                    format!("Adresse et référentiel du site · {site}"),
                    sites.get(site).copied().unwrap_or(&Value::Null),
                );
            }
            for rec in matching {
                let value = if let Some(index) = rec.source_index {
                    let row = file.table.rows().get(index as usize).ok_or(BAD)?;
                    json!([row, rec.current_place_key])
                } else {
                    json!(rec.state)
                };
                add(format!("Ticket nº {}", rec.ticket_id), &value);
            }
        }
        // Local visits of a saved tour. Shared team documents are a separate
        // source and must never be inferred from the current, unsaved draft.
        if let Some(base) = saved {
            let stops = rows(base, "stops")?;
            if !(1..=200).contains(&stops.len()) {
                return Err(
                    "Une impression accepte de 1 à 200 visites ; aucune tournée n’est tronquée silencieusement.",
                );
            }
            for item in stops {
                let id = s(item, "id").get(..8).ok_or(BAD)?;
                let tickets = rows(item, "ticketIds")?
                    .iter()
                    .filter_map(Value::as_str)
                    .collect::<Vec<_>>()
                    .join(", ");
                let suffix = format!(" · fiche {id} · nº {tickets}");
                add(
                    format!("Consignes de préparation{suffix}"),
                    &json!([item["contact"], item["notes"]]),
                );
                add(
                    format!("Site de la fiche{suffix}"),
                    &json!([item["siteId"], item["cityId"]]),
                );
                add(
                    format!("Horaire et état{suffix}"),
                    &json!([
                        base["date"],
                        item["date"],
                        item["earliest"],
                        item["latest"],
                        item["durationMinutes"],
                        item["technicianKey"],
                        base["state"]
                    ]),
                );
                add(format!("Besoins matériels{suffix}"), &item["equipment"]);
                add(format!("Tickets de la visite{suffix}"), &item["ticketIds"]);
            }
        }
        Ok(Self {
            tag: tag(t),
            source: src.map_or_else(|| s(t, "sourceExtractedAt").into(), |x| x.stamp.clone()),
            created: team::stamp(),
            fields,
            preparation: saved.is_some(),
        })
    }
    pub(super) fn diff(
        &self,
        current: Self,
        known: bool,
        src: Option<&Source>,
        historical: bool,
    ) -> Value {
        let mut changes = Vec::new();
        let mut notices = Vec::new();
        let mut after: BTreeMap<_, _> = current.fields.iter().map(|(k, v)| (k, v)).collect();
        let before: BTreeSet<_> = self.fields.iter().map(|(k, _)| k).collect();
        if self.preparation && !current.preparation {
            notices.push("Fiches ou catalogue non vérifiables. Vérifier les annulations, conflits et besoins avant le départ.");
            for (k, v) in &self.fields {
                if k.contains(" · fiche ") {
                    after.entry(k).or_insert(v);
                }
            }
        } else if !self.preparation {
            notices.push("Aucune préparation enregistrée dans ce briefing. Le catalogue n’a pas été comparé.");
        }
        if !known {
            notices.push("Relevé de la tournée indisponible. Vérifier les tickets et les sites avant le départ.");
            for (k, v) in &self.fields {
                if k.starts_with("Ticket nº ") || k.starts_with("Adresse et référentiel") {
                    after.entry(k).or_insert(v);
                }
            }
        }
        for (k, v) in &self.fields {
            match after.get(k) {
                None => changes.push(format!("Retrait ou recomposition · {k}")),
                Some(w) if *w != v => changes.push(format!("Modification · {k}")),
                _ => {}
            }
        }
        for (k, _) in &current.fields {
            if !before.contains(k) {
                changes.push(format!("Ajout · {k}"));
            }
        }
        changes.extend(notices.into_iter().map(str::to_owned));
        json!({"created":self.created,"source":self.source,"origin":"Briefing exporté","changes":changes,
            "checkedAt":src.map(|s|s.stamp.as_str()),"lastSync":null,"offline":historical||src.is_none()})
    }
}
