//! Collection history is separate from pending ticket writes. The exclusive
//! handle outlives the read. A second window cannot claim that a live read
//! was interrupted. Only fixed labels and aggregate counts can be recorded.
use super::*;
use std::fmt::Write as _;
pub(crate) mod desktop;

const CAP: usize = 500;
pub const TIMEOUT: &str = "Délai de collecte dépassé. La session a été fermée.";
pub const UNSAVED: &str = "Fin de collecte non enregistrée. Vérifiez le journal local.";
const UNKNOWN: &str = "Opération inconnue pour ce site.";
const TITLE: &str = "Collecte GLPI";

#[derive(Clone, Copy, PartialEq, Serialize, Deserialize)]
pub enum State {
    Running,
    Collected,
    Review,
    Interrupted,
    Cancelled,
    Denied,
    Invalid,
    Timeout,
    Io,
    Failed,
}
impl State {
    pub fn error(reason: &str) -> Self {
        match reason {
            crate::browser::DENIED => Self::Denied,
            INVALID => Self::Invalid,
            TIMEOUT => Self::Timeout,
            IO => Self::Io,
            _ => Self::Failed,
        }
    }
    fn label(self) -> (&'static str, &'static str) {
        match self {
            Self::Running => ("En cours", "RUNNING"),
            Self::Collected => ("Terminé", "COLLECTED"),
            Self::Review => ("À vérifier", "COLLECTED"),
            Self::Interrupted => ("Interrompu", "INTERRUPTED"),
            Self::Cancelled => ("Annulé", "CANCELLED"),
            Self::Denied => ("Échec", "ACCESS_DENIED"),
            Self::Invalid => ("Échec", "DATA_INVALID"),
            Self::Timeout => ("Échec", "TIMEOUT"),
            Self::Io => ("Échec", "IO_ERROR"),
            Self::Failed => ("Échec", "OPERATION_FAILED"),
        }
    }
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Entry {
    id: String,
    start: i64,
    end: Option<i64>,
    state: State,
    count: Option<usize>,
    read: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    portal: Option<bool>,
}
impl Entry {
    fn duration(&self) -> String {
        match self.end {
            None => "…".into(),
            Some(t) => {
                let d = t.abs_diff(self.start);
                format!("{:02}:{:02}:{:02}", d / 3600 % 24, d / 60 % 60, d % 60)
            }
        }
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Book {
    site: String,
    rows: Vec<Entry>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    health: Vec<desktop::Health>,
}
impl Book {
    fn insert(&mut self, id: String, start: i64) {
        self.rows.insert(
            0,
            Entry {
                id,
                start,
                end: None,
                state: State::Running,
                count: None,
                read: false,
                portal: None,
            },
        );
        self.rows.truncate(CAP);
    }
    fn finish(&mut self, state: State, count: Option<usize>, end: i64) -> Result<()> {
        let row = self
            .rows
            .first_mut()
            .filter(|e| e.state == State::Running)
            .ok_or(INVALID)?;
        row.count = count;
        row.state = state;
        row.end = Some(end);
        Ok(())
    }
    fn sorted(&self) -> Vec<&Entry> {
        let mut rows = self.rows.iter().collect::<Vec<_>>();
        rows.sort_by_key(|e| std::cmp::Reverse(e.start));
        rows
    }
    fn mark(&mut self, id: &str) -> Result<bool> {
        let row = self.rows.iter_mut().find(|r| r.id == id).ok_or(UNKNOWN)?;
        Ok(!std::mem::replace(&mut row.read, true))
    }
    fn recover(&mut self, site: &str, now: i64) -> Result<bool> {
        let mut ids = std::collections::BTreeSet::new();
        if self.site != site
            || self.rows.len() > CAP
            || !self.valid_health()
            || self.rows.iter().enumerate().any(|(i, r)| {
                !team::identifier(&r.id)
                    || !ids.insert(&r.id)
                    || r.start < 0
                    || r.end.is_some_and(|t| t < 0)
                    || (r.state == State::Running) != r.end.is_none()
                    || i != 0 && r.end.is_none()
                    || r.count.is_some_and(|n| n > 100_000)
            })
        {
            return Err(INVALID);
        }
        if self.rows.first().is_some_and(|e| e.end.is_none()) {
            self.finish(State::Interrupted, None, now)?;
            return Ok(true);
        }
        Ok(false)
    }
}
pub struct Log {
    _lock: File,
    path: PathBuf,
    book: Book,
    home: String,
}
impl Log {
    pub fn open(base: &Path, home: &str, role: Role) -> Result<Self> {
        require(role, false)?;
        let site = format!("{:x}", Sha256::digest(home));
        let root = base.join(&site);
        team::make_local(&root)?;
        team::directory(&root)?;
        let lock = team::exclusive(&root.join("operations.lock"))
            .map_err(|_| "Journal indisponible. Vérifiez si une autre fenêtre utilise ce site.")?;
        let path = root.join("operations.v1");
        let book = if path.try_exists().map_err(|_| IO)? {
            unseal(&team::read(&path, 2 * 1024 * 1024)?)?
        } else {
            Book {
                site: site.clone(),
                health: vec![],
                rows: vec![],
            }
        };
        let mut log = Self {
            _lock: lock,
            home: home.into(),
            path,
            book,
        };
        if log.book.recover(&site, automation::now())? {
            log.save()?
        }
        Ok(log)
    }
    fn save(&self) -> Result<()> {
        let bytes = sealed(&self.book)?;
        if bytes.len() > 2 * 1024 * 1024 {
            return Err(INVALID);
        }
        team::write(&self.path, &bytes, true)
    }
    pub fn start(mut self) -> Result<Self> {
        self.book.insert(team::guid()?, automation::now());
        self.save()?;
        Ok(self)
    }
    pub fn finish(mut self, state: State, count: Option<usize>) -> Result<()> {
        self.book.finish(state, count, automation::now())?;
        self.save().map_err(|_| UNSAVED)
    }
    pub fn acknowledge(&mut self, id: &str) -> Result<()> {
        if self.book.mark(id)?
            && let Err(error) = self.save()
        {
            if let Some(row) = self.book.rows.iter_mut().find(|r| r.id == id) {
                row.read = false;
            }
            return Err(error);
        }
        Ok(())
    }
    pub(crate) fn entries(&self) -> Vec<serde_json::Value> {
        let stamp =
            |t| chrono::DateTime::<chrono::Utc>::from_timestamp(t, 0).map(|d| d.to_rfc3339());
        self.book.sorted().into_iter().map(|row|{
            let (state,code)=row.state.label();
            let source=match row.portal{Some(true)=>format!("{}front/ticket.php",self.home),Some(false)=>self.home.clone(),None=>"Collecte locale".into()};
            let detail=match (row.state,row.count) {
                _ if row.portal.is_some()=>row.desktop_detail(),
                (State::Interrupted,_)=>"La session précédente s’est arrêtée avant la fin de cette opération.".to_owned(),
                (_,Some(n))=>format!("{n} titres"),
                _=>String::new(),
            };
            serde_json::json!({"id":row.id,"startedAt":stamp(row.start),"finishedAt":row.end.and_then(stamp),
                "title":TITLE,"state":state,"code":code,"detail":detail,"source":source,
                "acknowledged":row.read,"snoozedUntil":null,"duration":row.duration()})
        }).collect()
    }
    pub fn report(&self, page: usize) -> Result<String> {
        const SIZE: usize = 25;
        let pages = self.book.rows.len().div_ceil(SIZE).max(1);
        if !(1..=pages).contains(&page) {
            return Err("Numéro de page hors du journal.");
        }
        let unread = self.book.rows.iter().filter(|r| !r.read).count();
        let mut text =
            format!("Journal des collectes • {unread} non lues • page {page}/{pages}\r\n");
        for row in self
            .book
            .sorted()
            .into_iter()
            .skip((page - 1) * SIZE)
            .take(SIZE)
        {
            let (label, code) = row.state.label();
            let count = row
                .count
                .map(|n| format!(" • {n} titres"))
                .unwrap_or_default();
            let read = if row.read { "lu" } else { "non lu" };
            let _ = write!(
                text,
                "\r\n{} • {TITLE} • {label} • {code} • {read}\r\n{} • durée {}{count}\r\n",
                row.id,
                crate::schedule::show(row.start),
                row.duration()
            );
            if row.state == State::Interrupted {
                text.push_str(
                    "La session précédente s’est arrêtée avant la fin de cette opération.\r\n",
                )
            }
        }
        Ok(text)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    const HOME: &str = "https://support.example.invalid/";
    fn sample(book: &Book) -> Value {
        Value::Array(
            book.sorted()
                .into_iter()
                .map(|r| {
                    let (label, code) = r.state.label();
                    json!({"Title":TITLE,"State":label,"Code":code,"Acknowledged":r.read,
                "duration":(r.state!=State::Interrupted).then(||r.duration())})
                })
                .collect(),
        )
    }

    #[test]
    fn operations_published_transitions_recovery_and_capacity() {
        let data: Value =
            serde_json::from_str(include_str!("../../../parity/operations.json")).unwrap();
        let mut book = Book {
            site: "test".into(),
            health: vec![],
            rows: vec![],
        };
        let id = |i: u32| format!("{i:032x}");
        let mut observed = vec![sample(&book)];
        book.insert(id(1), 1);
        observed.push(sample(&book));
        book.finish(State::Collected, Some(12), 3724).unwrap();
        observed.push(sample(&book));
        assert_eq!(book.mark("absent"), Err(UNKNOWN));
        observed.push(sample(&book));
        assert!(book.mark(&id(1)).unwrap());
        assert!(!book.mark(&id(1)).unwrap());
        observed.push(sample(&book));
        book.insert(id(2), 4000);
        book.finish(State::Cancelled, None, 4002).unwrap();
        observed.push(sample(&book));
        book.insert(id(3), 4100);
        book.finish(State::error(TIMEOUT), None, 4100 + 86465)
            .unwrap();
        observed.push(sample(&book));
        book.insert(id(4), 100000);
        observed.push(sample(&book));
        assert!(book.recover("test", 100010).unwrap());
        observed.push(sample(&book));
        book.mark(&id(4)).unwrap();
        observed.push(sample(&book));
        assert_eq!(json!(observed), data["phase"]);
        let codes = [
            State::Cancelled,
            State::error(crate::browser::DENIED),
            State::error(INVALID),
            State::error(TIMEOUT),
            State::error(IO),
            State::error("autre"),
        ]
        .map(|s| s.label().1);
        assert_eq!(json!(codes), data["codes"]);
        book.rows.clear();
        for i in (1..=500).rev() {
            book.insert(id(i), 500 - i64::from(i));
            book.finish(State::Collected, None, 501 - i64::from(i))
                .unwrap()
        }
        book.insert(id(501), 501);
        assert_eq!(book.rows.len(), data["count"].as_u64().unwrap() as usize);
        assert_eq!(book.sorted()[0].id == id(501), data["newest"]);
        assert_eq!(book.sorted().last().unwrap().id, data["oldest"]);
    }
    #[test]
    fn operations_private_lock_ack_and_crash() {
        let base = std::env::temp_dir().join(format!("glpi-ops-{}", team::guid().unwrap()));
        let open = || Log::open(&base, HOME, Role::Tech);
        assert!(Log::open(&base, HOME, Role::User).is_err());
        assert!(!base.exists());
        let live = open().unwrap().start().unwrap();
        assert!(open().is_err());
        let id = live.book.rows[0].id.clone();
        let path = live.path.clone();
        assert!(!String::from_utf8_lossy(&fs::read(&path).unwrap()).contains(&id));
        drop(live);
        let mut replay = open().unwrap();
        assert!(replay.report(1).unwrap().contains("INTERRUPTED"));
        assert!(replay.report(0).is_err() && replay.report(2).is_err());
        let view = replay.entries();
        assert_eq!(view[0]["id"], id);
        assert_eq!(view[0]["acknowledged"], false);
        assert_eq!(view[0]["code"], "INTERRUPTED");
        assert!(view[0]["startedAt"].is_string() && view[0]["finishedAt"].is_string());
        assert!(!view[0].to_string().contains(HOME));
        assert!(replay.acknowledge("unknown").is_err());
        replay.acknowledge(&id).unwrap();
        drop(replay);
        let replay = open().unwrap();
        assert_eq!(replay.entries()[0]["acknowledged"], true);
        assert!(replay.report(1).unwrap().contains("0 non lues"));
        assert!(replay.report(1).unwrap().contains("INTERRUPTED"));
        let other = Log::open(&base, "https://other.invalid/", Role::Admin).unwrap();
        assert!(!other.report(1).unwrap().contains(&id));
        fs::copy(&path, &other.path).unwrap();
        drop(other);
        assert!(Log::open(&base, "https://other.invalid/", Role::Admin).is_err());
        replay
            .start()
            .unwrap()
            .finish(State::Cancelled, None)
            .unwrap();
        assert!(open().unwrap().report(1).unwrap().contains("CANCELLED"));
        fs::write(&path, b"truncated").unwrap();
        assert!(open().is_err());
        assert_eq!(fs::read(&path).unwrap(), b"truncated");
        fs::remove_dir_all(base).unwrap()
    }
    #[test]
    fn operations_clock_order_and_duplicate_identity() {
        let mut b = Book {
            site: "x".into(),
            health: vec![],
            rows: vec![],
        };
        for n in [5, 4, 0] {
            b.insert(format!("{n:032x}"), n);
            b.finish(State::Review, Some(0), n + 1).unwrap()
        }
        assert_eq!(
            b.sorted().iter().map(|r| r.start).collect::<Vec<_>>(),
            [5, 4, 0]
        );
        assert_eq!(b.recover("x", 77), Ok(false));
        b.insert(format!("{:032x}", 4), 7);
        assert_eq!(b.recover("x", 99), Err(INVALID));
    }
}
