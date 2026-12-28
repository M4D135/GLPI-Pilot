//! Projection of an already authorized, visible read. No navigation or submission.
use super::*;
use crate::{read::View, schedule};
use chrono::{NaiveDate, NaiveDateTime};
use glpi_pilot::{
    history::parse_date,
    ticket::treatment::{self, Section},
};
use serde_json::{Value, json};
use std::fmt::Write as _;
const BAD: &str = "Vérifiez les coordonnées, le numéro de page et les filtres de la fiche.";
const OLD: &str = "La fiche a changé. Relisez ses rubriques avant de continuer.";
const HOW: &str = "Lecture ; rubrique ; page ; taille ; texte ; type ; auteur ; début ; fin ; ligne à cibler. Dates AAAA-MM-JJ. Seuls les deux premiers champs sont obligatoires.";
const LIMIT: &str = "Affichage trop long. Réduisez la page ou le filtre.";
pub(crate) fn help(task: usize) -> &'static str {
    match task {
        22 => {
            "Rubriques de la fiche ouverte. Les numéros de ligne et de colonne commencent à 1. Copiez le code de lecture pour les autres vues."
        }
        23 => HOW,
        24 => {
            "Lecture ; rubrique ; ligne ; colonne. Affiche tout le texte de la cellule sur la fiche courante."
        }
        25 => {
            "Recherche dans toute la fiche, sans distinction de casse ni d’accents. Jusqu’à 500 caractères."
        }
        26 => {
            "Lecture ; document ou relation ; page ; taille. Liens validés uniquement, aucune ouverture."
        }
        27 => {
            "Tâches, validations et attentes visibles à la dernière lecture. Vérifiez la couverture avant de décider."
        }
        28 => {
            "Conserver sur ce poste les filtres de la rubrique. Même saisie que pour consulter une rubrique."
        }
        _ => {
            "Retrouver ma page et mes filtres pour la fiche ouverte si son contenu n’a pas changé."
        }
    }
}
fn index(s: &str, cap: usize) -> Result<usize> {
    s.parse::<usize>()
        .ok()
        .filter(|v| (1..=cap).contains(v))
        .map(|n| n - 1)
        .ok_or(BAD)
}
fn preview(text: &str, limit: usize) -> String {
    let mut length = 0;
    for (i, c) in text.char_indices() {
        length += c.len_utf16();
        if length > limit {
            return format!("{}… [texte tronqué dans cet aperçu]", &text[..i]);
        }
    }
    text.to_owned()
}
fn key(s: &Section) -> String {
    [s.name.as_str(), s.kind.as_str()]
        .into_iter()
        .filter(|s| !s.trim().is_empty())
        .collect::<Vec<_>>()
        .join(" · ")
}
fn fingerprint(view: &View) -> String {
    let mut h = Sha256::new();
    let mut add = |value: &str| {
        h.update((value.len() as u64).to_le_bytes());
        h.update(value.as_bytes())
    };
    for s in &view.sections {
        add(&key(s));
        add(&s.headers.len().to_string());
        for v in &s.headers {
            add(v)
        }
        add(&s.rows.len().to_string());
        for row in &s.rows {
            add(&row.len().to_string());
            for v in row {
                add(v)
            }
        }
    }
    format!("{:x}", h.finalize())
}
#[derive(Default)]
struct Query<'a> {
    section: usize,
    page: usize,
    size: usize,
    focus: Option<usize>,
    filter: treatment::Filter<'a>,
    search: &'a str,
}
fn day(raw: &str) -> Result<Option<NaiveDate>> {
    if raw.is_empty() {
        return Ok(None);
    }
    NaiveDate::parse_from_str(raw, "%Y-%m-%d")
        .map(Some)
        .map_err(|_| BAD)
}
impl<'a> Query<'a> {
    fn parse(raw: &'a str) -> Result<Self> {
        let fields = raw.split(';').map(str::trim).collect::<Vec<_>>();
        let get = |i: usize, default: &'a str| {
            fields
                .get(i)
                .copied()
                .filter(|s| !s.is_empty())
                .unwrap_or(default)
        };
        let filter = treatment::Filter {
            kind: get(4, ""),
            author: get(5, ""),
            from: day(get(6, ""))?,
            to: day(get(7, ""))?,
        };
        let search = get(3, "");
        if fields.len() > 9
            || raw.chars().any(char::is_control)
            || filter.kind.encode_utf16().count() > 100
            || filter.author.encode_utf16().count() > 200
            || search.encode_utf16().count() > 500
            || filter.from.zip(filter.to).is_some_and(|(a, b)| a > b)
        {
            return Err(BAD);
        }
        Ok(Self {
            section: index(get(0, ""), 4000)?,
            page: index(get(1, "1"), 100_001)?,
            size: index(get(2, "50"), 100)? + 1,
            search,
            filter,
            focus: if get(8, "").is_empty() {
                None
            } else {
                Some(index(fields[8], 100_001)?)
            },
        })
    }
    fn select(self, s: &Section) -> Result<(usize, Vec<usize>, usize)> {
        if self.focus.is_some_and(|i| i >= s.rows.len()) {
            return Err(BAD);
        }
        let selected =
            (s.kind == "timeline").then(|| treatment::select(std::slice::from_ref(s), self.filter));
        let unreadable = selected.as_ref().map_or(0, |t| t.unreadable);
        let mut allowed = selected.as_ref().map(|t| t.rows.iter().copied().peekable());
        let mut page = self.page;
        let mut out = Vec::new();
        for (i, row) in s.rows.iter().enumerate() {
            if let Some(it) = &mut allowed
                && it.next_if(|v| std::ptr::eq(*v, row.as_slice())).is_none()
            {
                continue;
            }
            if !self.search.is_empty() && !row.iter().any(|c| treatment::contains(c, self.search)) {
                continue;
            }
            if self.focus == Some(i) {
                page = out.len() / self.size
            }
            out.push(i);
        }
        Ok((page, out, unreadable))
    }
}
pub(crate) struct Reading<'a> {
    site: String,
    ticket: u64,
    code: String,
    content: String,
    view: &'a View,
}
impl<'a> Reading<'a> {
    pub fn new(view: &'a View, site: &str, ticket: u64, revision: u64) -> Result<Self> {
        if view.sections.is_empty() || view.table.is_some() || ticket == 0 {
            return Err(OLD);
        }
        let content = fingerprint(view);
        let code = crate::document::hash(format!(
            "{site}\n{ticket}\n{revision}\n{}\n{content}",
            view.evidence.stamp
        ))[..12]
            .to_owned();
        Ok(Self {
            site: crate::document::hash(site),
            ticket,
            code,
            content,
            view,
        })
    }
    fn suffix<'b>(&self, input: &'b str) -> Result<&'b str> {
        let (token, rest) = input.split_once(';').ok_or(BAD)?;
        if token.trim() != self.code {
            return Err(OLD);
        }
        Ok(rest.trim())
    }
    fn section(&self, i: usize) -> Result<&Section> {
        self.view.sections.get(i).ok_or(BAD)
    }
    fn page(&self, raw: &str) -> Result<String> {
        let query = Query::parse(raw)?;
        let s = self.section(query.section)?;
        let (idx, size) = (query.section + 1, query.size);
        let (page, rows, bad) = query.select(s)?;
        let mut out = format!(
            "Lecture {} • rubrique {idx} • {} • page {} • {} ligne(s) • {bad} date(s) illisible(s)",
            self.code,
            key(s),
            page + 1,
            rows.len()
        );
        for &i in rows.iter().skip(page * size).take(size) {
            write!(out, "\r\n\r\nLigne {}", i + 1).unwrap();
            for (j, text) in s.rows[i].iter().enumerate() {
                write!(
                    out,
                    "\r\n{} • {} • {}",
                    j + 1,
                    header(s, j),
                    preview(text, 12000)
                )
                .unwrap();
                if out.len() > 2 * 1024 * 1024 {
                    return Err(LIMIT);
                }
            }
        }
        Ok(out)
    }
    fn cell(&self, raw: &str) -> Result<String> {
        let mut values = raw.split(';').map(str::trim);
        let mut next = || index(values.next().ok_or(BAD)?, 100_001);
        let s = self.section(next()?)?;
        let (r, c) = (next()?, next()?);
        if values.next().is_some() {
            return Err(BAD);
        }
        let value = s.rows.get(r).and_then(|row| row.get(c)).ok_or(BAD)?;
        Ok(format!(
            "{} • {} • ligne {} • colonne {}\r\n{value}",
            key(s),
            header(s, c),
            r + 1,
            c + 1
        ))
    }
    fn search(&self, term: &str) -> Result<String> {
        if term.encode_utf16().count() > 500 {
            return Err(BAD);
        }
        let hits = treatment::search(&self.view.sections, term, 2000);
        let mut out = format!(
            "Lecture {} • {} résultat(s) sur la fiche visible • maximum 2 000",
            self.code,
            hits.len()
        );
        for h in hits {
            write!(
                out,
                "\r\n\r\nRubrique {} • {} • ligne {}\r\n{}",
                h.section + 1,
                key(h.data),
                h.row + 1,
                preview(&h.text(), 6000)
            )
            .unwrap();
            if out.len() > 2 * 1024 * 1024 {
                return Err(LIMIT);
            }
        }
        Ok(out)
    }
    fn links(&self, raw: &str) -> Result<String> {
        let mut fields = raw.split(';').map(str::trim);
        let kind = fields.next().ok_or(BAD)?;
        let document = match kind {
            "document" => true,
            "relation" => false,
            _ => return Err(BAD),
        };
        let page = index(fields.next().unwrap_or("1"), 100001)?;
        let size = index(fields.next().unwrap_or("50"), 100)? + 1;
        if fields.next().is_some() {
            return Err(BAD);
        }
        let keep = || {
            self.view
                .links
                .iter()
                .enumerate()
                .filter(|(_, l)| l.ticket == self.ticket && l.document == document)
        };
        let mut out = format!(
            "Lecture {} • {} {kind}(s) validé(s) • page {} • jusqu’à 100 liens sur la fiche",
            self.code,
            keep().count(),
            page + 1
        );
        for (n, item) in keep().skip(page * size).take(size) {
            write!(
                out,
                "\r\n{} • #{} • {}\r\n{}",
                n + 1,
                item.identity,
                preview(&item.filename, 2000),
                item.target
            )
            .unwrap()
        }
        Ok(out)
    }
    pub fn show(&self, task: usize, raw: &str) -> Result<String> {
        match task {
            22 => {
                let mut out = format!(
                    "Lecture {} • ticket #{} • rubriques visibles\r\nExemple • {};1;1;50",
                    self.code, self.ticket, self.code
                );
                for (i, s) in self.view.sections.iter().enumerate() {
                    write!(
                        out,
                        "\r\n{} • {} • {} ligne(s) • {} colonne(s)",
                        i + 1,
                        key(s),
                        s.rows.len(),
                        s.headers.len()
                    )
                    .unwrap();
                }
                Ok(out)
            }
            23 => self.page(self.suffix(raw)?),
            24 => self.cell(self.suffix(raw)?),
            25 => self.search(raw),
            26 => self.links(self.suffix(raw)?),
            27 => insights(self.view),
            _ => Err(BAD),
        }
    }
}
fn header(s: &Section, c: usize) -> String {
    s.headers
        .get(c)
        .cloned()
        .unwrap_or_else(|| format!("Colonne {}", c + 1))
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Position {
    site: String,
    ticket: u64,
    content: String,
    query: String,
}
impl Store {
    fn position_path(&self, id: u64) -> PathBuf {
        self.root.join(format!("lecture-{id}.v1"))
    }
    pub fn save_position(&self, role: Role, read: &Reading<'_>, input: &str) -> Result<String> {
        require(role, false)?;
        if read.site != self.data.site {
            return Err(OLD);
        }
        let raw = read.suffix(input)?;
        let q = Query::parse(raw)?;
        if q.page > 20 || raw.len() > 4096 {
            return Err(BAD);
        }
        let page = read.page(raw)?;
        let pos = Position {
            site: self.data.site.clone(),
            ticket: read.ticket,
            content: read.content.clone(),
            query: raw.to_owned(),
        };
        team::write(&self.position_path(read.ticket), &sealed(&pos)?, true)?;
        Ok(format!("Position enregistrée sur ce poste.\r\n{page}"))
    }
    pub fn resume_position(&self, role: Role, read: &Reading<'_>) -> Result<String> {
        require(role, false)?;
        if read.site != self.data.site {
            return Err(OLD);
        }
        let path = self.position_path(read.ticket);
        if !path.try_exists().map_err(|_| IO)? {
            return Err("Aucune position enregistrée pour cette fiche.");
        }
        let pos: Position = decode(&path)?;
        if pos.site != self.data.site || pos.ticket != read.ticket || pos.content != read.content {
            return Err(OLD);
        }
        Ok(format!(
            "Filtres • {};{}\r\n{}",
            read.code,
            pos.query,
            read.page(&pos.query)?
        ))
    }
}
fn field<'a>(item: &'a Value, k: &str) -> &'a str {
    item[k].as_str().unwrap_or_default()
}
fn date(text: &str) -> Option<NaiveDateTime> {
    if let Ok(date) = chrono::DateTime::parse_from_rfc3339(text) {
        schedule::local_time(date.timestamp())
    } else {
        parse_date(text)
    }
}
fn task(item: &Value, at: NaiveDateTime) -> Result<glpi_pilot::observations::Deadline> {
    let due = field(item, "due");
    let ticks = |d: NaiveDateTime| d.and_utc().timestamp_millis();
    let t: glpi_pilot::observations::Task = serde_json::from_value(json!({
        "observed":ticks(at),"explicit":!due.is_empty(),"due":date(due).map(ticks),
        "plannedEnd":date(field(item,"plannedEnd")).map(ticks),
        "finished":date(field(item,"completedAt")).is_some(),
        "status":glpi_pilot::context::plain(field(item,"status"))
    }))
    .map_err(|_| BAD)?;
    Ok(t.assess())
}
fn pending(status: &str) -> Option<bool> {
    match glpi_pilot::context::plain(status).as_str() {
        "en attente" | "waiting" | "pending" | "demande" | "demandee" | "2" => Some(true),
        "acceptee" | "accepted" | "refusee" | "refused" | "3" | "4" => Some(false),
        _ => None,
    }
}
fn yes(value: Option<bool>) -> &'static str {
    match value {
        Some(true) => "oui",
        Some(false) => "non",
        None => "indéterminé",
    }
}
fn insights(view: &View) -> Result<String> {
    let stamp = view.evidence.stamp;
    let at = schedule::local_time(stamp).ok_or(BAD)?;
    let mut seen = std::collections::BTreeSet::new();
    let mut text = String::new();
    let (mut tasks, mut late, mut unknown, mut validations, mut waits) = (0, 0, 0, 0, 0);
    for item in &view.evidence.items {
        let get = |k| field(item, k);
        let id = get("identity");
        let kind = get("kind");
        if !id.is_empty() && !seen.insert((kind, id)) {
            continue;
        }
        let detail = match kind {
            "task" => {
                let d = task(item, at)?;
                tasks += 1;
                late += usize::from(d.overdue == Some(true));
                unknown += usize::from(d.overdue.is_none());
                let due = if !get("due").is_empty() {
                    get("due")
                } else {
                    get("plannedEnd")
                };
                format!(
                    "Tâche • échéance ou fin prévue {due} • terminée {} • dépassée {}",
                    yes(d.completed),
                    yes(d.overdue)
                )
            }
            "validation" => {
                let open = pending(get("status"));
                validations += usize::from(open == Some(true));
                let age = date(get("requestedAt"))
                    .filter(|d| open == Some(true) && *d <= at)
                    .map_or_else(String::new, |d| format!(" • {} h", (at - d).num_hours()));
                format!("Validation • en attente {}{age}", yes(open))
            }
            "waiting" => {
                waits += 1;
                let ongoing = matches!(
                    glpi_pilot::context::plain(get("status")).as_str(),
                    "en attente" | "waiting" | "pending"
                );
                let end = date(get("waitingEnd")).or_else(|| ongoing.then_some(at));
                let duration = date(get("waitingStart"))
                    .zip(end)
                    .filter(|(a, b)| b >= a)
                    .map_or_else(
                        || "durée inconnue".into(),
                        |(a, b)| format!("{} min", (b - a).num_minutes()),
                    );
                format!("Attente • {} • {duration}", get("waitingReason"))
            }
            _ => continue,
        };
        write!(
            text,
            "\r\n{detail} • {} • {} • {}",
            get("title"),
            get("owner"),
            get("status")
        )
        .unwrap();
        if text.len() > 2 * 1024 * 1024 {
            return Err(LIMIT);
        }
    }
    let old = if std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs() as i64
        - stamp
        > 3600
    {
        " • Actualisez les échéances."
    } else {
        ""
    };
    let docs = view.links.iter().filter(|l| l.document).count();
    Ok(format!(
        "Lecture locale {at} • {} rubrique(s) visible(s) uniquement{old}\r\nTâches • {late} dépassée(s) sur {tasks}, {unknown} indéterminée(s)\r\nValidations en attente • {validations}\r\nAttentes observées • {waits}\r\nDocuments validés • {docs} • relations validées • {}{text}",
        view.sections.len(),
        view.links.len() - docs
    ))
}

#[cfg(test)]
mod tests {
    use super::*;
    const HOME: &str = "https://fixture.example/glpi/";
    fn sample() -> (View, Value) {
        let data: Value =
            serde_json::from_str(include_str!("../../../parity/reading.json")).unwrap();
        let sections = data["sections"]
            .as_array()
            .unwrap()
            .iter()
            .map(|s| {
                let part = Section {
                    name: field(s, "name").to_owned(),
                    kind: field(s, "kind").to_owned(),
                    headers: serde_json::from_value(s["headers"].clone()).unwrap(),
                    rows: serde_json::from_value(s["rows"].clone()).unwrap(),
                };
                assert_eq!(key(&part), s["key"]);
                part
            })
            .collect();
        let evidence = crate::read::Evidence {
            stamp: chrono::DateTime::parse_from_rfc3339("2026-12-10T12:00:00Z")
                .unwrap()
                .timestamp(),
            items: serde_json::from_value(data["items"].clone()).unwrap(),
        };
        (
            View {
                title: "Fiche fictive".into(),
                table: None,
                rows: vec![],
                links: vec![],
                sections,
                evidence: Box::new(evidence),
            },
            data,
        )
    }
    #[test]
    fn published_search_coordinates_filters_and_unreadable_dates() {
        let (view, data) = sample();
        assert_eq!(data["queries"].as_array().unwrap().len(), 12);
        for case in data["queries"].as_array().unwrap() {
            let hits = treatment::search(&view.sections, field(case, "q"), 2000)
                .into_iter()
                .map(|h| json!({"section":h.section,"row":h.row,"text":h.text()}))
                .collect::<Vec<_>>();
            assert_eq!(json!(hits), case["hits"], "{case}")
        }
        let cases = data["filters"].as_array().unwrap();
        assert_eq!(cases.len(), 12);
        for case in cases {
            let dates = if case["dated"] == true {
                ";2026-12-01;2026-12-05"
            } else {
                ""
            };
            let raw = format!(
                "1;1;10;;{};{}{dates}",
                field(case, "kind"),
                field(case, "author")
            );
            let (_, indices, unreadable) = Query::parse(&raw)
                .unwrap()
                .select(&view.sections[0])
                .unwrap();
            assert_eq!(json!(indices), case["indices"]);
            assert_eq!(unreadable, case["unreadable"]);
        }
    }
    #[test]
    fn published_deadlines_validation_and_links() {
        let (view, data) = sample();
        let at = schedule::local_time(view.evidence.stamp).unwrap();
        let mut tasks = Vec::new();
        let mut validations = Vec::new();
        for row in &view.evidence.items {
            if field(row, "kind") == "task" {
                let d = task(row, at).unwrap();
                tasks.push(json!({"Completed":d.completed,"Overdue":d.overdue}))
            } else {
                validations.push(pending(field(row, "status")))
            }
        }
        assert_eq!((tasks.len(), validations.len()), (7, 6));
        assert_eq!(json!(tasks), data["tasks"]);
        assert_eq!(json!(validations), data["pending"]);
        assert!(
            insights(&view)
                .unwrap()
                .contains("2 dépassée(s) sur 7, 2 indéterminée(s)")
        );
        let site = crate::site::Site::parse(HOME).unwrap();
        let links = data["links"].as_array().unwrap();
        assert_eq!(links.len(), 6);
        for link in links {
            let raw = json!({"sections":[{"kind":"text","name":"Documents","headers":["titre"],"rows":[["essai"]],"observations":[link["item"]]}]});
            let received =
                crate::read::decode(&site, crate::site::Page::Ticket(42), &raw.to_string())
                    .unwrap();
            assert_eq!(json!(!received.links.is_empty()), link["allowed"], "{link}");
        }
    }
    #[test]
    fn focus_after_filter_whole_cell_and_changed_binding() {
        let (mut view, _) = sample();
        let private = format!("{}🚲FIN", "I".repeat(11999));
        view.sections[0].rows[3][3] = private;
        let reader = Reading::new(&view, HOME, 42, 1).unwrap();
        let code = &reader.code;
        let page = reader
            .show(23, &format!("{code};1;1;1;;suivi;elodie;;;4"))
            .unwrap();
        assert!(
            page.contains("page 3")
                && page.contains("Ligne 4")
                && page.contains("tronqué")
                && !page.contains("FIN")
        );
        let full = reader.show(24, &format!("{code};1;4;4")).unwrap();
        assert!(full.ends_with("🚲FIN"));
        for bad in ["1;0;1", "1;2;0", "3;1;1", "1;1;1;2", "1;1;7"] {
            assert_eq!(reader.show(24, &format!("{code};{bad}")), Err(BAD));
        }
        for bad in [
            "1;1;101",
            "1;2;0",
            "0",
            "1;;;;;;2026-12-31;2026-12-01",
            "1;;;;;;inconnue",
        ] {
            assert_eq!(reader.show(23, &format!("{code};{bad}")), Err(BAD));
        }
        let old = format!("{code};1;1;4");
        for (ticket, r) in [(42, 2), (43, 1)] {
            assert_eq!(
                Reading::new(&view, HOME, ticket, r).unwrap().show(24, &old),
                Err(OLD)
            )
        }
    }
    #[test]
    fn encrypted_position_tracks_site_and_refuses_changed_text() {
        let root = std::env::temp_dir().join(format!("glpi-lecture-{}", team::guid().unwrap()));
        std::fs::create_dir(&root).unwrap();
        let (mut view, _) = sample();
        {
            let store = Store::open(&root, HOME, Role::Tech).unwrap();
            let current = Reading::new(&view, HOME, 42, 1).unwrap();
            let raw = format!("{};1;1;20;reseau", current.code);
            assert!(store.save_position(Role::User, &current, &raw).is_err());
            store.save_position(Role::Tech, &current, &raw).unwrap();
            assert!(store.data.cache.pending.is_empty());
            assert!(
                !std::fs::read(store.position_path(42))
                    .unwrap()
                    .windows(6)
                    .any(|w| w == b"reseau")
            );
            let other = Reading::new(&view, "https://other.example/", 42, 1).unwrap();
            assert_eq!(store.resume_position(Role::Tech, &other), Err(OLD));
        }
        {
            let store = Store::open(&root, HOME, Role::Tech).unwrap();
            let r = Reading::new(&view, HOME, 42, 2).unwrap();
            assert!(store.resume_position(Role::User, &r).is_err());
            assert!(
                store
                    .resume_position(Role::Tech, &r)
                    .unwrap()
                    .contains("Vérifier réseau")
            );
            view.sections[0].rows[0][3] = "Modifié".into();
            let next = Reading::new(&view, HOME, 42, 3).unwrap();
            assert_eq!(store.resume_position(Role::Tech, &next), Err(OLD));
        }
        std::fs::remove_dir_all(root).unwrap()
    }
}
