//! Original WebView handlers for offline source cache (`cache.clear`, `cache.restore`),
//! local file & test imports (`records.import`, `records.file.close`, `records.test.import`),
//! cell divergence diagnostics (`records.divergences`, `records.divergences.export`),
//! and local history package inspection (`library.history.package`).
//! Strict separation: an imported file or cache never asserts live GLPI provenance.
use super::*;
use crate::{library::package::Offer, site::Site};
use glpi_pilot::copies::{
    LIMIT,
    lists::{List, mapping},
};
use std::collections::BTreeMap;

pub(super) const OPS: &[&str] = &[
    "cache.clear",
    "cache.restore",
    "records.import",
    "records.file.close",
    "records.test.import",
    "records.divergences",
    "records.divergences.export",
    "library.history.package",
];

const ERR_SIM_CACHE_CLEAR: &str = "La démonstration ne peut pas effacer le cache réel.";
const ERR_SIM_CACHE_RESTORE: &str =
    "Fermez la démonstration avant de consulter le dernier relevé réel conservé.";
const ERR_CACHE_CONFIRM: &str = "Confirmez l’effacement du dernier relevé conservé. La base, le calendrier et les paramètres restent conservés.";
const ERR_NO_CACHE: &str =
    "Aucun relevé conservé. Importez une liste ou réalisez une collecte GLPI.";
const ERR_NO_FILE: &str = "Aucun fichier local n’est ouvert.";
const ERR_NO_DIVERGENCE: &str = "Comparez d’abord deux listes avant d’exporter les écarts.";
const ERR_BAD_FILE: &str =
    "Choisissez un CSV, TSV, TXT ou XLSX valide de 16 Mio au plus sur un disque local.";

#[derive(Clone, Debug)]
pub(super) struct LocalFileState {
    pub(super) name: String,
    pub(super) test_mode: bool,
    pub(super) headers: Vec<String>,
    pub(super) rows: Vec<Vec<String>>,
    pub(super) loaded_at: String,
}

#[derive(Default)]
pub(super) struct State {
    pub(super) file: Option<LocalFileState>,
    pub(super) last_divergence: Option<(u64, Value)>,
}

impl State {
    pub(super) fn close_file(&mut self) -> bool {
        self.last_divergence = None;
        self.file.take().is_some()
    }
}

pub(super) fn compute_divergences(
    left_headers: &[String],
    left_rows: &[Vec<String>],
    right_headers: &[String],
    right_rows: &[Vec<String>],
) -> Local<Value> {
    let left_id = mapping::resolve(left_headers, &Default::default())
        .into_iter()
        .find(|r| r.key == "id")
        .and_then(|r| r.index)
        .ok_or("La liste affichée ne contient pas de colonne d’identifiant de ticket.")?;
    let right_id = mapping::resolve(right_headers, &Default::default())
        .into_iter()
        .find(|r| r.key == "id")
        .and_then(|r| r.index)
        .ok_or("Le CSV comparé ne contient pas de colonne d’identifiant de ticket.")?;

    let mut left_map: BTreeMap<&str, (usize, &[String])> = BTreeMap::new();
    for (idx, row) in left_rows.iter().enumerate() {
        let key = row.get(left_id).map(String::as_str).unwrap_or("").trim();
        if key.is_empty() || left_map.insert(key, (idx, row.as_slice())).is_some() {
            return Err(
                "Les deux listes doivent fournir les mêmes numéros de ticket, uniques, et des colonnes communes.",
            );
        }
    }
    let mut right_map: BTreeMap<&str, (usize, &[String])> = BTreeMap::new();
    for (idx, row) in right_rows.iter().enumerate() {
        let key = row.get(right_id).map(String::as_str).unwrap_or("").trim();
        if key.is_empty() || right_map.insert(key, (idx, row.as_slice())).is_some() {
            return Err(
                "Les deux listes doivent fournir les mêmes numéros de ticket, uniques, et des colonnes communes.",
            );
        }
    }
    if left_map.len() != right_map.len() || left_map.keys().ne(right_map.keys()) {
        return Err(
            "Les deux listes doivent fournir les mêmes numéros de ticket, uniques, et des colonnes communes.",
        );
    }

    let common_cols: Vec<(usize, usize, &str)> = left_headers
        .iter()
        .enumerate()
        .filter_map(|(li, lh)| {
            right_headers
                .iter()
                .position(|rh| rh.eq_ignore_ascii_case(lh))
                .map(|ri| (li, ri, lh.as_str()))
        })
        .collect();
    if common_cols.is_empty() {
        return Err(
            "Les deux listes doivent fournir les mêmes numéros de ticket, uniques, et des colonnes communes.",
        );
    }

    let mut diffs = Vec::new();
    let mut total_divergences = 0usize;
    for (ticket, (l_idx, l_row)) in &left_map {
        let (r_idx, r_row) = right_map[ticket];
        for &(li, ri, col_name) in &common_cols {
            let lv = l_row.get(li).map(String::as_str).unwrap_or("");
            let rv = r_row.get(ri).map(String::as_str).unwrap_or("");
            if lv != rv {
                total_divergences += 1;
                if diffs.len() < 80 {
                    let first_utf16 = lv
                        .encode_utf16()
                        .zip(rv.encode_utf16())
                        .position(|(a, b)| a != b)
                        .unwrap_or_else(|| {
                            lv.encode_utf16().count().min(rv.encode_utf16().count())
                        });
                    diffs.push(json!({
                        "ticket": ticket,
                        "column": col_name,
                        "leftRow": l_idx,
                        "rightRow": r_idx,
                        "firstUtf16Offset": first_utf16,
                        "leftLength": lv.encode_utf16().count(),
                        "rightLength": rv.encode_utf16().count(),
                        "leftPreview": lv.chars().take(160).collect::<String>(),
                        "rightPreview": rv.chars().take(160).collect::<String>()
                    }));
                }
            }
        }
    }

    Ok(json!({
        "comparedRows": left_map.len(),
        "comparedColumns": common_cols.len(),
        "totalDivergences": total_divergences,
        "truncated": total_divergences > diffs.len(),
        "divergences": diffs,
        "note": "Indices de lignes et de colonnes à partir de 0 ; positions du texte en unités UTF-16, à partir de 0."
    }))
}

fn read_list(name: &str, data: &[u8]) -> Local<List> {
    let ext = name
        .rsplit_once('.')
        .ok_or(ERR_BAD_FILE)?
        .1
        .to_ascii_lowercase();
    match ext.as_str() {
        "xlsx" => List::excel(data).map_err(|_| ERR_BAD_FILE),
        "csv" | "tsv" | "txt" => crate::ui::lists::decode(data)
            .map(|(list, _)| list)
            .map_err(|_| ERR_BAD_FILE),
        _ => Err(ERR_BAD_FILE),
    }
}
impl Host {
    pub(super) fn records_cache_action(
        &mut self,
        win: &Window,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User {
            return Err(PROFILE);
        }
        if policy::blocked() {
            return Err(PROFILE);
        }

        match op {
            "cache.clear" => {
                if self.demo.is_some() {
                    return Err(ERR_SIM_CACHE_CLEAR);
                }
                if a["confirmed"] != true {
                    return Err(ERR_CACHE_CONFIRM);
                }
                if !self.check {
                    let base = work::local(false)?;
                    crate::ui::lists::clear_retained(&base, role)?;
                    self.records_cache = State::default();
                    self.revision += 1;
                }
                Ok(json!({
                    "available": false,
                    "simulation": false,
                    "cachedSource": false,
                    "rows": 0,
                    "columns": 0,
                    "complete": false,
                    "cleared": true
                }))
            }
            "cache.restore" => {
                if self.demo.is_some() {
                    return Err(ERR_SIM_CACHE_RESTORE);
                }
                if self.check {
                    return Err(ERR_NO_CACHE);
                }
                let base = work::local(false)?;
                let (name, headers, rows, recovered) =
                    crate::ui::lists::restore_retained(&base, role)?;
                self.records_cache.file = Some(LocalFileState {
                    name,
                    test_mode: false,
                    headers,
                    rows,
                    loaded_at: team::stamp(),
                });
                self.revision += 1;
                let mut session = self.current();
                self.records_cache.last_divergence = None;
                if let Some(file) = &self.records_cache.file {
                    session["fileName"] = json!(file.name);
                    session["testMode"] = json!(file.test_mode);
                    session["loadedAt"] = json!(file.loaded_at);
                    session["rows"] = json!(file.rows.len());
                    session["columns"] = json!(file.headers.len());
                }
                session["cachedSource"] = json!(true);
                session["recovered"] = json!(recovered);
                Ok(session)
            }
            "records.import" | "records.test.import" => {
                let test_mode = op == "records.test.import";
                if self.check {
                    return Ok(json!({ "cancelled": true, "testMode": test_mode }));
                }
                let path = match files::dialog(
                    win,
                    None,
                    "",
                    "Listes (*.csv;*.tsv;*.txt;*.xlsx)\0*.csv;*.tsv;*.txt;*.xlsx\0",
                ) {
                    Ok(p) => p,
                    Err("Choix annulé.") => {
                        return Ok(json!({ "cancelled": true, "testMode": test_mode }));
                    }
                    Err(e) => return Err(e),
                };
                if policy::blocked() || policy::profile() != self.profile {
                    return Err(PROFILE);
                }
                let bytes = team::read(&path, LIMIT).map_err(|_| ERR_BAD_FILE)?;
                let name = path
                    .file_name()
                    .and_then(|n| n.to_str())
                    .ok_or(ERR_BAD_FILE)?
                    .to_owned();
                let parsed = read_list(&name, &bytes)?;
                let rows = parsed.rows().to_vec();
                let row_count = rows.len();
                let col_count = parsed.headers.len();
                self.records_cache.file = Some(LocalFileState {
                    name: name.clone(),
                    test_mode,
                    headers: parsed.headers,
                    rows,
                    loaded_at: team::stamp(),
                });
                self.records_cache.last_divergence = None;
                self.revision += 1;
                Ok(json!({
                    "cancelled": false,
                    "sourceKind": if test_mode { "simulation" } else { "file" },
                    "fileName": name,
                    "rows": row_count,
                    "columns": col_count,
                    "testMode": test_mode,
                    "revision": self.revision
                }))
            }
            "records.file.close" => {
                let closed = self.records_cache.close_file();
                if closed {
                    self.revision += 1;
                }
                Ok(json!({
                    "closed": closed,
                    "session": self.current()
                }))
            }
            "records.divergences" => {
                let (left_headers, left_rows) = if let Some(f) = &self.records_cache.file {
                    (f.headers.clone(), f.rows.clone())
                } else if let Some(d) = &self.demo {
                    (d.table_headers(), d.table_rows_cloned())
                } else {
                    return Err(ERR_NO_FILE);
                };
                let (right_headers, right_rows) = if self.check {
                    (left_headers.clone(), left_rows.clone())
                } else {
                    let path = match files::dialog(
                        win,
                        None,
                        "",
                        "CSV de comparaison (*.csv;*.tsv;*.txt)\0*.csv;*.tsv;*.txt\0",
                    ) {
                        Ok(p) => p,
                        Err("Choix annulé.") => return Ok(json!({ "cancelled": true })),
                        Err(e) => return Err(e),
                    };
                    if policy::blocked() || policy::profile() != self.profile {
                        return Err(PROFILE);
                    }
                    let bytes = team::read(&path, LIMIT).map_err(|_| ERR_BAD_FILE)?;
                    let name = path
                        .file_name()
                        .and_then(|n| n.to_str())
                        .ok_or(ERR_BAD_FILE)?;
                    let parsed = read_list(name, &bytes)?;
                    let rows = parsed.rows().to_vec();
                    (parsed.headers, rows)
                };
                let report =
                    compute_divergences(&left_headers, &left_rows, &right_headers, &right_rows)?;
                self.records_cache.last_divergence = Some((self.revision, report.clone()));
                Ok(report)
            }
            "records.divergences.export" => {
                let (rev, report) = self
                    .records_cache
                    .last_divergence
                    .as_ref()
                    .ok_or(ERR_NO_DIVERGENCE)?;
                if *rev != self.revision {
                    return Err(ERR_NO_DIVERGENCE);
                }
                let mut text = serde_json::to_string_pretty(report).map_err(|_| team::IO)?;
                text.push('\n');
                let bytes = text.into_bytes();
                if self.check {
                    return Ok(json!({
                        "cancelled": true,
                        "saved": false,
                        "preparedBytes": bytes.len()
                    }));
                }
                let path = match files::dialog(
                    win,
                    Some("json"),
                    "GLPI-ecarts-cellules.json",
                    "Diagnostic JSON (*.json)\0*.json\0",
                ) {
                    Ok(p) => p,
                    Err("Choix annulé.") => {
                        return Ok(json!({ "cancelled": true, "saved": false }));
                    }
                    Err(e) => return Err(e),
                };
                let file = path.to_str().ok_or(team::IO)?;
                let target = metrics::file_path(file, "json")?;
                if !win.confirm(&format!(
                    "Exporter le diagnostic d’écarts en clair dans un nouveau fichier ?\n{file}"
                )) {
                    return Ok(json!({ "cancelled": true, "saved": false }));
                }
                team::write_checked(target, &bytes, false, || {
                    if policy::blocked() || policy::profile() != self.profile {
                        Err(PROFILE)
                    } else {
                        Ok(())
                    }
                })?;
                Ok(json!({ "cancelled": false, "saved": true, "path": file }))
            }
            "library.history.package" => {
                if self.demo.is_some() || self.check {
                    return Ok(json!({
                        "available": false,
                        "matched": 0,
                        "message": "L’inspection d’un paquet historique exige une session locale hors simulation."
                    }));
                }
                let site = Site::parse(&archives::site(&self.settings.value)?)
                    .ok_or("Configurez une installation GLPI valide.")?;
                let path = match files::dialog(
                    win,
                    None,
                    "",
                    "Paquet historique SQLite (*.sqlite;*.db)\0*.sqlite;*.db\0",
                ) {
                    Ok(p) => p,
                    Err("Choix annulé.") => return Ok(json!({ "cancelled": true })),
                    Err(e) => return Err(e),
                };
                if policy::blocked() || policy::profile() != self.profile {
                    return Err(PROFILE);
                }
                let dir = path.parent().ok_or("Dossier de paquet introuvable.")?;
                let visible: BTreeMap<u64, String> = BTreeMap::new();
                let pack = Offer::read(
                    dir,
                    site.home().trim_end_matches('/'),
                    role,
                    &visible,
                    || {
                        if policy::blocked() || policy::profile() != self.profile {
                            Err(PROFILE)
                        } else {
                            Ok(())
                        }
                    },
                )?;
                Ok(json!({
                    "available": true,
                    "matched": pack.titles().len(),
                    "verified": true
                }))
            }
            _ => Err(UNAVAILABLE),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn divergences_detect_exact_utf16_offset_and_reject_mismatched_ids() {
        let headers = vec!["ID".into(), "Titre".into(), "Statut".into()];
        let left = vec![
            vec!["101".into(), "Imprimante bloquée".into(), "En cours".into()],
            vec!["102".into(), "VPN coupé".into(), "Résolu".into()],
        ];
        let right = vec![
            vec!["101".into(), "Imprimante bloquee".into(), "En cours".into()],
            vec!["102".into(), "VPN coupé".into(), "Résolu".into()],
        ];
        let rep = compute_divergences(&headers, &left, &headers, &right).unwrap();
        assert_eq!(rep["comparedRows"], 2);
        assert_eq!(rep["totalDivergences"], 1);
        assert_eq!(rep["divergences"][0]["ticket"], "101");
        assert_eq!(rep["divergences"][0]["column"], "Titre");
        assert_eq!(rep["divergences"][0]["firstUtf16Offset"], 16);

        // Mismatched ticket sets must be refused
        let bad = vec![vec!["999".into(), "Autre".into(), "Clos".into()]];
        assert!(compute_divergences(&headers, &left, &headers, &bad).is_err());
    }
}
