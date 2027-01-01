//! The local page can request a diagnostic only for its active run. Closing
//! the online source drops the sealed payload along with the table.
use super::{
    divergences::{self, Report},
    *,
};
use crate::workspace;

pub(super) struct Capture {
    run: String,
    summary: Value,
    protected: Option<Vec<u8>>,
    page_total: Option<usize>,
}

impl Capture {
    fn new(run: String, report: Option<Report>, role: Role) -> Local<Self> {
        if role == Role::User {
            return Err(PROFILE);
        }
        let summary = report.as_ref().map(Report::summary).unwrap_or(Value::Null);
        let protected = if let Some(r) = report.filter(|_| summary["divergenceTotalCount"] != 0) {
            let bytes = r.export(&json!({"revision":0}), 0, &run, role)?;
            let doc: Value = serde_json::from_slice(&bytes).map_err(|_| team::IO)?;
            Some(workspace::sealed(&(role, doc))?)
        } else {
            None
        };
        Ok(Self {
            run,
            summary,
            protected,
            page_total: None,
        })
    }
    pub(super) fn describe(&self, meta: &mut Value, rows: usize) {
        meta["status"] = json!(format!("Recherche affichée · {rows} tickets"));
        meta["provenance"]["runId"] = json!(self.run);
        meta["provenance"]["method"] = json!(if self.summary.is_null() {
            "displayed-list"
        } else {
            "native-csv"
        });
        if let Some(total) = self.page_total {
            meta["status"] = json!(format!("Page affichée · {rows} tickets sur {total}"));
            meta["complete"] = json!(rows == total);
            meta["expectedTotal"] = json!(total);
            meta["provenance"]["method"] = json!("displayed-page");
            meta["quality"]["allPagesRequested"] = json!(false);
            meta["quality"]["expectedRows"] = json!(total);
            meta["quality"]["rowCountVerified"] = json!(rows == total);
            meta["quality"]["finalTotalVerified"] = json!(rows == total);
        }
        if let Some(fields) = self.summary.as_object() {
            let q = &mut meta["quality"];
            for (key, value) in fields {
                q[key] = value.clone()
            }
            q["representationVerified"] = json!(self.summary["divergenceTotalCount"] == 0);
        }
    }
}

fn action(
    loaded: bool,
    capture: Option<&Capture>,
    a: &Value,
    rev: u64,
    role: Role,
    export: bool,
    save: impl FnOnce(&str, &[u8]) -> Local<Option<String>>,
) -> Local<Value> {
    divergences::authorize(a, rev, role)?;
    if !loaded {
        return Err(quality::EMPTY);
    }
    let Some(c) = capture else {
        return divergences::absent(a, rev, role, false, export);
    };
    let name = c.summary["divergenceReportName"]
        .as_str()
        .unwrap_or_default();
    let Some(protected) = &c.protected else {
        return divergences::absent(a, rev, role, !name.is_empty(), export);
    };
    let (owner, doc): (Value, Value) = workspace::unseal(protected)?;
    if owner != json!(role) {
        return Err(PROFILE);
    }
    let report = Report::restore(name, &serde_json::to_vec(&doc).map_err(|_| team::IO)?)?;
    if !export {
        return report.read(a, rev, &c.run, role);
    }
    let bytes = report.export(a, rev, &c.run, role)?;
    Ok(match save(name, &bytes)? {
        None => json!({"cancelled":true}),
        Some(path) => json!({"cancelled":false,"path":path}),
    })
}

impl State {
    pub(in crate::ui::original) fn mark_single_page(&mut self, total: usize) -> Local<()> {
        let file = self.file.as_mut().ok_or(PROFILE)?;
        if file.table.rows().len() > total {
            return Err(PROFILE);
        }
        file.displayed.as_mut().ok_or(PROFILE)?.page_total = Some(total);
        Ok(())
    }
    pub(in crate::ui::original) fn install_displayed(
        &mut self,
        home: &str,
        table: List,
        scope: String,
        run: String,
        report: Option<Report>,
        role: Role,
    ) -> Local<()> {
        let capture = Capture::new(run, report, role)?;
        let mut next = LocalFileState::new("Recherche affichée".into(), table, false);
        next.browser = Some(home.into());
        next.fingerprint = Some(scope);
        next.displayed = Some(capture);
        *self = Self {
            file: Some(next),
            ..Self::default()
        };
        Ok(())
    }
    pub(in crate::ui::original) fn diagnostic(
        &self,
        demo: bool,
        a: &Value,
        rev: u64,
        role: Role,
        export: bool,
        save: impl FnOnce(&str, &[u8]) -> Local<Option<String>>,
    ) -> Local<Value> {
        action(
            demo || self.file.is_some(),
            self.file.as_ref().and_then(|f| f.displayed.as_ref()),
            a,
            rev,
            role,
            export,
            save,
        )
    }
}
/// Protect a user's existing destination if it changes while the save
/// confirmation is open. Never follow a link at the destination.
fn write_export(
    target: &std::path::Path,
    bytes: &[u8],
    confirm: impl FnOnce(bool) -> bool,
    check: impl Fn() -> Local<()>,
) -> Local<bool> {
    let state = || match target.symlink_metadata() {
        Ok(_) => Ok(Some(crate::hash(team::read(target, 8 << 20)?))),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(None),
        Err(_) => Err(team::IO),
    };
    check()?;
    let before = state()?;
    if !confirm(before.is_some()) {
        return Ok(false);
    }
    check()?;
    team::write_checked(target, bytes, before.is_some(), || {
        if state()? != before {
            return Err(
                "Le fichier a changé pendant la confirmation. Choisissez à nouveau la destination.",
            );
        }
        check()
    })?;
    Ok(true)
}
impl Host {
    pub(super) fn diagnostic_action(&self, win: &Window, op: &str, a: &Value) -> Local<Value> {
        if self.journal.active() {
            return Err(PROFILE);
        }
        let epoch = policy::generation();
        let rev = self.revision;
        let check = || {
            if policy::blocked()
                || policy::profile() != self.profile
                || policy::generation() != epoch
            {
                return Err(PROFILE);
            }
            if self.revision != rev {
                return Err(grid::REVISION);
            }
            Ok(())
        };
        check()?;
        self.records_cache.diagnostic(
            self.demo.is_some(),
            a,
            rev,
            self.profile.active(),
            op == "records.divergences.export",
            |name, bytes| {
                if self.check {
                    return Ok(None);
                }
                let path = match files::dialog(
                    win,
                    Some("json"),
                    name,
                    "Diagnostic JSON (*.json)\0*.json\0",
                ) {
                    Ok(p) => p,
                    Err("Choix annulé.") => return Ok(None),
                    Err(e) => return Err(e),
                };
                check()?;
                let file = path.to_str().ok_or(team::IO)?;
                let target = metrics::file_path(file, "json")?;
                if !write_export(
                    target,
                    bytes,
                    |exists| {
                        let verb = if exists {
                            "Remplacer le fichier par le diagnostic d’écarts en clair"
                        } else {
                            "Enregistrer le diagnostic d’écarts en clair"
                        };
                        win.confirm(&format!("{verb} ?\n{file}"))
                    },
                    check,
                )? {
                    return Ok(None);
                }
                Ok(Some(file.to_owned()))
            },
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use divergences::Cell;

    #[test]
    fn cancelled_changed_and_blocked_exports_preserve_the_destination() {
        let path = std::env::temp_dir().join(format!("glpi-{}.json", team::guid().unwrap()));
        assert!(write_export(&path, b"first", |exists| !exists, || Ok(())).unwrap());
        assert!(!write_export(&path, b"cancelled", |exists| !exists, || Ok(())).unwrap());
        assert_eq!(std::fs::read(&path).unwrap(), b"first");
        assert!(
            write_export(
                &path,
                b"wrong",
                |_| {
                    std::fs::write(&path, b"concurrent").unwrap();
                    true
                },
                || Ok(())
            )
            .is_err()
        );
        let access = std::cell::Cell::new(true);
        assert!(
            write_export(
                &path,
                b"blocked",
                |_| {
                    access.set(false);
                    true
                },
                || access.get().then_some(()).ok_or(PROFILE)
            )
            .is_err()
        );
        assert_eq!(std::fs::read(&path).unwrap(), b"concurrent");
        assert!(write_export(&path, b"last", |exists| exists, || Ok(())).unwrap());
        assert_eq!(std::fs::read(&path).unwrap(), b"last");
        std::fs::remove_file(path).unwrap();
    }
    #[test]
    fn published_diagnostic_answers_document_and_errors() {
        let data: Value = serde_json::from_str(include_str!(
            "../../../../../parity/differences-session.json"
        ))
        .unwrap();
        let run = data["run"].as_str().unwrap();
        let mut report = Report::new(run, data["instant"].as_str().unwrap()).unwrap();
        assert_eq!(report.name(), data["name"]);
        for (i, c) in data["cells"].as_array().unwrap().iter().enumerate() {
            let s = |k: &str| c[k].as_str().unwrap();
            let n = |k: &str| c[k].as_u64().unwrap() as usize;
            report
                .add(
                    if i % 2 == 0 { "initial" } else { "final" },
                    Cell {
                        ticket_id: s("TicketId"),
                        display_row: n("DisplayRow"),
                        csv_row: n("CsvRow"),
                        display_column: n("DisplayColumn"),
                        csv_column: n("CsvColumn"),
                        display_header: s("DisplayHeader"),
                        csv_header: s("CsvHeader"),
                        role: s("Role"),
                        raw_display: s("RawDisplay"),
                        raw_csv: s("RawCsv"),
                        category: s("Category"),
                        display_cell_missing: c["DisplayCellMissing"] == true,
                        csv_cell_missing: c["CsvCellMissing"] == true,
                    },
                )
                .unwrap();
        }
        let mut capture = Capture::new(run.into(), Some(report), Role::Tech).unwrap();
        let a = json!({"revision":5});
        let read = |role| action(true, Some(&capture), &a, 5, role, false, |_, _| panic!());
        assert_eq!(read(Role::Admin), Err(PROFILE));
        assert_eq!(read(Role::User), Err(PROFILE));
        for (i, c) in data["calls"].as_array().unwrap().iter().enumerate() {
            let state = c["state"].as_str().unwrap();
            if state == "mismatch" {
                capture.run = "77777777".into()
            }
            if state == "missing" {
                capture.run = run.into();
                capture.protected = None
            }
            let input = json!({"revision":if c["stale"]==true{4}else{5},"path":"ignored"});
            let mut document = Value::Null;
            let response = action(
                state != "none",
                (!matches!(state, "none" | "empty")).then_some(&capture),
                &input,
                5,
                Role::Tech,
                c["export"] == true,
                |name, bytes| {
                    assert_eq!(name, data["name"]);
                    if c["cancel"] == true {
                        return Ok(None);
                    }
                    document = serde_json::from_slice(bytes).unwrap();
                    Ok(Some("checked".into()))
                },
            );
            assert_eq!(
                response.as_ref().err().copied().unwrap_or_default(),
                c["error"],
                "error {i}"
            );
            assert_eq!(response.unwrap_or(Value::Null), c["answer"], "answer {i}");
            assert_eq!(document, c["document"], "export {i}");
            assert_eq!(c["delta"], 0);
        }
    }
}
