//! Stable ticket order, then evidence order. Never enumerate private storage,
//! outbound proposals, superseded versions or unresolved alternatives.
use super::{BAD, Doc, Library, Result, Role, require, team};
use crate::document::corpus::line;
use serde_json::json;
use std::{
    io::{BufWriter, Write},
    path::Path,
};
fn manifest(out: &mut impl Write, at: &str) -> Result<()> {
    line(
        out,
        &json!({"recordType":"manifest","protocol":"glpi-pilot-ticket-library","format":1,"exportedAt":at,"records":["ticket","chunk"]}),
    )
}
fn ticket(out: &mut impl Write, doc: &Doc) -> Result<()> {
    line(
        out,
        &json!({"recordType":"ticket","format":1,"document":doc}),
    )
}
impl Library {
    pub(crate) fn export_corpus(
        &self,
        path: &Path,
        active: Role,
        effective: &dyn Fn() -> Role,
    ) -> Result<String> {
        let check = || {
            require(active, false)?;
            if effective() != active {
                return Err("Export interrompu ou profil modifié.");
            }
            Ok(())
        };
        check()?;
        if !path
            .extension()
            .is_some_and(|ext| ext.eq_ignore_ascii_case("jsonl"))
        {
            return Err(BAD);
        }
        let keys = self.local_ids()?;
        if self.keys("ticket/")?.len() as u64 != self.state.count {
            return Err(BAD);
        }
        let mut chunks = 0;
        // Library owns the exclusively opened redb handle for both passes.
        team::stream_checked(
            path,
            false,
            |file| {
                let mut out = BufWriter::new(file);
                let now: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now().into();
                manifest(
                    &mut out,
                    &now.to_rfc3339_opts(chrono::SecondsFormat::Millis, false),
                )?;
                for fragments in [false, true] {
                    for key in &keys {
                        check()?;
                        let mut doc = self.local_copy(key)?.ok_or(BAD)?;
                        if !self.keys(&format!("alternative/{key}/"))?.is_empty() {
                            doc.mark_disputed()
                        }
                        if fragments {
                            chunks += doc.export_fragments(&mut out, check)?;
                        } else {
                            ticket(&mut out, &doc)?;
                        }
                    }
                }
                out.flush().map_err(|_| team::IO)
            },
            check,
        )?;
        Ok(format!(
            "Export local terminé • {} tickets • {chunks} extraits.",
            keys.len()
        ))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::Value;
    fn fixture() -> Value {
        serde_json::from_str(include_str!("../../../parity/corpus.json")).unwrap()
    }
    fn lines(bytes: &[u8]) -> Vec<Value> {
        std::str::from_utf8(bytes)
            .unwrap()
            .lines()
            .map(|l| serde_json::from_str(l).unwrap())
            .collect()
    }
    const SITE: &str = "https://glpi.invalid/support";
    fn documents() -> Vec<Doc> {
        fixture()["records"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|v| v["recordType"] == "ticket")
            .map(|v| Doc::parse(&v["document"].to_string(), SITE).unwrap())
            .collect()
    }
    #[test]
    fn corpus_exact_record_stream_against_sqlite_export() {
        let data = fixture();
        let docs = documents();
        let rows = data["records"].as_array().unwrap();
        let mut out = vec![];
        manifest(&mut out, rows[0]["exportedAt"].as_str().unwrap()).unwrap();
        for doc in &docs {
            ticket(&mut out, doc).unwrap()
        }
        for doc in &docs {
            doc.export_fragments(&mut out, || Ok(())).unwrap();
        }
        let got = lines(&out);
        assert_eq!(got.len(), rows.len());
        for (i, (a, b)) in got.iter().zip(rows).enumerate() {
            assert_eq!(a, b, "record {i}")
        }
    }
    #[test]
    fn corpus_windows_latest_only_cancellation_and_no_overwrite() {
        use crate::central;
        let dir = std::env::temp_dir().join(team::guid().unwrap());
        std::fs::create_dir(&dir).unwrap();
        let path = dir.join("fictif.jsonl");
        let tech = || Role::Tech;
        {
            let mut db = Library::open(&dir, SITE, tech()).unwrap();
            let mut docs = documents();
            docs.push(docs[0].clone());
            for (i, mut doc) in docs.into_iter().enumerate() {
                let rev = i as i64 + 1;
                db.state.cursor = rev;
                doc.central_revision = rev;
                let rows = Library::revision_rows(
                    &mut db.state,
                    rev,
                    central::Change {
                        document: doc,
                        incoming: None,
                        reason: "fictif".into(),
                    },
                    i < 2,
                )
                .unwrap();
                db.commit(&rows, None, tech).unwrap()
            }
            let checks = std::cell::Cell::new(0);
            assert!(db.export_corpus(&path, Role::User, &tech).is_err());
            assert!(
                db.export_corpus(&path, tech(), &|| {
                    checks.set(checks.get() + 1);
                    if checks.get() < 6 { tech() } else { Role::User }
                })
                .is_err()
            );
            assert!(!path.exists());
            assert_eq!(std::fs::read_dir(&dir).unwrap().count(), 1);
            db.export_corpus(&path, tech(), &tech).unwrap();
            let data = std::fs::read(&path).unwrap();
            let actual = lines(&data);
            assert_eq!(actual.len(), 20);
            assert_eq!(actual[1]["document"]["centralRevision"], 3);
            assert!(db.export_corpus(&path, tech(), &tech).is_err());
            assert_eq!(std::fs::read(&path).unwrap(), data);
        }
        std::fs::remove_dir_all(dir).unwrap()
    }
}
