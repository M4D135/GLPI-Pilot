//! Presentation preferences indexed by header fingerprint, never by file contents.
use super::{Local, team};
use crate::workspace;
use glpi_pilot::permissions::Role;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::path::Path;
const INVALID: &str = "Disposition invalide. Relisez les colonnes de la liste.";
const LIMIT: usize = 2 * 1024 * 1024;
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub(super) struct Column {
    source_index: i32,
    display_index: i32,
    visible: bool,
    width: f64,
    auto_width: bool,
}
/// Adapt the original screen's camelCase JSON without changing the on-disk format.
pub(super) fn from_screen(
    input: &serde_json::Value,
    count: usize,
) -> Local<Vec<serde_json::Value>> {
    Ok(screen(&normalize(&screen_items(input)?, count)))
}
pub(in crate::ui) fn named_columns(input: &serde_json::Value) -> Local<Vec<serde_json::Value>> {
    // A named view preserves raw values and order. The layout editor normalizes
    // them on application, not when the view is created or listed.
    Ok(screen(&screen_items(input)?))
}
fn screen_items(input: &serde_json::Value) -> Local<Vec<Column>> {
    use serde_json::Value;
    let raw = input
        .as_array()
        .filter(|v| v.len() <= 16384)
        .ok_or(INVALID)?;
    let mut items = Vec::new();
    for c in raw.iter().filter(|c| !c.is_null()) {
        if !c.is_object() {
            return Err(INVALID);
        }
        let num = |key: &str| {
            c.get(key)
                .map_or(Some(0), |v| i32::try_from(v.as_i64()?).ok())
                .ok_or(INVALID)
        };
        let flag = |key: &str, default| {
            c.get(key)
                .map_or(Some(default), Value::as_bool)
                .ok_or(INVALID)
        };
        items.push(Column {
            source_index: num("sourceIndex")?,
            display_index: num("displayIndex")?,
            visible: flag("visible", true)?,
            auto_width: flag("autoWidth", false)?,
            width: c
                .get("width")
                .map_or(Some(165.), Value::as_f64)
                .ok_or(INVALID)?,
        });
    }
    Ok(items)
}
fn screen(cols: &[Column]) -> Vec<serde_json::Value> {
    use serde_json::json;
    cols.iter().map(|c|json!({"sourceIndex":c.source_index,"displayIndex":c.display_index,"visible":c.visible,"autoWidth":c.auto_width,"width":c.width})).collect()
}
pub(in crate::ui) fn persistent_columns(
    base: &Path,
    role: Role,
    headers: &[String],
    input: Option<&serde_json::Value>,
    previous: &[serde_json::Value],
    guard: impl FnOnce() -> bool,
) -> Local<Vec<serde_json::Value>> {
    let Some(input) = input else {
        return access(base, role, headers, None, guard).map(|v| screen(&v));
    };
    let before = if previous.is_empty() {
        access(base, role, headers, None, || true)?
    } else {
        screen_items(&serde_json::Value::Array(previous.to_vec()))?
    };
    let raw = serde_json::to_string(&screen_items(input)?).map_err(|_| INVALID)?;
    access(base, role, headers, Some((&raw, &before)), guard).map(|v| screen(&v))
}
impl Column {
    pub(super) fn index(&self) -> usize {
        self.source_index as usize
    }
    pub(super) fn limit(&self) -> usize {
        if self.auto_width || self.width == 165. {
            150
        } else {
            (self.width / 7.).round() as usize
        }
    }
}
pub(super) fn family(s: &str) -> &'static str {
    let key = super::mapping::norm(s);
    let has = |words: &[&str]| words.iter().any(|w| key.contains(w));
    if has(&[
        "date", "echeance", "delai", "time", "created", "updated", "closed", "resolved",
    ]) {
        "Dates et délais"
    } else if has(&[
        "technicien",
        "technician",
        "attribu",
        "assign",
        "groupe",
        "demandeur",
        "requester",
    ]) {
        "Affectation et acteurs"
    } else if has(&[
        "ville",
        "city",
        "lieu",
        "location",
        "site",
        "batiment",
        "postal",
        "territoire",
    ]) {
        "Localisation"
    } else if matches!(
        key.as_str(),
        "id" | "titre"
            | "title"
            | "statut"
            | "status"
            | "type"
            | "priorite"
            | "priority"
            | "categorie"
    ) {
        "Identité et classement"
    } else {
        "Autres champs"
    }
}
pub(super) fn fingerprint(headers: &[String]) -> String {
    let mut sha = Sha256::new();
    for h in std::iter::once(&headers.len().to_string()).chain(headers) {
        sha.update(format!("{}:", h.len()));
        sha.update(h.as_bytes());
    }
    format!("{:X}", sha.finalize())
}
pub(super) fn normalize(input: &[Column], count: usize) -> Vec<Column> {
    let mut result = (0..count as i32)
        .map(|i| Column {
            source_index: i,
            display_index: i,
            visible: true,
            width: 165.,
            auto_width: false,
        })
        .collect::<Vec<_>>();
    let mut seen = vec![false; count];
    for c in input {
        let i = c.index();
        if i >= count || seen[i] {
            continue;
        }
        seen[i] = true;
        let mut v = c.clone();
        if v.display_index < 0 || v.display_index as usize >= count {
            v.display_index = v.source_index
        }
        v.width = if v.width.is_finite() {
            v.width.clamp(70., 1200.)
        } else {
            165.
        };
        result[i] = v;
    }
    let mut order = (0..count).collect::<Vec<_>>();
    order.sort_by_key(|&i| (result[i].display_index, i));
    for (n, &i) in order.iter().enumerate() {
        result[i].display_index = n as i32
    }
    if let Some(&first) = order.first()
        && result.iter().all(|v| !v.visible)
    {
        result[first].visible = true
    }
    result
}
pub(super) fn visible(columns: &[Column]) -> Vec<&Column> {
    let mut order = columns.iter().filter(|v| v.visible).collect::<Vec<_>>();
    order.sort_by_key(|v| v.display_index);
    order
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Profile {
    key: String,
    columns: Vec<Column>,
}
pub(super) fn access(
    base: &Path,
    role: Role,
    headers: &[String],
    update: Option<(&str, &[Column])>,
    guard: impl FnOnce() -> bool,
) -> Local<Vec<Column>> {
    workspace::require(role, false)?;
    team::make_local(base)?;
    let _lock = team::exclusive(&base.join("columns.lock"))?;
    let path = base.join("columns.v1");
    let mut profiles: Vec<Profile> = if path.try_exists().map_err(|_| team::IO)? {
        workspace::unseal(&team::read(&path, LIMIT)?)?
    } else {
        vec![]
    };
    if profiles.len() > 24 {
        return Err(INVALID);
    }
    let key = fingerprint(headers);
    let found = profiles
        .iter()
        .find(|p| p.key == key)
        .map(|p| p.columns.as_slice())
        .unwrap_or_default();
    let current = normalize(found, headers.len());
    let Some((value, previous)) = update else {
        return Ok(current);
    };
    if current != previous {
        return Err("Disposition modifiée. Relisez les colonnes avant d’enregistrer.");
    }
    if value.len() > LIMIT {
        return Err(INVALID);
    }
    let changes: Vec<Column> = serde_json::from_str(value).map_err(|_| INVALID)?;
    let columns = normalize(&changes, headers.len());
    profiles.retain(|p| p.key != key);
    profiles.insert(
        0,
        Profile {
            key,
            columns: columns.clone(),
        },
    );
    profiles.truncate(24);
    let bytes = workspace::sealed(&profiles)?;
    if bytes.len() > LIMIT {
        return Err(INVALID);
    }
    team::write_checked(&path, &bytes, true, || {
        if guard() {
            Ok(())
        } else {
            Err("Changement annulé.")
        }
    })?;
    Ok(columns)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn quality_reference_columns_hash_family_visibility_width_and_order() {
        let sample: serde_json::Value =
            serde_json::from_str(include_str!("../../../../parity/quality.json")).unwrap();
        let headers: Vec<String> = serde_json::from_value(sample["Headers"].clone()).unwrap();
        assert_eq!(sample["fingerprint"], fingerprint(&headers));
        for (i, h) in headers.iter().enumerate() {
            assert_eq!(sample["families"][i], family(h))
        }
        for case in sample["profiles"].as_array().unwrap() {
            let input: Vec<Column> = serde_json::from_value(case["input"].clone()).unwrap();
            let expected: Vec<Column> = serde_json::from_value(case["output"].clone()).unwrap();
            assert_eq!(normalize(&input, 3), expected)
        }
    }
    #[test]
    fn quality_column_preferences_scope_and_stale_guard() {
        let base = std::env::temp_dir().join(team::guid().unwrap());
        let headers = ["Titre".to_string(), "ID".to_string()];
        let defaults = normalize(&[], 2);
        let mut edited = defaults.clone();
        edited[0].visible = false;
        let raw = serde_json::to_string(&edited).unwrap();
        assert!(access(&base, Role::User, &headers, None, || true).is_err());
        assert!(
            access(&base, Role::Tech, &headers, Some((&raw, &defaults)), || {
                false
            })
            .is_err()
        );
        assert_eq!(
            access(&base, Role::Tech, &headers, Some((&raw, &defaults)), || {
                true
            })
            .unwrap(),
            edited
        );
        assert_eq!(
            access(&base, Role::Tech, &headers, None, || true).unwrap(),
            edited
        );
        assert!(
            access(&base, Role::Tech, &headers, Some(("[]", &defaults)), || {
                true
            })
            .is_err()
        );
        assert_eq!(
            access(
                &base,
                Role::Tech,
                &["ID".into(), "Titre".into()],
                None,
                || true
            )
            .unwrap(),
            defaults
        );
        std::fs::remove_dir_all(base).unwrap()
    }
}
