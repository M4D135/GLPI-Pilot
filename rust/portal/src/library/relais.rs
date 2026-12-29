//! Local exchange file for Relais. The database and its journal stay in memory
//! until every fragment, counter and citation has passed the checks.
use super::{BAD, Library, Result, Role, require, team};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{io::Write, path::Path};
pub(super) mod sqlite;
use sqlite::Db;
const LIMIT: &str = "Limite de taille du fichier Relais dépassée.";
const INVALID: &str = "Fichier Relais incohérent. Aucun document publié.";

#[derive(Default)]
struct Counts {
    total: usize,
    ok: usize,
    excluded: [usize; 5],
    texts: usize,
    bytes: usize,
    solved: usize,
    closed: usize,
    unknown: usize,
}
impl Counts {
    fn preview(&self, site: &str) -> Value {
        let [empty, incomplete, unconfirmed, pending, conflict] = self.excluded;
        let mut message = format!(
            "{} / {} fiches complètes, confirmées et sans conflit.",
            self.ok, self.total
        );
        if self.ok != self.total {
            message.push_str(&format!(" {} fiches exclues. Motifs cumulables • {empty} sans contenu, {incomplete} incomplètes, {unconfirmed} non confirmées, {pending} en attente et {conflict} avec conflit.",self.total-self.ok))
        }
        json!({"installation":site,"sourceTicketCount":self.total,"eligibleTicketCount":self.ok,"excludedTicketCount":self.total-self.ok,"canExport":self.ok>0,
         "missingContentCount":empty,"incompleteCount":incomplete,"unconfirmedCount":unconfirmed,"pendingCount":pending,"conflictCount":conflict,"message":message})
    }
}
fn check_db(db: &Db, totals: &Counts) -> Result<()> {
    let rows=db.run("SELECT (SELECT COUNT(*) FROM relais_tickets),count(*),count(DISTINCT ticket_key) FROM relais_texts",&[])?;
    if rows
        != [vec![
            Some(totals.ok.to_string()),
            Some(totals.texts.to_string()),
            Some(totals.ok.to_string()),
        ]]
        || !db.run("PRAGMA foreign_key_check", &[])?.is_empty()
        || db.run("PRAGMA integrity_check", &[])? != [vec![Some("ok".into())]]
    {
        return Err(INVALID);
    }
    Ok(())
}
impl Library {
    fn relay_db(&self, check: &impl Fn() -> Result<()>) -> Result<(Db, Counts, String)> {
        check()?;
        let site = &self.state.site;
        let mut counts = Counts::default();
        let db = Db::memory()?;
        db.run("BEGIN", &[])?;
        for sql in include_str!("relais/schema.sql")
            .split(';')
            .map(str::trim)
            .filter(|s| !s.is_empty())
        {
            db.run(sql, &[])?;
        }
        let text_sql = format!("INSERT INTO relais_texts VALUES ({})", ["?"; 33].join(","));
        let keys = self.local_ids()?;
        if self.keys("ticket/")?.len() as u64 != self.state.count {
            return Err(INVALID);
        }
        for id in keys {
            check()?;
            let mut d = self.local_copy(&id)?.ok_or(BAD)?;
            d.validate(site)?;
            if !self.keys(&format!("alternative/{id}/"))?.is_empty() {
                d.mark_disputed()
            }
            counts.total += 1;
            let mut flags = d.relay_flags();
            flags[3] |= self
                .keys(&format!("pending/{id}"))?
                .contains(&format!("pending/{id}"));
            for (counter, flag) in counts.excluded.iter_mut().zip(flags) {
                *counter += usize::from(flag)
            }
            if flags.contains(&true) {
                continue;
            }
            counts.ok += 1;
            match d.seed.status_code {
                Some(5) => counts.solved += 1,
                Some(6) => counts.closed += 1,
                Some(1..=4) => {}
                _ => counts.unknown += 1,
            }
            db.run("INSERT INTO relais_tickets VALUES(?,?,'selected','selected','collecting-session',1,1,0,1,0)",&[json!(site),json!(d.key)])?;
            d.relay_rows(|row| {
                check()?;
                counts.texts += 1;
                // Include field names and metadata in a conservative upper bound.
                counts.bytes += serde_json::to_vec(row).map_err(|_| BAD)?.len() + 1024;
                if counts.texts > 200_000 || counts.bytes > 256 * 1024 * 1024 {
                    return Err(LIMIT);
                }
                db.run(&text_sql, row)?;
                Ok(())
            })?;
        }
        check()?;
        let now = team::stamp();
        let mut totals = vec![
            json!(env!("CARGO_PKG_VERSION")),
            json!(now),
            json!(site),
            json!(counts.ok),
            json!(counts.texts),
            json!(counts.total),
            json!(counts.total - counts.ok),
        ];
        totals.extend(counts.excluded.map(Value::from));
        db.run("INSERT INTO relais_manifest VALUES(1,'glpi-pilot-relais',1,1,?,?,?,'installation-admissible',1,?,?,?,?,?,?,?,?,?)",&totals)?;
        db.run("COMMIT", &[])?;
        check_db(&db, &counts)?;
        Ok((db, counts, now))
    }

    pub(crate) fn export_relais(
        &self,
        dest: &Path,
        role: Role,
        check: impl Fn() -> Result<()>,
    ) -> Result<Value> {
        require(role, false)?;
        check()?;
        if !dest
            .extension()
            .is_some_and(|s| s.eq_ignore_ascii_case("relais"))
            || dest.try_exists().map_err(|_| BAD)?
        {
            return Err(INVALID);
        }
        let (db, c, at) = self.relay_db(&check)?;
        let mut result = c.preview(&self.state.site);
        check()?;
        if c.ok == 0 {
            return Ok(
                json!({"kind":"relais-export","cancelled":false,"exported":false,"message":result["message"],"preview":result}),
            );
        }
        db.image(|bytes|{
            if !bytes.starts_with(b"SQLite format 3\0"){return Err(INVALID)}
            let mut hash=Sha256::new();
            team::stream_checked(dest,false,|f|{
                for block in bytes.chunks(256*1024){
                    check()?;
                    f.write_all(block).map_err(|_|team::IO)?;
                    hash.update(block);
                }
                Ok(())
            },&check)?;
            result.as_object_mut().ok_or(BAD)?.extend(json!({"path":dest,"exportedAt":at,"ticketCount":c.ok,"textCount":c.texts,
             "fileBytes":bytes.len(),"sha256":format!("{:X}",hash.finalize()),"solvedTickets":c.solved,"closedTickets":c.closed,"unknownStatusTickets":c.unknown,
             "remainingFragments":200_000-c.texts}).as_object().ok_or(BAD)?.clone());
            Ok(json!({"kind":"relais-export","cancelled":false,"exported":true,"message":format!("{} fiches et {} fragments vérifiés pour Relais.",c.ok,c.texts),"result":result}))
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::document::Doc;
    use std::fs;
    #[test]
    fn actual_windows_sqlite_schema_rows_citations_and_cancellation() {
        let expected: Value =
            serde_json::from_str(include_str!("../../../parity/relais-exchange.json")).unwrap();
        let data: Value =
            serde_json::from_str(include_str!("../../../parity/corpus.json")).unwrap();
        let site = "https://glpi.invalid/support";
        let role = Role::Tech;
        let dir = std::env::temp_dir().join(team::guid().unwrap());
        let db = Library::open(&dir, site, role).unwrap();
        let path = dir.join("Fiches été.relais");
        assert!(db.export_relais(&path, Role::User, || Ok(())).is_err());
        assert_eq!(
            db.export_relais(&path, role, || Ok(())).unwrap()["exported"],
            false
        );
        assert!(!path.exists());
        for v in data["records"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|v| v["recordType"] == "ticket")
        {
            let doc = Doc::parse(&v["document"].to_string(), site).unwrap();
            let key = format!("import/{}", doc.seed.ticket.id);
            db.commit(
                &[(key.clone(), super::super::encoded(&key, &doc).unwrap())],
                None,
                || role,
            )
            .unwrap();
        }
        let (sql, counts, _) = db.relay_db(&|| Ok(())).unwrap();
        assert_eq!(counts.preview(site), expected["preview"]);
        for (table, order) in [
            ("tickets", "ticket_key"),
            ("texts", "ticket_key,source_path"),
        ] {
            let values = expected[table].as_array().unwrap();
            let actual = sql
                .run(
                    &format!("SELECT * FROM ticket_library_knowledge_v1_{table} ORDER BY {order}"),
                    &[],
                )
                .unwrap();
            assert_eq!(actual.len(), values.len());
            for (record, row) in values.iter().zip(actual) {
                let columns = record.as_object().unwrap();
                assert_eq!(row.len(), columns.len());
                for ((name, value), cell) in columns.iter().zip(row) {
                    let wanted = match value {
                        Value::Null => None,
                        Value::String(s) => Some(s.clone()),
                        other => Some(other.to_string()),
                    };
                    assert_eq!(cell, wanted, "{table} {name}");
                }
            }
        }
        let calls = std::cell::Cell::new(0);
        let guard = || {
            calls.set(calls.get() + 1);
            if calls.get() >= 9 {
                Err("interrompu")
            } else {
                Ok(())
            }
        };
        assert_eq!(db.export_relais(&path, role, guard), Err("interrompu"));
        assert!(!path.exists());
        let r = db.export_relais(&path, role, || Ok(())).unwrap();
        let bytes = fs::read(&path).unwrap();
        assert_eq!(r["result"]["textCount"], 14);
        assert_eq!(
            r["result"]["sha256"],
            format!("{:X}", Sha256::digest(&bytes))
        );
        assert!(db.export_relais(&path, role, || Ok(())).is_err());
        if let Some(target) = std::env::var_os("GLPI_TEST_RELAIS_OUT") {
            let mut file = fs::File::create_new(target).unwrap();
            file.write_all(&bytes).unwrap();
        }
        drop(db);
        fs::remove_dir_all(dir).unwrap();
    }
}
