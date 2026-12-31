//! Save only an explicit projection of the current list. Use raw values, never
//! the truncated 2,000-character bridge preview. No page-supplied path.
use super::*;
use glpi_pilot::copies::lists::ExcelValue;

struct Export {
    format: &'static str,
    bytes: Vec<u8>,
    rows: usize,
    columns: usize,
    truncated: usize,
}
impl LocalFileState {
    fn prepare_query_export(&self, a: &Value, session: &Value, rev: u64) -> Local<Export> {
        let state = self
            .queries
            .as_ref()
            .ok_or("Cette prévisualisation est périmée. Relancez la requête.")?;
        let (name, table) = state.projection(&self.table, a, rev)?;
        let mut projection = Self::new(name, table, self.test_mode);
        projection.loaded_at.clone_from(&self.loaded_at);
        projection.browser.clone_from(&self.browser);
        let mut options = json!({"revision":rev});
        if let Some(format) = a.get("format").filter(|f| !f.is_null()) {
            options["format"] = format.clone();
        }
        projection.encode(&options, session, true)
    }
    pub(super) fn archive_bytes(&self, format: &str) -> Local<Vec<u8>> {
        let src = self.describe(json!({"revision":0}), false);
        if self.archive.is_none() {
            return Err(UNAVAILABLE);
        }
        Ok(self
            .encode(&json!({"revision":0,"format":format}), &src, false)?
            .bytes)
    }
    fn prepare_export(&self, a: &Value, session: &Value) -> Local<Export> {
        self.encode(a, session, false)
    }
    fn encode(&self, a: &Value, session: &Value, query: bool) -> Local<Export> {
        if !a["revision"].is_u64() || a["revision"] != session["revision"] {
            return Err(grid::REVISION);
        }
        let format = match a.get("format").map(Value::as_str) {
            None | Some(Some("xlsx")) => "xlsx",
            Some(Some("csv")) => "csv",
            _ => return Err("Format d’export inconnu."),
        };
        let view = a
            .get("view")
            .map_or(Some(false), Value::as_bool)
            .ok_or(UNAVAILABLE)?;
        let rows = if view {
            grid::selected_rows(&self.table, a, &self.mapping)?
        } else {
            (0..self.table.rows().len()).collect()
        };
        let columns: Vec<usize> = if view && self.views.has_columns(&self.table.headers) {
            let mut shown: Vec<_> = self
                .views
                .columns
                .iter()
                .filter(|c| c["visible"] == true)
                .collect();
            shown.sort_by_key(|c| c["displayIndex"].as_u64());
            shown
                .iter()
                .map(|c| {
                    c["sourceIndex"]
                        .as_u64()
                        .map(|i| i as usize)
                        .ok_or(UNAVAILABLE)
                })
                .collect::<Local<_>>()?
        } else {
            (0..self.table.headers.len()).collect()
        };
        let date =
            chrono::DateTime::parse_from_rfc3339(&self.loaded_at).map_err(|_| UNAVAILABLE)?;
        let complete = !view && session["complete"] == true;
        let info = vec![
            ("Application", "GLPI Pilot".into()),
            (
                "Tableau",
                if view {
                    format!("{} · vue filtrée", self.name)
                } else {
                    self.name.clone()
                },
            ),
            ("Source", self.browser.clone().unwrap_or_default()),
            (
                "Date de l’extraction",
                date.format("%Y-%m-%d %H:%M:%S %:z").to_string(),
            ),
            (
                "Périmètre demandé",
                if query {
                    format!("Résultat de requête · {}", self.name)
                } else if view {
                    "Vue locale filtrée".into()
                } else if self.browser.is_some() {
                    "Tickets tous statuts hors corbeille".into()
                } else {
                    "Liste privée".into()
                },
            ),
            ("Tri observé", "Non exposé par la page".into()),
            (
                "Reprise",
                if self.cached {
                    "Cache local"
                } else {
                    "Nouvelle collecte"
                }
                .into(),
            ),
            ("Durées par étape (s)", String::new()),
            (
                "État",
                if complete {
                    "Complet pour le périmètre demandé"
                } else {
                    "Partiel / exhaustivité non confirmée"
                }
                .into(),
            ),
            (
                "Détail",
                if view || query {
                    String::new()
                } else {
                    session["status"].as_str().unwrap_or_default().into()
                },
            ),
            (
                "Pages lues",
                if query {
                    "0".into()
                } else {
                    session["pages"].as_u64()
                        .map_or_else(|| "Non renseigné".into(), |n| n.to_string())
                },
            ),
            ("Lignes exportées", rows.len().to_string()),
            ("Colonnes exportées", columns.len().to_string()),
            (
                "Total annoncé",
                if complete && !query {
                    rows.len().to_string()
                } else {
                    "Non renseigné".into()
                },
            ),
            (
                "Type des cellules",
                "Texte : les identifiants, zéros initiaux et valeurs commençant par = sont conservés sans exécution de formule.".into(),
            ),
        ];
        let id = self.mapping.indices(&self.table.headers).get("id").copied();
        let mut kinds = vec!["text"; self.table.headers.len()];
        // The original Query export never passes a type converter, even
        // for hierarchy counts. Grid exports intentionally do.
        if !query && self.archive.is_none() && format == "xlsx" {
            for &k in &columns {
                if k >= kinds.len() {
                    return Err(UNAVAILABLE);
                }
                if Some(k) != id {
                    kinds[k] = grid::detect(
                        rows.iter().map(|&i| self.table.rows()[i][k].as_str()),
                        &self.mapping,
                    );
                }
            }
        }
        let typed = |k: usize, s: &str| {
            let raw = s.trim();
            match kinds[k] {
                "date" if grid::full_date(raw, &self.mapping) => self
                    .mapping
                    .date(raw)
                    .or_else(|| self.mapping.date(&raw.replacen('.', "/", 2)))
                    .map(ExcelValue::Date),
                "number" if safe_decimal(raw) => {
                    self.mapping.preview_number(raw).map(ExcelValue::Number)
                }
                _ => None,
            }
        };
        let (bytes, truncated) = self
            .table
            .record_export(&rows, &columns, format, info, date, typed)?;
        Ok(Export {
            bytes,
            truncated,
            format,
            rows: rows.len(),
            columns: columns.len(),
        })
    }
}
fn safe_decimal(raw: &str) -> bool {
    use std::sync::LazyLock;
    static QUANTITY: LazyLock<regex::Regex> = LazyLock::new(|| {
        regex::Regex::new(r"^-?([0-9]{1,3}([\s.,'’][0-9]{3})+|[0-9]+)([.,][0-9]+)?$").unwrap()
    });
    !(raw.starts_with('0') && raw.as_bytes().get(1).is_some_and(u8::is_ascii_digit))
        && raw.bytes().filter(u8::is_ascii_digit).count() <= 15
        && QUANTITY.is_match(raw)
}
impl Host {
    pub(in crate::ui::original) fn export_grid(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        a: &Value,
        query: bool,
    ) -> Local<Value> {
        if self.profile.active() == Role::User || self.demo.is_some() || self.journal.active() {
            return Err(PROFILE);
        }
        let epoch = policy::generation();
        let verify = json!({"revision":a["revision"],"runId":a["runId"],"limit":1});
        if query {
            self.source_query("queries.results", &verify)?;
        } else if a["revision"] != self.revision {
            return Err(grid::REVISION);
        }
        if !query && a["view"] == true {
            self.prepare_grid("records.list", a)?;
        }
        let source = self
            .records_cache
            .file
            .as_ref()
            .ok_or("Aucun relevé chargé.")?;
        let filtered = if !query && a["view"] == true {
            source.scoped(a, &self.settings.value, self.revision)?
        } else {
            None
        };
        let export = if query {
            source.prepare_query_export(a, &self.current(), self.revision)?
        } else {
            source.prepare_export(filtered.as_ref().unwrap_or(a), &self.current())?
        };
        let cancel = || json!({"cancelled":true,"saved":false,"preparedRows":export.rows,"preparedColumns":export.columns,"preparedBytes":export.bytes.len()});
        if self.check {
            return Ok(cancel());
        }
        let filter = if export.format == "csv" {
            "CSV\0*.csv\0"
        } else {
            "Classeur Excel\0*.xlsx\0"
        };
        let proposed = format!(
            "GLPI-{}.{}",
            if query {
                "requete"
            } else if source.test_mode {
                "simulation"
            } else {
                "tickets"
            },
            export.format
        );
        let path = match files::dialog(win, Some(export.format), &proposed, filter) {
            Ok(path) => path,
            Err("Choix annulé.") => return Ok(cancel()),
            Err(e) => return Err(e),
        };
        let name = path.to_str().ok_or(team::IO)?;
        let target = metrics::file_path(name, export.format)?;
        if !web.confirming(id, || {
            win.confirm(&format!(
                "Créer un nouveau fichier en clair contenant {} lignes et {} colonnes ?\n{name}",
                export.rows, export.columns
            ))
        }) {
            return Ok(cancel());
        }
        team::write_checked(target, &export.bytes, false, || {
            if policy::blocked()
                || policy::profile() != self.profile
                || policy::generation() != epoch
                || web.local_source().is_none()
                || self.change
                || a["revision"] != self.revision
            {
                return Err(PROFILE);
            }
            self.check_live_grid(web)?;
            if query {
                self.source_query("queries.results", &verify)?;
            }
            Ok(())
        })?;
        if query {
            return Ok(json!({"path":name,"rows":export.rows,"hierarchy":a["hierarchy"]==true}));
        }
        Ok(
            json!({"cancelled":false,"saved":true,"path":name,"rows":export.rows,"columns":export.columns,"truncatedCells":export.truncated}),
        )
    }
}
#[cfg(test)]
pub(super) mod tests {
    use super::*;
    use std::io::{Cursor, Read};
    fn part(zip: &mut zip::ZipArchive<Cursor<&[u8]>>, name: &str) -> String {
        let mut text = String::new();
        zip.by_name(name)
            .unwrap()
            .read_to_string(&mut text)
            .unwrap();
        text
    }
    pub(in crate::ui::original::records_cache) fn check_cells(
        bytes: &[u8],
        case: &Value,
    ) -> String {
        let mut zip = zip::ZipArchive::new(Cursor::new(bytes)).unwrap();
        assert_eq!(zip.len(), 9);
        let xml = part(&mut zip, "xl/worksheets/sheet1.xml");
        let doc = roxmltree::Document::parse(&xml).unwrap();
        assert!(!doc.descendants().any(|r| r.has_tag_name("f")));
        let cells: Vec<_> = doc
            .descendants()
            .filter(|n| n.has_tag_name("c"))
            .map(|c| {
                let value = c
                    .descendants()
                    .find(|r| r.has_tag_name("t") || r.has_tag_name("v"))
                    .and_then(|r| r.text())
                    .unwrap_or_default();
                json!({"address":c.attribute("r"),"style":c.attribute("s"),"value":value})
            })
            .collect();
        assert_eq!(json!(cells), case["cells"]);
        assert_eq!(
            doc.descendants()
                .find(|r| r.has_tag_name("autoFilter"))
                .unwrap()
                .attribute("ref"),
            case["filter"].as_str()
        );
        part(&mut zip, "xl/worksheets/sheet2.xml")
    }
    fn check_book(bytes: &[u8], case: &Value) {
        let meta = check_cells(bytes, case);
        let info = roxmltree::Document::parse(&meta).unwrap();
        let labels: Vec<_> = info
            .descendants()
            .filter(|r| r.has_tag_name("row"))
            .map(|r| {
                r.descendants()
                    .find(|t| t.has_tag_name("t"))
                    .unwrap()
                    .text()
                    .unwrap()
            })
            .collect();
        assert_eq!(json!(labels), case["labels"]);
    }
    #[test]
    fn original_640_exports_hierarchy_groups_contributions_and_selected_rows() {
        let c: Value =
            serde_json::from_str(include_str!("../../../../../parity/packs-session.json")).unwrap();
        let data = List::from_snapshot(
            serde_json::from_value(c["headers"].clone()).unwrap(),
            serde_json::from_value(c["rows"].clone()).unwrap(),
        )
        .unwrap();
        let mut file = LocalFileState::new("Exemple.csv".into(), data, false);
        let rev = c["revision"].as_u64().unwrap();
        let session = file.describe(home::session(rev), false);
        file.mapping = demo::correspondance::State::restored(
            &json!({"columnMappings":{"assignee":"Technicien"}}),
        )
        .unwrap();
        let mut state = demo::requetes::State::original();
        let mut operation = |op: &str, a: Value| {
            state
                .with_source(Some(&file.table), &file.mapping, &session, op, &a, rev)
                .unwrap()
        };
        let run = operation(
            "queries.preview",
            json!({"query":c["query"],"revision":rev}),
        );
        let page = operation(
            "queries.results",
            json!({"revision":rev,"runId":run["runId"],"hierarchy":true}),
        );
        assert_eq!(page["total"], c["groups"]["total"]);
        for (i, row) in c["groups"]["rows"].as_array().unwrap().iter().enumerate() {
            let mut item = page["rows"][i].clone();
            assert_eq!(item["value"].as_f64(), row["value"].as_f64());
            item["value"] = row["value"].clone();
            assert_eq!(item, *row);
        }
        file.queries = Some(state);
        for (i, test) in c["outputs"].as_array().unwrap().iter().enumerate() {
            let mut a = test["a"].clone();
            a["runId"] = if i % 5 == 3 {
                json!("périmé")
            } else {
                run["runId"].clone()
            };
            a["view"] = json!(true);
            a["search"] = json!("Ne doit pas refiltrer");
            let result = file.prepare_query_export(&a, &session, rev);
            if let Some(error) = test["error"].as_str() {
                assert_eq!(result.err(), Some(error));
            } else {
                let export = result.unwrap();
                if test["cancelled"] == true {
                    assert!(!export.bytes.is_empty());
                    continue;
                }
                assert_eq!(test["count"], export.rows);
                if export.format == "csv" {
                    assert_eq!(test["csv"], std::str::from_utf8(&export.bytes).unwrap());
                } else {
                    check_book(&export.bytes, test);
                }
            }
        }
    }
    pub(in crate::ui::original::records_cache) fn from_map(
        file: &LocalFileState,
        revision: u64,
        args: &Value,
        case: &Value,
    ) {
        let session = file.describe(home::session(revision), false);
        let result = file.prepare_export(args, &session);
        if let Some(error) = case["error"].as_str() {
            assert_eq!(result.err(), Some(error));
            return;
        }
        let output = result.unwrap();
        assert_eq!(case["count"], output.truncated);
        if output.format == "csv" {
            assert_eq!(case["csv"].as_str().unwrap().as_bytes(), output.bytes);
        } else {
            check_book(&output.bytes, case);
        }
    }
    #[test]
    fn original_640_exports_typed_cells_visible_order_basket_and_empty_views() {
        let data: Value =
            serde_json::from_str(include_str!("../../../../../parity/exports-session.json"))
                .unwrap();
        let table = List::from_snapshot(
            serde_json::from_value(data["headers"].clone()).unwrap(),
            serde_json::from_value(data["rows"].clone()).unwrap(),
        )
        .unwrap();
        let mut file = LocalFileState::new("Exemple.csv".into(), table, false);
        let rev = data["revision"].as_u64().unwrap();
        let s = file.describe(home::session(rev), false);
        file.grid_request(
            "records.columns",
            &json!({"revision":rev,"columns":data["columns"]}),
            &s,
            rev,
        )
        .unwrap();
        file.table.add(&[0, 2, 3]).unwrap();
        for case in data["calls"].as_array().unwrap() {
            let result = file.prepare_export(&case["a"], &s);
            if let Some(err) = case["error"].as_str() {
                assert_eq!(result.err(), Some(err));
                continue;
            }
            let out = result.unwrap();
            if case["cancelled"] == true {
                continue;
            }
            assert_eq!(case["count"], out.truncated);
            if out.format == "csv" {
                assert_eq!(case["csv"].as_str().unwrap().as_bytes(), out.bytes)
            } else {
                check_book(&out.bytes, case);
            }
        }
    }
    #[test]
    fn team_and_personal_projection_restrict_both_export_formats() {
        let v: Value =
            serde_json::from_str(include_str!("../../../../../parity/people-session.json"))
                .unwrap();
        let data = &v[2];
        let table = List::from_snapshot(
            serde_json::from_value(data["headers"].clone()).unwrap(),
            serde_json::from_value(data["rows"].clone()).unwrap(),
        )
        .unwrap();
        let mut file = LocalFileState::new("Exemple.csv".into(), table, false);
        file.mapping = demo::correspondance::State::restored(
            &json!({"columnMappings":{"assignee":"Attribution","group":"Équipes"}}),
        )
        .unwrap();
        let session = file.describe(home::session(7), false);
        let settings = json!({"dashboard":{"business":{"weatherRules":[{"kind":"team","id":"local","values":["Nord","Sud"]}]},"personalTechnician":"Luc Brun"}});
        file.table.add(&[1, 2, 4, 5]).unwrap();
        for format in ["csv", "xlsx"] {
            let a = json!({"revision":7,"format":format,"basketOnly":true,"focusKeys":["group:Sud","team:local"],"mine":true,"view":true});
            let args = file.scoped(&a, &settings, 7).unwrap().unwrap();
            let out = file.prepare_export(&args, &session).unwrap();
            assert_eq!(out.rows, 1);
            let text = if format == "csv" {
                String::from_utf8(out.bytes).unwrap()
            } else {
                let mut zip = zip::ZipArchive::new(Cursor::new(out.bytes.as_slice())).unwrap();
                part(&mut zip, "xl/worksheets/sheet1.xml")
            };
            assert!(text.contains("Gamma"));
            for forbidden in ["Alpha", "Bêta", "Delta", "Epsilon", "Zêta"] {
                assert!(!text.contains(forbidden));
            }
        }
    }
    #[test]
    fn export_projects_beyond_one_page_without_the_preview_cutoff() {
        let long = "🖥".repeat(1600);
        let rows = (0..603)
            .map(|i| {
                vec![
                    i.to_string(),
                    if i == 602 {
                        long.clone()
                    } else {
                        "=1+1".into()
                    },
                ]
            })
            .collect();
        let table = List::from_snapshot(vec!["ID".into(), "Texte".into()], rows).unwrap();
        let file = LocalFileState::new("Exemple.csv".into(), table, false);
        let s = file.describe(home::session(3), false);
        let a = json!({"view":true,"limit":1,"offset":5,"revision":3,"format":"csv"});
        let out = file.prepare_export(&a, &s).unwrap();
        assert_eq!(out.rows, 603);
        let csv = String::from_utf8(out.bytes).unwrap();
        assert_eq!(csv.lines().count(), 604);
        assert!(csv.contains(&long) && csv.contains("\"'=1+1\""));
        assert!(
            !safe_decimal("00032") && !safe_decimal("1234567890123456") && !safe_decimal("+65")
        );
    }
}
