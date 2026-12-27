//! Append-only intent log scoped to one Windows user and ticket. Lock remains
//! held during POST and readback. A truncated record is never an empty journal.
use glpi_pilot::ticket::actions::Binding;
use sha2::{Digest, Sha256};
use std::{
    fs::{self, File},
    io::{self, Read, Write},
    path::Path,
    time::{SystemTime, UNIX_EPOCH},
};

pub struct Journal {
    file: File,
    lines: String,
    pending: Option<String>,
}
impl Journal {
    pub fn open(root: &Path, b: &Binding) -> io::Result<Self> {
        fs::create_dir_all(root)?;
        let key = Sha256::digest(format!("{}#{}", b.installation, b.ticket));
        let path = root.join(format!("{key:x}.log"));
        let mut file = File::options()
            .create(true)
            .read(true)
            .append(true)
            .open(path)?;
        file.try_lock()?;
        let mut lines = String::new();
        (&mut file).take(1_048_577).read_to_string(&mut lines)?;
        let invalid = || io::Error::other("Journal incomplet");
        if lines.len() > 1_048_576 || (!lines.is_empty() && !lines.ends_with('\n')) {
            return Err(invalid());
        }
        let mut pending = None;
        for line in lines.lines() {
            let fields: Vec<_> = line.split(' ').collect();
            let [stamp, id, state] = fields.as_slice() else {
                return Err(invalid());
            };
            if stamp.parse::<u64>().is_err()
                || id.len() != 12
                || !id.bytes().all(|c| c.is_ascii_hexdigit())
            {
                return Err(invalid());
            }
            match *state {
                "préparé" if pending.is_none() => pending = Some(id.to_string()),
                "vérifié" | "annulé" | "contrôlé" if pending.as_deref() == Some(*id) => {
                    pending = None
                }
                _ => return Err(invalid()),
            }
        }
        Ok(Self {
            file,
            lines,
            pending,
        })
    }
    pub fn pending(&self) -> Option<&str> {
        self.pending.as_deref()
    }
    pub fn revision(&self) -> usize {
        self.lines.len()
    }
    pub fn report(&self) -> String {
        let mut s = String::from("Journal de la fiche • du plus récent au plus ancien\r\n");
        if self.lines.is_empty() {
            s.push_str("\r\nAucune opération enregistrée.")
        }
        for l in self.lines.lines().rev().take(50) {
            let mut fields = l.split(' ');
            let now = stamp();
            let secs = now.saturating_sub(fields.next().unwrap().parse().unwrap());
            s.push_str(&format!(
                "\r\n{} • {} • il y a {} min",
                fields.next().unwrap(),
                fields.next().unwrap(),
                secs / 60
            ))
        }
        s
    }
    fn append(&mut self, id: &str, state: &str) -> io::Result<()> {
        let line = format!("{} {id} {state}\n", stamp());
        self.file.write_all(line.as_bytes())?;
        self.file.sync_all()?;
        self.lines.push_str(&line);
        Ok(())
    }
    pub fn start(&mut self, id: &str, expected: usize) -> bool {
        if self.pending.is_some()
            || self.revision() != expected
            || self.lines.contains(id)
            || id.len() != 12
            || !id.bytes().all(|c| c.is_ascii_hexdigit())
        {
            return false;
        }
        if self.append(id, "préparé").is_err() {
            return false;
        }
        self.pending = Some(id.into());
        true
    }
    pub fn finish(&mut self, id: &str, state: &str) -> bool {
        if self.pending() != Some(id) || !matches!(state, "vérifié" | "annulé" | "contrôlé") {
            return false;
        }
        if self.append(id, state).is_err() {
            return false;
        }
        self.pending = None;
        true
    }
}
fn stamp() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs()
}

#[cfg(test)]
mod tests {
    use super::*;
    use glpi_pilot::permissions::Role;
    #[test]
    fn exclusive_durable_and_no_replay() {
        let dir = std::env::temp_dir().join(format!("glpi-log-{}-{}", std::process::id(), stamp()));
        let b = Binding {
            installation: "https://a.invalid/support/".into(),
            ticket: 42,
            revision: 1,
            frame: 1,
            role: Role::Tech,
            live: true,
            locked: false,
            unresolved: false,
        };
        let id = "111111111111";
        let mut log = Journal::open(&dir, &b).unwrap();
        assert!(log.start(id, 0));
        assert!(Journal::open(&dir, &b).is_err());
        drop(log);
        let mut log = Journal::open(&dir, &b).unwrap();
        assert_eq!(log.pending(), Some(id));
        assert!(!log.start("123456789012", log.revision()));
        assert!(!log.finish("123456789012", "contrôlé"));
        assert!(log.finish(id, "contrôlé"));
        assert!(!log.start("123456789012", 0));
        assert!(!log.start(id, log.revision()));
        assert!(!log.lines.contains("support"));
        log.file.write_all(b"broken").unwrap();
        drop(log);
        assert!(Journal::open(&dir, &b).is_err());
        fs::remove_dir_all(dir).unwrap();
    }
}
