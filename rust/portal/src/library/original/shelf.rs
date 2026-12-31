//! Read-only shelf over the installation's validated encrypted collection.
use super::*;
use std::collections::{BTreeMap, BTreeSet};
mod precedents;
mod search;
#[cfg(test)]
mod tests;

pub(super) fn access(role: Role) -> Result<()> {
    if role == Role::User {
        Err("Cette opération nécessite le profil Technicien ou Administrateur.")
    } else {
        Ok(())
    }
}

pub(super) fn text<'a>(args: &'a Value, k: &str, max: usize) -> Result<&'a str> {
    if args[k].is_null() {
        return Ok("");
    }
    args[k]
        .as_str()
        .filter(|s| s.encode_utf16().count() <= max)
        .ok_or(match k {
            "id" => "Champ texte invalide : id",
            "url" => "Champ texte invalide : url",
            "key" => "Champ texte invalide : key",
            "runId" => "Champ texte invalide : runId",
            "installation" => "Champ texte invalide : installation",
            _ => "Champ texte invalide : text",
        })
}
fn flag(a: &Value, key: &str) -> Result<bool> {
    a.get(key).map_or(Ok(false), |v| {
        v.as_bool().ok_or(if key == "resolvedOnly" {
            "Choix invalide : resolvedOnly"
        } else {
            "Choix invalide : retryOnly"
        })
    })
}
fn page(a: &Value, default: usize) -> Result<(usize, usize)> {
    let n = |k: &str, initial: usize, min: u64, max: u64| {
        a.get(k).map_or(Ok(initial), |v| {
            v.as_u64()
                .filter(|v| (min..=max).contains(v))
                .map(|v| v as usize)
                .ok_or(if k == "offset" {
                    "Valeur numérique hors limites : offset"
                } else {
                    "Valeur numérique hors limites : limit"
                })
        })
    };
    Ok((n("offset", 0, 0, 1_000_000)?, n("limit", default, 1, 100)?))
}
const MISSING: &str = "Ticket absent de la bibliothèque locale.";
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(in crate::library) struct Receipt {
    pub(super) id: String,
    pub(super) reason: String,
    pub(super) recorded_at: String,
}
impl Receipt {
    pub(in crate::library) fn new(key: &str, reason: &str) -> Self {
        Self {
            id: hash(key),
            reason: reason.into(),
            recorded_at: DateTime::<Utc>::from(std::time::SystemTime::now()).to_rfc3339(),
        }
    }
}
fn recent(rows: &mut Vec<Value>) {
    let instant = |row: &Value| {
        row["recordedAt"]
            .as_str()
            .and_then(|s| DateTime::parse_from_rfc3339(s).ok())
    };
    rows.sort_by(|a, b| {
        instant(b)
            .cmp(&instant(a))
            .then_with(|| b["id"].as_str().cmp(&a["id"].as_str()))
    });
    rows.truncate(3);
}
impl Library {
    fn shelf_doc(&self, id: &str) -> Result<Doc> {
        self.local_copy(id)?
            .ok_or(MISSING)?
            .with_disputes(self.keys(&format!("alternative/{id}/"))?.len())
    }
    pub(crate) fn contains_team_ticket(&self, key: &str) -> Result<bool> {
        self.shelf_find(key).map(|ticket| ticket.is_some())
    }
    fn shelf_find(&self, key: &str) -> Result<Option<Doc>> {
        let Some(id) = key
            .strip_prefix(&format!("{}:ticket:", &hash(&self.state.site)[..24]))
            .filter(|s| !s.is_empty() && s.len() <= 20 && s.bytes().all(|b| b.is_ascii_digit()))
        else {
            return Ok(None);
        };
        let Some(d) = self.local_copy(id)? else {
            return Ok(None);
        };
        if d.key != key {
            return Ok(None);
        }
        d.with_disputes(self.keys(&format!("alternative/{id}/"))?.len())
            .map(Some)
    }
    pub(super) fn shelf(
        &self,
        op: &str,
        a: &Value,
        role: Role,
        check: &impl Fn() -> Result<()>,
    ) -> Result<Value> {
        match op {
            "library.open" | "library.ticket" => {
                let d = self.shelf_find(text(a, "key", 200)?)?.ok_or(MISSING)?;
                if op == "library.open" {
                    crate::document::key(&d.seed.ticket, &self.state.site)?;
                    return Ok(json!({"number":d.seed.ticket.id.parse::<u64>().map_err(|_|BAD)?}));
                }
                Ok(json!(d))
            }
            "library.conflicts" => {
                let key = text(a, "key", 200)?;
                if !key.is_empty() {
                    return match self.shelf_find(key)? {
                        Some(d) => self.conflicts_for(&d, check),
                        None => Ok(json!([])),
                    };
                }
                let mut out = vec![];
                for id in self.local_ids()? {
                    check()?;
                    let d = self.local_copy(&id)?.ok_or(BAD)?;
                    let Value::Array(rows) = self.conflicts_for(&d, check)? else {
                        return Err(BAD);
                    };
                    out.extend(rows);
                    recent(&mut out);
                }
                Ok(Value::Array(out))
            }
            "library.get" => self.shelf_state(role, check),
            "library.loadRecords" => self.shelf_records(text(a, "installation", 3000)?, check),
            "library.search" => self.shelf_search(a, role, check),
            "library.resolution" => self.shelf_resolution(a, role, check),
            "library.capture.latest" => self.journal(role, check)?.latest(),
            "library.capture.entries" => {
                let id = text(a, "runId", 32)?;
                let (offset, limit) = page(a, 50)?;
                let retry = flag(a, "retryOnly")?;
                self.journal(role, check)?.entries(id, offset, limit, retry)
            }
            _ => Err(BAD),
        }
    }
    fn shelf_state(&self, role: Role, check: &impl Fn() -> Result<()>) -> Result<Value> {
        let ids = self.local_ids()?;
        let n = ids.len();
        let site = &self.state.site;
        let sources = if n == 0 {
            json!([])
        } else {
            json!([{"installation":site,"label":site}])
        };
        let (mut content, mut solved) = (0usize, 0usize);
        let mut pending: BTreeSet<_> = self
            .keys("pending/")?
            .into_iter()
            .filter_map(|s| s.strip_prefix("pending/").map(str::to_owned))
            .collect();
        for id in ids {
            check()?;
            let d = self.local_copy(&id)?.ok_or(BAD)?;
            content += usize::from(d.read_at.is_some());
            solved += usize::from(matches!(d.seed.status_code, Some(5 | 6)));
            if d.pending {
                pending.insert(id);
            }
        }
        let conflicts = self.state.conflicts + self.keys("alternative/")?.len() as u64;
        Ok(
            json!({"administration":role==Role::Admin,"stats":{"ticketCount":n,"contentCount":content,"resolvedCount":solved,"conflictCount":conflicts,"pendingCount":pending.len(),"lastSyncAt":null},"sources":sources,"settings":{"syncMode":"local"},"sync":{"state":"idle"},"team":{"items":0,"pending":0,"conflicts":0},"relaisExport":{"available":n>0,"installation":site,"message":"Ajoutez des tickets confirmés pour préparer un fichier Relais."}}),
        )
    }
    fn shelf_records(&self, site: &str, check: &impl Fn() -> Result<()>) -> Result<Value> {
        use glpi_pilot::copies::lists::mapping;
        const CORE: [&str; 5] = [
            "ID",
            "Titre",
            "Statut",
            "Catégorie",
            "Dernière modification",
        ];
        const WIDE: &str = "Les schémas de la bibliothèque dépassent 512 colonnes réunies. Choisissez une installation.";
        const LARGE: &str = "Le relevé local est trop volumineux pour cette fenêtre.";
        let mut headers = CORE.map(String::from).to_vec();
        let mut schemas = BTreeMap::new();
        let mut values = Vec::new();
        let ids = if site.is_empty() || site == self.state.site {
            self.local_ids()?
        } else {
            BTreeSet::new()
        };
        let mut bytes = 0usize;
        for id in &ids {
            check()?;
            let seed = self.local_copy(id)?.ok_or(BAD)?.seed;
            if schemas.contains_key(&seed.index_headers) {
                continue;
            }
            let used: BTreeSet<_> = mapping::resolve(&seed.index_headers, &Default::default())
                .into_iter()
                .filter(|b| matches!(b.key, "id" | "title" | "status" | "category" | "updated"))
                .filter_map(|b| b.index)
                .collect();
            let mut seen = BTreeMap::new();
            let mut columns = vec![];
            for (i, column) in seed.index_headers.iter().enumerate() {
                if used.contains(&i) {
                    continue;
                }
                let mut name = if column.is_empty() {
                    format!("Colonne source {}", i + 1)
                } else {
                    column.clone()
                };
                let count = seen.entry(name.clone()).or_insert(0usize);
                *count += 1;
                if *count > 1 {
                    name.push_str(&format!(" ({count})"))
                }
                if CORE.contains(&name.as_str()) {
                    name = format!("Source · {name}")
                }
                let target = match headers.iter().position(|v| *v == name) {
                    Some(i) => i,
                    None => {
                        if headers.len() >= 512 {
                            return Err(WIDE);
                        }
                        headers.push(name);
                        headers.len() - 1
                    }
                };
                columns.push((i, target));
            }
            bytes = bytes.saturating_add(seed.index_headers.iter().map(String::len).sum::<usize>());
            if bytes > 64 * 1024 * 1024 {
                return Err(LARGE);
            }
            schemas.insert(seed.index_headers, columns);
        }
        if ids.len() > 100_000 || ids.len().saturating_mul(headers.len()) > 2_000_000 {
            return Err(LARGE);
        }
        for id in ids {
            check()?;
            let seed = self.local_copy(&id)?.ok_or(BAD)?.seed;
            let mut row = vec![String::new(); headers.len()];
            row[0] = seed.ticket.id;
            row[1] = seed.title;
            row[2] = seed.status;
            row[3] = seed.category;
            row[4] = seed.last_modified_raw;
            for &(i, target) in schemas.get(&seed.index_headers).ok_or(BAD)? {
                if let Some(v) = seed.index_values.get(i) {
                    row[target].clone_from(v)
                }
            }
            bytes = bytes.saturating_add(row.iter().map(String::len).sum::<usize>());
            if bytes > 64 * 1024 * 1024 {
                return Err(LARGE);
            }
            values.push(row);
        }
        let n = values.len();
        let url = if n == 0 {
            String::new()
        } else {
            format!("{}/front/ticket.php", self.state.site)
        };
        let digits = n.to_string();
        let mut count = String::new();
        for (i, c) in digits.chars().enumerate() {
            if i > 0 && (digits.len() - i).is_multiple_of(3) {
                count.push('\u{202f}')
            }
            count.push(c);
        }
        Ok(
            json!({"rows":n,"title":"Bibliothèque locale de tickets","scope":"Tickets présents dans le cache local · observations de dates différentes","headers":headers,"values":values,"complete":false,"expectedTotal":n,"sourceUrl":url,"status":format!("Bibliothèque locale · {count} tickets"),"warnings":["Ce relevé rassemble les observations conservées localement ; il ne certifie pas l’état exhaustif actuel de GLPI."],"sourceKind":"local","method":"ticket-library"}),
        )
    }
}
