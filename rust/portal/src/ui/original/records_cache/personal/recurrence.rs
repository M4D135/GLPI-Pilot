//! Cross-observation matching. A repeated ID contributes one incident even if
//! its title or asset changed. Never use a caller-provided link to build URLs.
use super::*;
use chrono::TimeZone;
use glpi_pilot::copies::lists::mapping::norm;
use std::cmp::Reverse;
use std::collections::HashMap;
#[cfg(test)]
mod tests;

type Stamp = DateTime<FixedOffset>;
const NO_SOURCE: &str = "Chargez un relevé ou la démonstration pour ouvrir cet espace.";
const UNVERIFIED: &str = "Source ou contexte non confirmé : aucune archive rapprochée.";
const NO_ID: &str = "Le ticket courant n’a pas d’identité unique dans ces relevés ; aucune fréquence n’est déduite.";
const DATE: &str = "%d/%m/%Y %H:%M";

struct Observation<'a> {
    headers: &'a [String],
    rows: &'a [Vec<String>],
    mapping: &'a demo::correspondance::State,
    extracted: Stamp,
    source: String,
    complete: bool,
    label: String,
}
struct Incident {
    number: u64,
    title: String,
    equipment: String,
    category: String,
    first: Stamp,
    last: Stamp,
    count: usize,
    created: Option<Stamp>,
    label: String,
}
fn number(s: &str) -> Option<u64> {
    s.chars()
        .filter(|c| !matches!(c, ' ' | '\u{a0}' | '\u{202f}'))
        .try_fold(0u64, |n, c| {
            n.checked_mul(10)?.checked_add(u64::from(c.to_digit(10)?))
        })
        .filter(|n| *n > 0)
}
fn local(v: Stamp) -> Option<Stamp> {
    let delta = crate::schedule::local_time(v.timestamp())?
        .and_utc()
        .timestamp()
        .checked_sub(v.timestamp())?;
    Some(v.with_timezone(&FixedOffset::east_opt(delta.try_into().ok()?)?))
}
#[derive(Default)]
struct Series {
    positions: HashMap<u64, usize>,
    incidents: Vec<Incident>,
    rows: usize,
    accepted: usize,
    partial: usize,
    skipped: usize,
    ambiguous: usize,
    window: Option<(Stamp, Stamp)>,
}
impl Series {
    fn add(&mut self, source: Observation<'_>, home: &str, explicit: &str) {
        let map = source.mapping;
        let cols = map.indices(source.headers);
        let same = source
            .source
            .strip_prefix(home)
            .is_some_and(|s| s.starts_with("front/"));
        let Some(&key) = cols.get("id").filter(|_| {
            same && cols.contains_key("title") && source.rows.len() <= 500_000 - self.rows
        }) else {
            self.skipped += 1;
            return;
        };
        let mut equipment = source.headers.iter().enumerate().filter(|(_, name)| {
            if explicit.is_empty() {
                matches!(
                    norm(name).as_str(),
                    "equipement" | "equipment" | "materiel" | "asset" | "ordinateur" | "computer"
                )
            } else {
                name.as_str() == explicit
            }
        });
        let asset = equipment
            .next()
            .map(|(i, _)| i)
            .filter(|_| equipment.next().is_none());
        let at = source.extracted;
        self.accepted += 1;
        self.rows += source.rows.len();
        self.partial += usize::from(!source.complete);
        self.window = Some(
            self.window
                .map_or((at, at), |(min, max)| (min.min(at), max.max(at))),
        );
        // Preserve first-row order for ties, including IDs seen in older reports.
        let mut ids = HashMap::<u64, usize>::new();
        let mut ordered = Vec::new();
        for (i, row) in source.rows.iter().enumerate() {
            let Some(id) = row.get(key).and_then(|v| number(v)) else {
                continue;
            };
            if let Some(first) = ids.get_mut(&id) {
                if *first != usize::MAX {
                    self.ambiguous += 1;
                }
                *first = usize::MAX;
            } else {
                ids.insert(id, i);
                ordered.push(id);
            }
        }
        for id in ordered {
            let Some(row) = source.rows.get(ids[&id]) else {
                continue;
            };
            if let Some(&i) = self.positions.get(&id) {
                let item = &mut self.incidents[i];
                item.first = item.first.min(at);
                item.count += 1;
                if at < item.last {
                    continue;
                }
            }
            let cell = |role, idx: Option<usize>| {
                map.normalize(
                    role,
                    idx.and_then(|i| row.get(i)).map_or("", String::as_str),
                )
            };
            let value = |role| cell(role, cols.get(role).copied());
            let created = map
                .date_at(value("created"), *at.offset())
                .and_then(|v| at.offset().from_local_datetime(&v).single())
                .and_then(local);
            let mut item = Incident {
                number: id,
                title: value("title").to_owned(),
                equipment: cell("equipment", asset).to_owned(),
                category: value("category").to_owned(),
                first: at,
                last: at,
                count: 1,
                created,
                label: source.label.clone(),
            };
            if let Some(&i) = self.positions.get(&id) {
                let prev = &self.incidents[i];
                item.first = prev.first;
                item.count = prev.count;
                item.created = item.created.or(prev.created);
                self.incidents[i] = item;
            } else {
                self.positions.insert(id, self.incidents.len());
                self.incidents.push(item);
            }
        }
    }
}
impl Series {
    fn report(self, site: &Site, target: u64) -> Value {
        let Some(&pos) = self.positions.get(&target) else {
            return json!({"summary":NO_ID,"incidents":[],"sources":self.accepted,"distinctTickets":0,"repeatedObservations":0});
        };
        let root = &self.incidents[pos];
        let first = self.window.map_or(root.first, |w| w.0);
        let last = self.window.map_or(root.last, |w| w.1);
        let title = norm(&root.title);
        let asset = norm(&root.equipment);
        let category = norm(&root.category);
        let long = title.encode_utf16().count() > 3;
        let mut related = Vec::new();
        let (mut created, mut unknown, mut repeated) = (0, 0, 0);
        for item in &self.incidents {
            let same_asset = !asset.is_empty() && asset == norm(&item.equipment);
            let name = norm(&item.category);
            let same_category = !category.is_empty() && category == name;
            if item.number != target
                && ((!same_asset && (!long || title != norm(&item.title)))
                    || (!category.is_empty() && !name.is_empty() && !same_category))
            {
                continue;
            }
            match item.created {
                None => unknown += 1,
                Some(t) if (first..=last).contains(&t) => created += 1,
                _ => (),
            }
            repeated += item.count - 1;
            related.push((item, same_asset, same_category));
        }
        related.sort_by_key(|(item, _, _)| Reverse(item.last));
        let total = related.len();
        let incidents:Vec<_>=related.into_iter().take(200).map(|(item,asset,category)|{
            let reason=if asset {"Même équipement explicitement collecté"}else{"Même titre normalisé"};
            let kind=if category {"même catégorie"}else{"catégorie non concordante ou absente"};
            let evidence=format!("{reason} · {kind} · {} observation(s) ; présence répétée d’un même ID comptée une seule fois. Dernière source : {}",item.count,item.label);
            let id=item.number.to_string();
            json!({"ticket":{"id":id,"url":site.ticket(item.number)},"id":id,"title":item.title,"equipment":item.equipment,
                "category":item.category,"firstSeen":item.first.to_rfc3339(),"lastSeen":item.last.to_rfc3339(),"observations":item.count,
                "createdAt":item.created.map(|t|t.to_rfc3339()),"evidence":evidence})
        }).collect();
        let device = if asset.is_empty() {
            "Équipement du ticket non collecté ou colonne ambiguë ; rapprochement par titre."
                .to_owned()
        } else {
            format!("Équipement du ticket : {}.", root.equipment)
        };
        let summary = format!(
            "{total} dossiers distincts rapprochés (ticket courant inclus) dans {} relevés, du {} au {}. {repeated} observations répétées ne sont pas comptées comme nouveaux incidents. {created} créations explicitement datées dans cette fenêtre ; {unknown} dates de création inconnues. {device} {} relevés partiels/non confirmés ; {} ignorés ; {} identités ambiguës ignorées. Limite : 20 relevés, 500 000 lignes et 200 résultats affichés. Un rapprochement n’établit ni une panne récurrente ni une cause commune ; une absence ne prouve pas une clôture.",
            self.accepted,
            first.format(DATE),
            last.format(DATE),
            self.partial,
            self.skipped,
            self.ambiguous
        );
        json!({"summary":summary,"incidents":incidents,"sources":self.accepted,"distinctTickets":total,"repeatedObservations":repeated})
    }
}
pub(super) fn request<'a>(
    work: &Work<'_>,
    a: &Value,
    doc: &Value,
    session: &Value,
    snapshots: impl Iterator<Item = &'a Value>,
    load: impl Fn(&Value) -> Local<ledger::Payload>,
) -> Local<Value> {
    if work.role == Role::User {
        return Err(DENIED);
    }
    let row = &doc["tickets"][index(doc, a)?];
    let file = work.file.ok_or(NO_SOURCE)?;
    let explicit = field(
        a,
        "equipmentColumn",
        500,
        "Champ texte invalide : equipmentColumn",
    )?;
    opening::verified(work.settings, row)?;
    let target = number(row["id"].as_str().ok_or(BAD)?).ok_or(BAD)?;
    let site = Site::parse(&archives::site(work.settings)?).ok_or(BAD)?;
    let at = DateTime::parse_from_rfc3339(file.workload_date()).map_err(|_| BAD)?;
    let mut series = Series::default();
    let source = file
        .browser
        .as_ref()
        .map(|s| {
            session["sourceUrl"]
                .as_str()
                .map(String::from)
                .unwrap_or_else(|| format!("{}/front/ticket.php", s.trim_end_matches('/')))
        })
        .unwrap_or_default();
    series.add(
        Observation {
            headers: &file.table.headers,
            rows: file.table.rows(),
            mapping: &file.mapping,
            extracted: at,
            source,
            complete: session["complete"] == true,
            label: "Relevé courant".into(),
        },
        site.home(),
        explicit,
    );
    let mut warnings = Vec::new();
    if let Some(key) = enrichment::source_key(session).filter(|_| {
        session["provenance"]["scopeVerified"] == true
            && !file.test_mode
            && !file.cached
            && file
                .browser
                .as_deref()
                .and_then(Site::parse)
                .is_some_and(|v| v.home() == site.home())
    }) {
        let mut history: Vec<_> = snapshots
            .filter(|m| m["sourceKey"] == key)
            .filter_map(|m| Some((instant(&m["capturedAt"])?, m)))
            .filter(|(t, _)| *t <= at)
            .collect();
        history.sort_by_key(|(t, _)| Reverse(*t));
        for (t, meta) in history.into_iter().take(19) {
            let read = load(meta).and_then(|saved| {
                let map = demo::correspondance::State::restored(&saved.mapping)?;
                if t != at {
                    series.add(
                        Observation {
                            headers: &saved.headers,
                            rows: &saved.rows,
                            mapping: &map,
                            extracted: t,
                            source: meta["sourceLabel"].as_str().unwrap_or_default().into(),
                            complete: meta["complete"] == true,
                            label: t.format(DATE).to_string(),
                        },
                        site.home(),
                        explicit,
                    );
                }
                Ok(())
            });
            if let Err(message) = read {
                if message == PROFILE {
                    return Err(PROFILE);
                }
                warnings.push(format!("Archive exclue : {message}"));
            }
        }
    } else {
        warnings.push(UNVERIFIED.to_owned());
    }
    Ok(
        json!({"result":series.report(&site,target),"warnings":warnings,"headers":file.table.headers}),
    )
}
