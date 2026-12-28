//! Optional local storage. Never retain row offsets outside their original
//! verified read. A new window must explicitly reattach its own context.
use super::*;
use crate::{team, workspace};
use sha2::{Digest, Sha256};
use std::path::{Path, PathBuf};
const CHANGED: &str = "Journal modifié dans une autre fenêtre ou lecture plus ancienne. Fermez le journal et reprenez le dernier relevé.";
const BAD: &str = "Journal local incohérent. Aucune modification enregistrée.";
const CAP: usize = 16 * 1024 * 1024;
pub const ACTIONS: &[&str] = &[
    "Alertes • ouvrir ou créer le journal chiffré…",
    "Alertes • fermer le journal…",
    "Alertes • historique d’un incident",
];
pub fn hint(op: usize) -> &'static str {
    match op {
        109 => {
            "Ouvrir pour cette série. À défaut de journal existant, créer le journal local avec les règles et incidents en mémoire. Les nouveaux changements seront enregistrés."
        }
        110 => {
            "Fermer le journal et repartir avec une série vide en mémoire. La copie chiffrée reste disponible sur ce poste."
        }
        _ => {
            "Saisissez le numéro local de l’incident. Les événements antérieurs n’ouvrent aucun ticket."
        }
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Snapshot {
    key: String,
    revision: u64,
    captured: u64,
    board: Board,
}
pub struct Journal {
    path: PathBuf,
    key: String,
    revision: u64,
}
impl Rule {
    fn valid(&self) -> bool {
        let Some((key, _)) = METRICS.get(self.metric) else {
            return false;
        };
        let line = format!(
            "{};{};{};{};{};{};{};{}",
            self.name,
            key,
            self.op,
            self.threshold,
            self.mode,
            self.repeats,
            self.min,
            self.recovery.map_or(String::new(), |r| r.to_string())
        );
        Self::parse(&line.split(';').collect::<Vec<_>>()).as_ref() == Ok(self)
    }
}
impl Snapshot {
    fn validate(&self, key: &str) -> Result<()> {
        let b = &self.board;
        if self.key != key
            || self.revision == 0
            || self.captured == 0
            || b.serial > usize::MAX - 1000
            || b.rules.len() > 50
            || b.incidents.len() > 1000
            || b.notices.len() > 100
        {
            return Err(BAD);
        }
        let mut names = HashSet::new();
        for (r, obs) in &b.rules {
            if !r.valid() || !names.insert(&r.name) || obs.run > self.captured || obs.streak > 20 {
                return Err(BAD);
            }
        }
        let mut active = HashSet::new();
        let mut ids = HashSet::new();
        for i in &b.incidents {
            if !i.rule.valid()
                || !ids.insert(i.id)
                || i.id == 0
                || i.id > b.serial
                || i.run > self.captured
                || i.events.len() > 100
                || i.contributors.len() > 20000
                || i.added.len() > 500
                || i.occurrences == usize::MAX
                || (i.active
                    && (!active.insert(&i.rule.name) || !b.rules.iter().any(|(r, _)| r == &i.rule)))
                || !matches!(
                    i.eval.as_str(),
                    TRIGGER
                        | HIDDEN
                        | "En attente de retour à la normale"
                        | "Retour sous le seuil"
                        | "Résolue localement"
                        | "Règle retirée ou modifiée"
                )
                || i.events.iter().any(|e| {
                    e.detail.encode_utf16().count() > 1000
                        || !matches!(
                            e.action.as_str(),
                            "Ouverture"
                                | "Résolution automatique"
                                | "Prise en compte"
                                | "Résolution manuelle"
                                | "Report"
                        )
                })
            {
                return Err(BAD);
            }
        }
        if b.notices
            .iter()
            .any(|(stamp, v)| *stamp > self.captured || v.len() > 50)
        {
            return Err(BAD);
        }
        Ok(())
    }
}
impl Journal {
    fn load(&self, captured: u64) -> Result<Option<Snapshot>> {
        if !self.path.try_exists().map_err(|_| team::IO)? {
            return Ok(None);
        }
        let snapshot: Snapshot = workspace::unseal(&team::read(&self.path, CAP)?)?;
        snapshot.validate(&self.key)?;
        if captured < snapshot.captured {
            return Err(CHANGED);
        }
        Ok(Some(snapshot))
    }
    fn save(&mut self, board: &Board, captured: u64, valid: impl Fn() -> bool) -> Result<()> {
        let _lock = team::exclusive(&self.path.with_extension("lock"))?;
        let current = self.load(captured)?.map_or(0, |s| s.revision);
        if current != self.revision || !valid() {
            return Err(CHANGED);
        }
        let revision = current.checked_add(1).ok_or(BAD)?;
        let snapshot = Snapshot {
            key: self.key.clone(),
            revision,
            captured,
            board: board.clone(),
        };
        snapshot.validate(&self.key)?;
        let bytes = workspace::sealed(&snapshot)?;
        if bytes.len() > CAP {
            return Err("Le journal chiffré dépasserait 16 Mio. Changement non enregistré.");
        }
        team::write_checked(&self.path, &bytes, current > 0, || {
            if valid() { Ok(()) } else { Err(CHANGED) }
        })?;
        self.revision = revision;
        Ok(())
    }
}
#[derive(Default)]
pub struct Tracker {
    board: Board,
    file: Option<Journal>,
}
impl Tracker {
    pub fn connected(&self) -> bool {
        self.file.is_some()
    }
    pub fn open(
        &mut self,
        base: &Path,
        key: &str,
        role: Role,
        captured: u64,
        valid: impl Fn() -> bool,
    ) -> Result<()> {
        workspace::require(role, false)?;
        if self.connected() {
            return Err("Journal déjà ouvert.");
        }
        if captured == 0 || !valid() {
            return Err(CHANGED);
        }
        let folder = base.join("alertes");
        team::make_local(&folder)?;
        team::directory(&folder)?;
        let path = folder.join(format!("{:x}.v1", Sha256::digest(key)));
        let mut file = Journal {
            path,
            key: key.to_owned(),
            revision: 0,
        };
        if let Some(snapshot) = file.load(captured)? {
            if !self.board.rules.is_empty()
                || !self.board.incidents.is_empty()
                || !self.board.notices.is_empty()
            {
                return Err(
                    "Un journal existe déjà. Reprenez-le depuis une collecte sans règles en mémoire.",
                );
            }
            if !valid() {
                return Err(CHANGED);
            }
            file.revision = snapshot.revision;
            self.board = snapshot.board;
        } else {
            file.save(&self.board, captured, valid)?;
        }
        self.file = Some(file);
        Ok(())
    }
    pub fn command(
        &mut self,
        role: Role,
        s: &Sample,
        op: usize,
        input: &str,
        now: u64,
        valid: impl Fn() -> bool,
    ) -> Result<String> {
        workspace::require(role, false)?;
        if !valid() {
            return Err(CHANGED);
        }
        if op == 111 {
            let id: usize = input.trim().parse().map_err(|_| MISSING)?;
            let incident = self
                .board
                .incidents
                .iter()
                .find(|i| i.id == id)
                .ok_or(MISSING)?;
            let mut out = format!(
                "Alerte #{id} • {} • {}",
                incident.rule.name,
                incident.state(now)
            );
            for e in &incident.events {
                let _ = write!(out, "\r\n{} {}", e.action, e.detail);
            }
            return Ok(out);
        }
        let Some(file) = &mut self.file else {
            return self.board.command(role, s, op, input, now);
        };
        let output = if (5..=9).contains(&op) {
            let mut next = self.board.clone();
            let result = next.command(role, s, op, input, now)?;
            file.save(&next, s.run, valid)?;
            self.board = next;
            result
        } else {
            self.board.command(role, s, op, input, now)?
        };
        Ok(format!(
            "Journal chiffré • révision {}\r\n{output}",
            file.revision
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn stored_alerts_reload_against_631_after_every_operation() {
        use serde_json::{Value, json};
        let base = std::env::temp_dir().join(format!("glpi-resume-{}", team::guid().unwrap()));
        let role = Role::Tech;
        let mut stamp = 1;
        let mut t = Tracker::default();
        t.open(&base, "A", role, stamp, || true).unwrap();
        let data: Value =
            serde_json::from_str(include_str!("../../../parity/incidents.json")).unwrap();
        assert_eq!(data.as_array().unwrap().len(), 12);
        for expected in data.as_array().unwrap() {
            let (op, raw) = match expected["step"].as_str().unwrap() {
                "save" => (5, "File;active;gte;2;value;2;1;1"),
                "ack" => (7, "1"),
                "snooze" => (8, "1;60"),
                "invalid" => (9, "1; xx "),
                "resolve" => (9, "1;  Réparé sur place  "),
                "remove" => (5, "retirer;File"),
                other => {
                    stamp = other.strip_prefix('r').unwrap().parse().unwrap();
                    (6, "")
                }
            };
            let error = t
                .command(role, &sample(stamp), op, raw, 100, || true)
                .err()
                .unwrap_or_default();
            assert_eq!(error, expected["error"]);
            t = Tracker::default();
            t.open(&base, "A", role, stamp, || true).unwrap();
            assert_eq!(json!(t.board.rules.len()), expected["count"]);
            let observed=t.board.incidents.iter().enumerate().map(|(index,i)|{
                assert_eq!(Some(i.value),expected["incidents"][index]["Value"].as_f64());
                json!({"State":i.state(100),"Active":i.active,"Acknowledged":i.ack,"Evaluation":i.eval,
                "Occurrences":i.occurrences,"rows":i.rows.len(),
                "ids":i.contributors.iter().map(u64::to_string).collect::<Vec<_>>(),
                "events":i.events.iter().map(|e|&e.action).collect::<Vec<_>>(),
                "resolution":i.events.iter().rev().find(|e|e.action=="Résolution manuelle").map(|e|&e.detail)})
            }).collect::<Vec<_>>();
            let mut wanted = expected["incidents"].clone();
            for entry in wanted.as_array_mut().unwrap() {
                entry.as_object_mut().unwrap().remove("Value");
            }
            assert_eq!(json!(observed), wanted, "étape {}", expected["step"]);
        }
        std::fs::remove_dir_all(&base).unwrap()
    }
    fn sample(n: u64) -> Sample {
        Sample::new(
            n,
            true,
            true,
            [(31, "Nouveau"), (55, "En attente")].into_iter(),
        )
    }
    #[test]
    fn stored_alerts_reopen_and_conflict_do_not_replay_rows_or_rollback() {
        let base = std::env::temp_dir().join(format!("glpi-alert-{}", team::guid().unwrap()));
        let mut live = Tracker::default();
        let role = Role::Tech;
        let s = sample(100);
        assert!(live.open(&base, "A", Role::User, 100, || true).is_err());
        assert!(live.open(&base, "A", role, 100, || false).is_err());
        assert!(!base.exists());
        live.command(role, &s, 5, "File;active;gte;2;value;1;1", 99, || true)
            .unwrap();
        live.open(&base, "A", role, 100, || true).unwrap();
        live.command(role, &s, 6, "", 100, || true).unwrap();
        assert!(
            live.command(role, &s, 10, "1", 100, || true)
                .unwrap()
                .contains("ticket #31")
        );
        let open = |context: &str, n| {
            let mut t = Tracker::default();
            t.open(&base, context, role, n, || true)?;
            Ok::<_, &'static str>(t)
        };
        let mut copy = open("A", 100).unwrap();
        assert!(
            copy.command(role, &s, 10, "1", 100, || true)
                .unwrap()
                .contains("0 ligne(s)")
        );
        assert!(
            !copy
                .command(role, &s, 10, "1", 100, || true)
                .unwrap()
                .contains("ticket #31")
        );
        assert_eq!(copy.command(role, &s, 7, "1", 100, || false), Err(CHANGED));
        live.command(role, &s, 7, "1", 100, || true).unwrap();
        assert_eq!(
            copy.command(role, &s, 9, "1;Traitement", 100, || true),
            Err(CHANGED)
        );
        assert!(copy.board.incidents[0].active);
        assert!(!copy.board.incidents[0].ack);
        assert!(open("A", 99).is_err());
        let mut t = open("A", 101).unwrap();
        t.command(role, &sample(101), 8, "1;5", 200, || true)
            .unwrap();
        let mut t = open("A", 102).unwrap();
        assert_eq!(t.board.incidents[0].state(499), "Reportée");
        assert_eq!(t.board.incidents[0].state(500), "Prise en compte");
        t.command(
            role,
            &sample(102),
            9,
            "1;Fermeture de contrôle",
            501,
            || true,
        )
        .unwrap();
        let mut t = open("A", 103).unwrap();
        assert!(
            t.command(role, &sample(103), 111, "1", 502, || true)
                .unwrap()
                .contains("Fermeture de contrôle")
        );
        assert!(!t.board.incidents[0].active);
        let b = open("B", 103).unwrap();
        assert!(b.board.incidents.is_empty());
        let path = &t.file.as_ref().unwrap().path;
        let path_b = &b.file.as_ref().unwrap().path;
        std::fs::copy(path, path_b).unwrap();
        assert!(open("B", 104).is_err());
        std::fs::write(path, b"broken").unwrap();
        assert!(open("A", 104).is_err());
        assert_eq!(std::fs::read(path).unwrap(), b"broken");
        std::fs::remove_dir_all(&base).unwrap()
    }
    #[test]
    fn stored_alerts_streak_recovery_and_malformed_metric() {
        let mut b = Board::default();
        b.configure("File;pending;gte;1;value;2;0").unwrap();
        assert_eq!(b.evaluate(&sample(50)), 0);
        let mut snap = Snapshot {
            key: "k".into(),
            board: b,
            captured: 50,
            revision: 1,
        };
        snap.validate("k").unwrap();
        let data = workspace::sealed(&snap).unwrap();
        snap = workspace::unseal(&data).unwrap();
        assert_eq!(snap.board.evaluate(&sample(50)), 0);
        assert_eq!(snap.board.evaluate(&sample(51)), 1);
        snap.captured = 51;
        snap.validate("k").unwrap();
        snap.board.rules[0].0.metric = 99;
        assert_eq!(snap.validate("k"), Err(BAD))
    }
}
