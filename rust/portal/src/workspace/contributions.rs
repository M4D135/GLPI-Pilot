//! User-authored contributions only. Local mode uses its own encrypted file:
//! joining a team later must never queue the operator's previous private texts.
use super::*;
use serde_json::{Value, json};
use team::contributions::Space;
const PRIVATE: &str = "contributions-private.v1";
const DENIED: &str = "Cette opération nécessite le profil Technicien ou Administrateur.";
const REVISION: &str =
    "Relisez la contribution avant de la modifier : sa version locale est nécessaire.";
const DEDICATED: &str = "Modifiez ou retirez cet élément depuis son outil d’origine pour conserver la cohérence du calendrier, des préparations et des données communes.";

pub(crate) const OPS: &[&str] = &[
    "workspace.list",
    "workspace.get",
    "workspace.save",
    "workspace.remove",
    "workspace.export",
];

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Private {
    version: u8,
    site: String,
    entries: Space,
}

fn field<'a>(v: &'a Value, k: &str, n: usize, default: &'a str) -> Result<&'a str> {
    match v.get(k) {
        None | Some(Value::Null) => Ok(default),
        Some(Value::String(s)) if s.encode_utf16().count() <= n && !s.contains('\0') => Ok(s),
        _ => Err(match k {
            "text" => "Champ texte invalide : text",
            "title" => "Champ texte invalide : title",
            "body" => "Champ texte invalide : body",
            "kind" => "Champ texte invalide : kind",
            "id" => "Champ texte invalide : id",
            "ticketKey" => "Champ texte invalide : ticketKey",
            "assignee" => "Champ texte invalide : assignee",
            _ => "Champ texte invalide : status",
        }),
    }
}
fn range(a: &Value, k: &str, default: u64, min: u64, max: u64) -> Result<u64> {
    let Some(v) = a.get(k) else {
        return Ok(default);
    };
    v.as_u64()
        .filter(|n| (min..=max).contains(n))
        .ok_or(if k == "offset" {
            "Valeur numérique hors limites : offset"
        } else {
            "Valeur numérique hors limites : limit"
        })
}

fn mutate(
    list: &mut Space,
    author: &str,
    op: &str,
    a: &Value,
    known: impl FnOnce(&str) -> Result<bool>,
) -> Result<(Item, bool)> {
    let rev = a["expectedRevision"]
        .as_i64()
        .and_then(|n| u64::try_from(n).ok());
    if op == "workspace.remove" {
        let id = field(a, "id", 80, "")?;
        let old = list.get(id);
        if old.as_ref().is_ok_and(|x| !x.writable()) {
            return Err(DEDICATED);
        }
        let expected = rev.ok_or(REVISION)?;
        old.map_err(|_| "Contribution introuvable.")?;
        return Ok((list.remove(id, expected)?, true));
    }
    if op != "workspace.save" {
        return Err(INVALID);
    }
    let v = a
        .get("item")
        .filter(|v| v.is_object())
        .ok_or("Contribution manquante.")?;
    let id = field(v, "id", 80, "")?;
    let kind = field(v, "kind", 30, "note")?;
    let title = field(v, "title", 300, "")?.trim();
    let body = field(v, "body", 200000, "")?;
    let ticket = field(v, "ticketKey", 200, "")?;
    let assignee = field(v, "assignee", 200, "")?;
    let status = field(v, "status", 30, "draft")?;
    if !matches!(kind, "note" | "comment" | "knowledge" | "assignment") {
        return Err(
            "Utilisez la publication dédiée pour partager une configuration ou des statistiques.",
        );
    }
    if !ticket.is_empty() && !known(ticket)? {
        return Err("Le ticket lié doit être présent dans la bibliothèque locale.");
    }
    if title.is_empty() {
        return Err("Le titre de la contribution est obligatoire.");
    }
    let mut x = Item::new(kind, title, "", ticket, "")?;
    let old = if id.is_empty() {
        None
    } else {
        rev.ok_or(REVISION)?;
        let before = list.get(id)?;
        if !before.writable() {
            return Err(DEDICATED);
        }
        x.id = id.into();
        Some(before.local_revision())
    };
    x.body = body.into();
    x.assignee = assignee.into();
    x.author = author.into();
    x.status = status.into();
    let x = list.save(x, rev)?;
    let changed = Some(x.local_revision()) != old;
    Ok((x, changed))
}
impl Store {
    fn contributions(&self, role: Role) -> Result<Space> {
        if role == Role::User {
            return Err(DENIED);
        }
        let (cache, mode) = self.calendar_cache();
        if mode != "local" {
            if cache.identity.is_empty() {
                return Err(INVALID);
            }
            return Space::copy_registry(cache);
        }
        if !cache.identity.is_empty() {
            return Err(INVALID);
        }
        let path = self.root.join(PRIVATE);
        if !path.try_exists().map_err(|_| IO)? {
            return Ok(Space::default());
        }
        let local: Private = decode(&path)?;
        if local.site != self.data.site || local.version != 1 {
            return Err(INVALID);
        }
        local.entries.checked_local()?;
        Ok(local.entries)
    }

    pub(crate) fn contribution_export(&self, role: Role) -> Result<Vec<u8>> {
        self.contributions(role)?.export()
    }

    pub(crate) fn contribution(
        &self,
        role: Role,
        author: &str,
        op: &str,
        a: &Value,
        known: impl FnOnce(&str) -> Result<bool>,
        guard: impl Fn() -> Result<()>,
    ) -> Result<Value> {
        guard()?;
        let mut list = self.contributions(role)?;
        let answer = match op {
            "workspace.list" => list.list(
                field(a, "kind", 30, "")?,
                field(a, "ticketKey", 200, "")?,
                field(a, "text", 2000, "")?,
                range(a, "offset", 0, 0, 1_000_000)?,
                range(a, "limit", 50, 1, 100)?,
            )?,
            "workspace.get" => json!(list.get(field(a, "id", 80, "")?)?),
            "workspace.save" | "workspace.remove" => {
                let (item, changed) = mutate(&mut list, author, op, a, known)?;
                if changed {
                    let (file, bytes) = if self.calendar_cache().1 == "local" {
                        list.checked_local()?;
                        let bytes = sealed(&Private {
                            version: 1,
                            site: self.data.site.clone(),
                            entries: list,
                        })?;
                        if bytes.len() > 16 * 1024 * 1024 {
                            return Err(INVALID);
                        }
                        (PRIVATE, bytes)
                    } else {
                        // Older pending writes can already have been delivered. Never replace
                        // one with a new mutation or clear an unresolved conflict.
                        let mut next = self.data.clone();
                        if next.cache.conflicts.contains_key(&item.id) {
                            return Err(
                                "Résolvez le conflit avant de modifier cette contribution.",
                            );
                        }
                        let mut change = item.clone().change()?;
                        // change() stamps general edits to seconds. Space::save already
                        // issued a precise time, which must survive the next reload.
                        change.item = item.clone();
                        next.cache.stage(change)?;
                        next.revision = next.revision.checked_add(1).ok_or(INVALID)?;
                        ("workspace.v1", next.protected()?)
                    };
                    team::write_checked(&self.root.join(file), &bytes, true, &guard)?;
                }
                json!(item)
            }
            _ => return Err(INVALID),
        };
        guard()?;
        Ok(answer)
    }
}
#[cfg(test)]
mod tests;
