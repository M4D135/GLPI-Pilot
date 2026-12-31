//! Encrypted, restartable lexical index of the last received public revisions.
//! No pending proposal, conflict alternative or private case is indexed.
//! Each batch and its cursor share a redb transaction. A different source,
//! role or revision makes every old batch unusable before a query starts.
use super::*;
mod original;
pub(crate) use original::{
    access as original_access, admission as original_admission, running as original_running,
};
mod vectors;
use crate::conversations::{Entry, Query};
use glpi_pilot::{connector, ticket::Search};
use std::fmt::Write;
use std::time::Duration;
const PAGE: usize = 128;
const STALE: &str = "La bibliothèque ou le profil a changé. Relancez une indexation.";
const EMPTY: &str = "Aucun index pour cette bibliothèque. Lancez une indexation.";
const FILTER: &str = "Statut ; titre ; début ; fin ; catégorie. Champs facultatifs. Statut all, active, closed ou 1 à 6. Dates AAAA-MM-JJ incluses sur l’ouverture.";
const RATE: &str = "Pause entre lots locaux en millisecondes, de 1000 à 60000. Laissez vide pour traiter sans attente.";
const DELAY: &str = "lexical/delay";
pub fn help(i: usize) -> &'static str {
    match i {
        14 => {
            "État du dernier passage sur les copies reçues. Une nouvelle révision exige de reconstruire l’index."
        }
        15 => FILTER,
        16 => {
            "Reprendre la dernière page validée. Le bouton Pause conserve les lots déjà enregistrés."
        }
        17 | 18 => {
            "Symptôme ; début ; fin. La date s’applique au passage qui contient les mots. Les deux dates sont incluses."
        }
        19 => "Numéro du ticket à ouvrir dans GLPI. Il doit figurer dans l’index actuel.",
        20 => "Numéro du ticket reçu pour retrouver sa référence et sa révision.",
        21 => "Numéro du ticket reçu à ouvrir dans GLPI depuis la bibliothèque.",
        22 => {
            "Décalage facultatif. Affiche 50 fiches reçues avec catégorie et dernière modification."
        }
        23 => RATE,
        _ => "Bibliothèque de cette installation.",
    }
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(deny_unknown_fields, rename_all = "PascalCase")]
struct Filter {
    status: String,
    text: String,
    date_from: String,
    date_to: String,
    category: String,
}
impl Filter {
    fn parse(raw: &str) -> Result<Self> {
        let mut parts = raw.split(';').map(str::trim);
        let mut field = |max| {
            let s = parts.next().unwrap_or("");
            if s.encode_utf16().count() > max || s.chars().any(char::is_control) {
                return Err(FILTER);
            }
            Ok(s.to_owned())
        };
        let mut f = Self {
            status: field(16)?,
            text: field(200)?,
            date_from: field(10)?,
            date_to: field(10)?,
            category: field(200)?,
        };
        if f.status.is_empty() {
            f.status = "all".into()
        }
        if parts.next().is_some()
            || !matches!(
                f.status.as_str(),
                "all" | "active" | "closed" | "1" | "2" | "3" | "4" | "5" | "6"
            )
        {
            return Err(FILTER);
        }
        for s in [&f.date_from, &f.date_to] {
            if !s.is_empty()
                && (s.len() != 10
                    || s.starts_with("0000")
                    || s == "9999-12-31"
                    || !chrono::NaiveDate::parse_from_str(s, "%Y-%m-%d")
                        .is_ok_and(|d| d.to_string() == *s))
            {
                return Err(FILTER);
            }
        }
        if !f.date_to.is_empty() && f.date_from > f.date_to {
            return Err(FILTER);
        }
        Ok(f)
    }
    fn accepts(&self, d: &Doc, e: &Entry) -> bool {
        let code = d
            .seed
            .status_code
            .and_then(|n| u8::try_from(n).ok())
            .filter(|n| (1..=6).contains(n))
            .unwrap_or_else(|| crate::signals::status(&e.status));
        let status = match self.status.as_str() {
            "all" => true,
            "active" => (1..=4).contains(&code),
            "closed" => matches!(code, 5 | 6),
            n => n == code.to_string(),
        };
        if !status
            || !Search::new(&self.text).matches([&*e.title])
            || !Search::new(&self.category).matches([&*d.seed.category])
        {
            return false;
        }
        if self.date_from.is_empty() && self.date_to.is_empty() {
            return true;
        }
        let Some(day) = crate::conversations::date(&e.opened) else {
            return false;
        };
        let date = day.to_string();
        date >= self.date_from && (self.date_to.is_empty() || date <= self.date_to)
    }
}
fn delay(raw: &str) -> Result<u32> {
    if raw.is_empty() {
        return Ok(0);
    }
    raw.parse::<u32>()
        .ok()
        .filter(|n| (1000..=60000).contains(n))
        .ok_or(RATE)
}
#[derive(Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Head {
    scope: String,
    run: String,
    revision: i64,
    filter: Filter,
    total: usize,
    seen: usize,
    included: usize,
    held: bool,
    #[serde(default)]
    receipt: original::Receipt,
}
impl Head {
    fn pages(&self) -> usize {
        self.seen.div_ceil(self.width())
    }
    fn width(&self) -> usize {
        match self.receipt.first_rows {
            0 => PAGE,
            n => n,
        }
    }
    fn summary(&self) -> String {
        let phase = if self.seen == self.total {
            "terminé"
        } else if self.held {
            "en pause"
        } else {
            "incomplet"
        };
        format!(
            "Index local {phase} • R{} • {} sur {} vérifiés • {} retenus • {} lots\r\nFiltre • {} ; {} ; {} ; {} ; {}",
            self.revision,
            self.seen,
            self.total,
            self.included,
            self.pages(),
            self.filter.status,
            self.filter.text,
            self.filter.date_from,
            self.filter.date_to,
            self.filter.category
        )
    }
}
#[derive(Serialize, Deserialize)]
struct Hit {
    id: u64,
    revision: i64,
    bits: [u64; 32],
    hidden: usize,
    limited: bool,
}
#[derive(Serialize, Deserialize)]
struct Batch {
    run: String,
    rows: Vec<Hit>,
}
fn page_key(prefix: &str, i: usize) -> String {
    format!("{prefix}/{i:08}")
}
fn check(active: Role, role: &impl Fn() -> Role) -> Result<()> {
    require(active, false)?;
    if role() != active {
        return Err(STALE);
    }
    Ok(())
}
impl Library {
    fn index_prefix(&self, active: Role) -> Result<String> {
        require(active, false)?;
        Ok(format!(
            "lexical/v1/{}",
            hash(
                serde_json::to_vec(&(&self.state.site, &self.state.identity, active))
                    .map_err(|_| IO)?
            )
        ))
    }
    fn checkpoint(&self, active: Role) -> Result<Head> {
        let scope = self.index_prefix(active)?;
        let h = get::<Head>(&self.db, &scope)?.ok_or(EMPTY)?;
        if h.scope != scope
            || h.revision != self.state.cursor
            || h.total as u64 != self.state.count
            || h.included > h.seen
            || h.seen > h.total
            || h.width() > PAGE
            || (h.seen < h.total && !h.seen.is_multiple_of(h.width()))
            || !team::identifier(&h.run)
        {
            return Err(STALE);
        }
        Ok(h)
    }
    fn pacing(&self) -> Result<u32> {
        let n = get::<u32>(&self.db, DELAY)?.unwrap_or(0);
        if n != 0 && !(1000..=60000).contains(&n) {
            return Err(IO);
        }
        Ok(n)
    }
    pub fn index_status(&self, active: Role) -> Result<String> {
        require(active, false)?;
        let summary = match self.checkpoint(active) {
            Ok(h) => h.summary(),
            Err(e @ (EMPTY | STALE)) => e.into(),
            Err(e) => return Err(e),
        };
        Ok(format!(
            "{summary}\r\nDélai entre lots • {} ms",
            self.pacing()?
        ))
    }
    pub fn configure_index(&self, raw: &str, role: impl Fn() -> Role) -> Result<String> {
        let active = role();
        check(active, &role)?;
        let n = delay(raw)?;
        self.commit(&[(DELAY.into(), encoded(DELAY, &n)?)], None, || {
            if role() == active { active } else { Role::User }
        })?;
        self.index_status(active)
    }
    fn start_index(&self, raw: &str, active: Role, role: &impl Fn() -> Role) -> Result<Head> {
        check(active, role)?;
        let scope = self.index_prefix(active)?;
        let filter = Filter::parse(raw)?;
        if self.state.count == 0 {
            return Err("Recevez des tickets avant de construire l’index.");
        }
        let h = Head {
            scope: scope.clone(),
            run: team::guid()?,
            revision: self.state.cursor,
            filter,
            total: usize::try_from(self.state.count).map_err(|_| IO)?,
            seen: 0,
            included: 0,
            held: false,
            receipt: original::Receipt::begin(),
        };
        // Clear only the old derived pages for this Windows role. The old
        // checkpoint and pages remain usable if this transaction is aborted.
        let old = self.keys(&format!("{scope}/"))?;
        let tx = self.db.begin_write().map_err(|_| IO)?;
        {
            let mut t = tx.open_table(TABLE).map_err(|_| IO)?;
            for k in old {
                t.remove(k.as_str()).map_err(|_| IO)?;
            }
            t.insert(scope.as_str(), encoded(&scope, &h)?.as_slice())
                .map_err(|_| IO)?;
        }
        check(active, role)?;
        tx.commit().map_err(|_| IO)?;
        Ok(h)
    }
    fn save_page(
        &self,
        h: &mut Head,
        keys: &[String],
        active: Role,
        role: &impl Fn() -> Role,
    ) -> Result<()> {
        if keys.len() != (h.total - h.seen).min(h.width()) || keys.is_empty() {
            return Err(IO);
        }
        let mut rows = Vec::new();
        let mut source = Vec::with_capacity(keys.len());
        for key in keys {
            check(active, role)?;
            let id = key.strip_prefix("ticket/").ok_or(IO)?;
            let d = self.latest(id)?;
            let e = d.searchable()?;
            if serde_json::to_vec(&d.seed).map_err(|_| IO)?.len() > 256 * 1024 {
                return Err(
                    "Une ligne du tableau dépasse 256 Kio ; elle n’a pas été tronquée ni comptée comme indexée.",
                );
            }
            source.push(d.seed.ticket.clone());
            if h.filter.accepts(&d, &e) {
                rows.push(Hit {
                    id: e.id,
                    revision: d.central_revision,
                    bits: e.signature(),
                    limited: e.limited,
                    hidden: e.hidden,
                });
            }
        }
        let k = page_key(&h.scope, h.pages());
        h.receipt.record(h.seen, &source)?;
        h.seen += keys.len();
        h.included += rows.len();
        h.held = h.seen < h.total;
        let mut entries = vec![
            (
                k.clone(),
                encoded(
                    &k,
                    &Batch {
                        run: h.run.clone(),
                        rows,
                    },
                )?,
            ),
            (h.scope.clone(), encoded(&h.scope, h)?),
        ];
        let mut schedule = original::schedule::Schedule::read(self, &h.scope)?;
        schedule.after(!h.held);
        entries.push(schedule.row(&h.scope)?);
        self.commit(&entries, None, || {
            if role() == active { active } else { Role::User }
        })
    }
    fn build(&self, input: Option<&str>, role: impl Fn() -> Role) -> Result<String> {
        let active = role();
        check(active, &role)?;
        let wait = self.pacing()?;
        let mut keys = self.keys("ticket/")?;
        if keys.len() as u64 != self.state.count {
            return Err(IO);
        }
        let mut h = match input {
            Some(raw) => self.start_index(raw, active, &role)?,
            None => self.checkpoint(active)?,
        };
        if !h.receipt.start.is_empty() {
            keys.sort_unstable_by_key(|k| k[7..].parse::<u64>().unwrap_or(u64::MAX));
        }
        if h.total == h.seen {
            return Err("Index déjà complet. Relancez pour changer de filtre.");
        }
        while h.seen < h.total {
            let end = (h.seen + h.width()).min(h.total);
            let page = &keys[h.seen..end];
            self.save_page(&mut h, page, active, &role)?;
            if h.seen < h.total {
                let mut left = wait;
                while left > 0 {
                    check(active, &role)?;
                    std::thread::sleep(Duration::from_millis(left.min(50).into()));
                    left = left.saturating_sub(50);
                }
            }
        }
        check(active, &role)?;
        Ok(h.summary())
    }
    fn visit_index(
        &self,
        role: impl Fn() -> Role,
        mut visit: impl FnMut(Hit) -> Result<()>,
    ) -> Result<Head> {
        let active = role();
        check(active, &role)?;
        let h = self.checkpoint(active)?;
        let mut count = 0;
        for i in 0..h.pages() {
            check(active, &role)?;
            let page = get::<Batch>(&self.db, &page_key(&h.scope, i))?.ok_or(IO)?;
            if page.run != h.run || page.rows.len() > h.width().min(h.seen - i * h.width()) {
                return Err(IO);
            }
            for hit in page.rows {
                check(active, &role)?;
                visit(hit)?;
                count += 1;
            }
        }
        if count != h.included {
            return Err(IO);
        }
        check(active, &role)?;
        Ok(h)
    }
    /// A local replica never proves a GLPI total. Report its title coverage
    /// only when an independently verified full-history reader has the same
    /// keys and titles. Never infer identity from the number of records.
    pub(crate) fn covered_titles(
        &self,
        inventory: &[Entry],
        role: impl Fn() -> Role,
    ) -> Result<(usize, bool)> {
        let active = role();
        let h = self.checkpoint(active)?;
        if h.total != inventory.len()
            || h.filter != Filter::parse("")?
            || h.seen == 0
            || h.seen != h.included
        {
            return Err(STALE);
        }
        let mut titles: std::collections::BTreeMap<_, _> =
            inventory.iter().map(|e| (e.id, e.title.as_str())).collect();
        if titles.len() != inventory.len() {
            return Err(STALE);
        }
        let deadline = std::time::Instant::now() + Duration::from_millis(300);
        let read = self.visit_index(&role, |hit| {
            if std::time::Instant::now() > deadline {
                return Err(STALE);
            }
            let title = titles.remove(&hit.id).ok_or(STALE)?;
            let doc = self.latest(&hit.id.to_string())?;
            if doc.central_revision != hit.revision || doc.searchable()?.title != title {
                return Err(STALE);
            }
            Ok(())
        })?;
        if read.run != h.run || read.included != h.included || active != role() {
            return Err(STALE);
        }
        Ok((h.included, titles.is_empty()))
    }
    fn indexed_search(
        &self,
        raw: &str,
        followups: bool,
        role: impl Fn() -> Role,
    ) -> Result<String> {
        let mut query = Query::parse(raw, followups, false)?;
        let h = self.visit_index(role, |hit| {
            if query.candidate(&hit.bits, hit.hidden, hit.limited) {
                let doc = self.latest(&hit.id.to_string())?;
                if doc.central_revision != hit.revision {
                    return Err(STALE);
                }
                query.visit(&doc.searchable()?);
            }
            Ok(())
        })?;
        Ok(format!("{}\r\n{}", h.summary(), query.report()))
    }
    pub fn reference(&self, raw: &str, indexed: bool, role: impl Fn() -> Role) -> Result<u64> {
        let active = role();
        check(active, &role)?;
        let id = connector::read_id(raw).map_err(|_| "Numéro de ticket invalide.")?;
        let doc = self.latest(&id.to_string())?;
        if indexed {
            let mut found = false;
            self.visit_index(&role, |hit| {
                found |= hit.id == id && hit.revision == doc.central_revision;
                Ok(())
            })?;
            if !found {
                return Err("Ce ticket ne figure pas dans l’index de ce périmètre.");
            }
        }
        check(active, &role)?;
        Ok(id)
    }
    fn inventory(&self, raw: &str, role: impl Fn() -> Role) -> Result<String> {
        let active = role();
        check(active, &role)?;
        let start = if raw.is_empty() {
            0
        } else {
            raw.parse::<usize>().map_err(|_| IO)?
        };
        let mut out = format!(
            "{} fiches • R{} • décalage {start}\r\n",
            self.state.count, self.state.cursor
        );
        for key in self.keys("ticket/")?.iter().skip(start).take(50) {
            check(active, &role)?;
            let id = key.strip_prefix("ticket/").ok_or(IO)?;
            let d = self.latest(id)?;
            let e = d.searchable()?;
            let _ = write!(
                out,
                "#{id} • {} • {} • {} • {}\r\n",
                e.title, e.status, d.seed.category, d.seed.last_modified_raw
            );
            if out.len() > 512 * 1024 {
                return Err("Résultat trop volumineux.");
            }
        }
        check(active, &role)?;
        Ok(out)
    }
    pub fn index_command(&self, op: usize, raw: &str, role: impl Fn() -> Role) -> Result<String> {
        match op {
            15 => self.build(Some(raw), role),
            16 => self.build(None, role),
            17 | 18 => self.indexed_search(raw, op == 18, role),
            22 => self.inventory(raw, role),
            39 | 40 => {
                let active = role();
                check(active, &role)?;
                let vectorize =
                    |texts: &[String]| crate::ui::bge::vectors(texts, || role() != active);
                if op == 39 {
                    self.embed_titles(&role, vectorize)
                } else {
                    self.semantic(raw, &role, vectorize)
                }
            }
            _ => Err(IO),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    const SITE: &str = "https://fixture.example/glpi";
    fn tech() -> Role {
        Role::Tech
    }
    pub(super) struct Fixture(pub(super) std::path::PathBuf);
    impl Fixture {
        pub(super) fn new() -> Self {
            Self(
                std::env::temp_dir().join(format!("glpi-index-Été test-{}", team::guid().unwrap())),
            )
        }
        pub(super) fn open(&self) -> Library {
            Library::open(&self.0, SITE, tech()).unwrap()
        }
    }
    impl Drop for Fixture {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }
    fn receive(lib: &mut Library, id: u64, term: &str, first: bool) {
        let doc = crate::document::index_example(id, term);
        receive_doc(lib, doc, first);
    }
    pub(super) fn receive_doc(lib: &mut Library, mut doc: Doc, first: bool) {
        lib.state.cursor += 1;
        let rev = lib.state.cursor;
        doc.central_revision = rev;
        let change = central::Change {
            document: doc,
            incoming: None,
            reason: "fictif".into(),
        };
        let rows = Library::revision_rows(&mut lib.state, rev, change, first).unwrap();
        lib.commit(&rows, None, tech).unwrap();
    }

    #[test]
    fn library_total_requires_exact_title_inventory_and_scope() {
        let root = Fixture::new();
        let mut db = root.open();
        for id in 1..=2 {
            receive(&mut db, id, "Encre", true)
        }
        let inventory: Vec<_> = (1..=2)
            .map(|id| db.latest(&id.to_string()).unwrap().searchable().unwrap())
            .collect();
        assert!(db.covered_titles(&inventory, tech).is_err());
        db.build(Some(""), tech).unwrap();
        assert_eq!(db.covered_titles(&inventory, tech), Ok((2, true)));
        assert!(db.covered_titles(&inventory, || Role::User).is_err());
        assert!(db.covered_titles(&inventory, || Role::Admin).is_err());
        assert!(db.covered_titles(&inventory[0..1], tech).is_err());
        let mut wrong = inventory;
        wrong[0].id = 92;
        assert!(db.covered_titles(&wrong, tech).is_err());
        wrong[0].id = 1;
        wrong[1].title.push('!');
        assert!(db.covered_titles(&wrong, tech).is_err());
        wrong[1].title.pop();
        db.build(Some("all;Encre"), tech).unwrap();
        assert!(db.covered_titles(&wrong, tech).is_err());
    }

    #[test]
    fn original_index_controls_preserve_scope_filter_and_resume() {
        let root = Fixture::new();
        let mut db = root.open();
        for id in 1..=129 {
            receive(&mut db, id, "Bourrage", true)
        }
        let run = |op: &str, a: Value| db.original_index(op, &a, tech);
        let a = json!({"filter":{"status":"all","dateFrom":"2026-10-19","dateTo":"2026-10-19"}});
        assert!(run("library.index.start", json!({"filter":{"group":"aucun"}})).is_err());
        assert!(run("library.index.start", json!({"filter":{"text":"a;b"}})).is_err());
        assert!(
            run(
                "library.index.settings",
                json!({"schedule":{"automatic":true}})
            )
            .is_err()
        );
        run(
            "library.index.settings",
            json!({"schedule":{"automatic":false,"delayMilliseconds":2000,"intervalMinutes":120}}),
        )
        .unwrap();
        let s = run("library.index.start", a.clone()).unwrap();
        assert_eq!(s["state"]["indexed"], 128);
        assert_eq!(s["delay"], 2000);
        assert!(run("library.index.start", a).is_err());
        assert!(run("advance_index", json!({"runId":"stale"})).is_err());
        assert_eq!(
            run("library.index.pause", json!({})).unwrap()["state"]["nextStart"],
            128
        );
        assert!(
            db.original_index("library.index.get", &json!({}), || Role::User)
                .is_err()
        );
        drop(db);
        let db = root.open();
        let run = |op: &str, a: Value| db.original_index(op, &a, tech);
        let state = run("library.index.resume", json!({})).unwrap();
        assert_eq!(state["state"]["complete"], true);
        assert_eq!(state["state"]["runId"], s["state"]["runId"]);
        let items = run(
            "library.index.search",
            json!({"text":"","limit":100,"offset":100}),
        )
        .unwrap();
        assert_eq!(items["total"], 129);
        assert_eq!(items["items"].as_array().unwrap().len(), 29);
        assert_eq!(
            run("library.index.search", json!({"text":"#67"})).unwrap()["items"][0]["seed"]["ticket"]
                ["id"],
            "67"
        );
        assert_eq!(
            run("library.index.open", json!({"id":"67"})).unwrap()["number"],
            67
        );
        assert!(run("library.index.open", json!({"id":"200"})).is_err());
    }

    #[test]
    fn bge_embeddings_reuse_only_checked_batches() {
        let root = Fixture::new();
        let mut db = root.open();
        for id in 1..=10 {
            receive_doc(&mut db, crate::document::public_index_example(id), true)
        }
        db.index_command(15, "", tech).unwrap();
        let mut step = 0;
        let make = |items: &[String]| Ok(vec![vec![3u8; 1024]; items.len()]);
        assert!(
            db.embed_titles(tech, |texts| {
                step += 1;
                if step == 2 { Err(STALE) } else { make(texts) }
            })
            .is_err()
        );
        assert_eq!(step, 2);
        drop(db);
        let mut db = root.open();
        let mut sizes = vec![];
        db.embed_titles(tech, |texts| {
            sizes.push(texts.len());
            make(texts)
        })
        .unwrap();
        assert_eq!(sizes, [2]);
        assert_eq!(
            db.original_index("library.index.get", &json!({}), tech)
                .unwrap()["state"]["embedded"],
            10
        );
        assert!(db.embed_titles(tech, |_| panic!()).is_ok());
        assert!(
            db.semantic("Écran", tech, make)
                .unwrap()
                .contains("#1 • 1.000")
        );
        assert!(db.embed_titles(|| Role::User, |_| panic!()).is_err());
        receive_doc(&mut db, crate::document::public_index_example(1), false);
        assert!(db.semantic("Écran", tech, |_| panic!()).is_err());
        db.index_command(15, "", tech).unwrap();
        assert!(db.embed_titles(tech, |_| Ok(vec![vec![1; 12]])).is_err());
        db.embed_titles(tech, |texts| {
            assert_eq!(texts.len(), 1);
            make(texts)
        })
        .unwrap();
    }
    #[test]
    fn original_history_checkpoint_scope_abort_and_reopen() {
        let root = Fixture::new();
        let mut db = root.open();
        for i in 1..=PAGE + 1 {
            receive(&mut db, i as u64, "Fibre", true)
        }
        let state =
            |db: &Library, name: &str| db.history_command(name, tech(), &|| Ok(())).unwrap();
        assert!(
            db.history_command("library.history.resume", Role::User, &|| Ok(()))
                .is_err()
        );
        assert_eq!(state(&db, "library.history.resume")["running"], true);
        let before = db
            .original_read("library.search", &json!({"text":"Fibre"}), tech(), &|| {
                Ok(())
            })
            .unwrap();
        assert_eq!(state(&db, "advance")["indexed"], PAGE);
        assert_eq!(state(&db, "library.history.pause")["enabled"], false);
        drop(db);
        let mut db = root.open();
        assert_eq!(state(&db, "advance")["indexed"], PAGE);
        assert_eq!(state(&db, "library.history.get")["phase"], "paused");
        assert_eq!(
            db.history_command("library.history.get", Role::Admin, &|| Ok(()))
                .unwrap()["indexed"],
            0
        );
        state(&db, "library.history.resume");
        let n = std::cell::Cell::new(0);
        assert!(
            db.history_command("advance", tech(), &|| {
                n.set(n.get() + 1);
                if n.get() == 3 { Err(IO) } else { Ok(()) }
            })
            .is_err()
        );
        assert_eq!(state(&db, "library.history.get")["indexed"], PAGE);
        assert_eq!(state(&db, "advance")["phase"], "current");
        let search = |db: &Library, s: &str| {
            db.original_read("library.search", &json!({"text":s}), tech(), &|| Ok(()))
                .unwrap()
        };
        assert_eq!(before, search(&db, "Fibre"));
        assert_eq!(search(&db, "#129")["total"], 1);
        assert_eq!(search(&db, "inconnuunique")["total"], 0);
        receive(&mut db, 42, "inconnuunique", false);
        assert_eq!(state(&db, "library.history.get")["indexed"], 0);
        assert_eq!(search(&db, "inconnuunique")["total"], 1)
    }
    #[test]
    fn reference_631_index_filter_id_and_pacing() {
        let data: Value = serde_json::from_str(include_str!("../../../parity/index.json")).unwrap();
        for row in data["filters"].as_array().unwrap() {
            let parsed = Filter::parse(row["input"].as_str().unwrap());
            assert_eq!(parsed.is_ok(), row["ok"], "{row}");
            if let Ok(f) = parsed {
                let got = json!(f);
                for k in ["Status", "Text", "DateFrom", "DateTo", "Category"] {
                    assert_eq!(got[k], row[k])
                }
            }
        }
        for row in data["rates"].as_array().unwrap() {
            assert_eq!(delay(&row["delay"].to_string()).is_ok(), row["ok"])
        }
        for row in data["ids"].as_array().unwrap() {
            assert_eq!(
                json!(
                    connector::read_id(row["text"].as_str().unwrap())
                        .ok()
                        .map(|n| n.to_string())
                ),
                row["normalized"]
            )
        }
    }
    #[test]
    fn searchable_revision_rechecks_dates_visibility_scope_and_current_role() {
        let root = Fixture::new();
        let mut lib = root.open();
        assert!(Library::open(&root.0, SITE, tech()).is_err());
        assert!(Library::open(&root.0, SITE, Role::User).is_err());
        assert!(lib.index_command(16, "", tech).is_err());
        assert!(lib.index_command(15, "", tech).is_err());
        receive(&mut lib, 42, "Écran bleu", true);
        assert!(
            lib.index_command(15, "closed;imprimante;2026-10-19;2026-10-19;materiel", tech)
                .unwrap()
                .contains("1 retenus")
        );
        assert!(lib.index_command(16, "", tech).is_err());
        assert!(
            lib.index_command(18, "E\u{301}cran;2026-10-20;2026-10-20", tech)
                .unwrap()
                .contains("#42")
        );
        for input in [
            "Écran;2026-10-21;2026-10-21",
            "ExempleInterdit",
            "écran bureau",
        ] {
            let s = lib.index_command(18, input, tech).unwrap();
            assert!(
                s.contains("0 ticket(s) sur 1") && !s.contains("#42"),
                "{input}"
            );
        }
        assert!(
            lib.index_command(17, "reseau", tech)
                .unwrap()
                .contains("#42")
        );
        assert!(
            lib.index_command(18, "reseau", tech)
                .unwrap()
                .contains("0 ticket(s)")
        );
        assert_eq!(lib.reference("042", true, tech).unwrap(), 42);
        assert!(lib.reference("42", true, || Role::Admin).is_err());
        assert!(lib.index_command(17, "", || Role::User).is_err());
        let counter = std::cell::Cell::new(0);
        let revoked = || {
            let n = counter.get();
            counter.set(n + 1);
            if n >= 3 { Role::User } else { tech() }
        };
        assert!(lib.index_command(18, "Bureau", revoked).is_err());
        assert!(
            lib.index_command(22, "", tech)
                .unwrap()
                .contains("Matériel")
        );
        assert!(
            lib.index_command(15, "active", tech)
                .unwrap()
                .contains("0 retenus")
        );
        assert!(lib.reference("42", true, tech).is_err());
        assert!(lib.reference("42", false, tech).is_ok());
        assert!(lib.index_command(15, "", tech).is_ok());
        receive(&mut lib, 42, "Fibre", false);
        assert_eq!(lib.index_command(17, "Écran", tech).unwrap_err(), STALE);
        assert!(lib.reference("42", true, tech).is_err());
        lib.index_command(15, "", tech).unwrap();
        assert!(
            lib.index_command(18, "Écran", tech)
                .unwrap()
                .contains("0 ticket(s)")
        );
        assert!(
            lib.index_command(18, "Fibre", tech)
                .unwrap()
                .contains("#42")
        );
    }
    #[test]
    fn committed_prefix_survives_aborted_next_page_and_reopen() {
        let root = Fixture::new();
        let mut lib = root.open();
        for i in 1..=PAGE + 1 {
            receive(&mut lib, i as u64, "Fibre", true)
        }
        let keys = lib.keys("ticket/").unwrap();
        let mut h = lib.start_index("", tech(), &tech).unwrap();
        lib.save_page(&mut h, &keys[..PAGE], tech(), &tech).unwrap();
        assert!(lib.index_status(tech()).unwrap().contains("en pause"));
        let counter = std::cell::Cell::new(0);
        let revoke_at_commit = || {
            let n = counter.get();
            counter.set(n + 1);
            if n == 0 { tech() } else { Role::User }
        };
        assert!(
            lib.save_page(&mut h, &keys[PAGE..], tech(), &revoke_at_commit)
                .is_err()
        );
        drop(lib);
        let lib = root.open();
        let h = lib.checkpoint(tech()).unwrap();
        assert_eq!(h.included, PAGE);
        assert!(
            get::<Batch>(&lib.db, &page_key(&h.scope, 1))
                .unwrap()
                .is_none()
        );
        assert!(
            lib.index_command(18, "Fibre", tech)
                .unwrap()
                .contains("128 ticket(s) sur 128")
        );
        assert!(
            lib.index_command(16, "", tech)
                .unwrap()
                .contains("129 retenus")
        );
        assert!(
            lib.index_command(18, "Fibre", tech)
                .unwrap()
                .contains("129 ticket(s) sur 129")
        );
        let k = page_key(&h.scope, 1);
        let stale = Batch {
            run: team::guid().unwrap(),
            rows: vec![],
        };
        lib.commit(&[(k.clone(), encoded(&k, &stale).unwrap())], None, tech)
            .unwrap();
        assert!(lib.index_command(18, "Fibre", tech).is_err());
    }
}
