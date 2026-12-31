//! Same WebView, list reader, scope checks and public citations as the native
//! tools. Nothing here accepts a ticket number, URL or excerpt from the page.
use super::*;
use serde_json::{Value, json};

const LOST: &str = "La connexion ou l’entité GLPI a changé. Rouvrez la session.";
pub(in crate::ui) mod capture;
pub(in crate::ui) mod ticket;
const EMPTY_RESULT: &str = "Aucun passage confirmé pour cette recherche dans le relevé.";
const SCOPE_WAIT: Duration = Duration::from_secs(300);
struct Answer {
    turn: Turn,
    conversation: String,
    request: String,
    at: String,
}
impl Answer {
    fn cited<'a>(
        &self,
        rows: &'a [Entry],
        seq: u64,
        conversation: &str,
        key: &str,
    ) -> Result<&'a Entry> {
        if self.conversation != conversation {
            return Err(EXPIRED);
        }
        let source = self
            .turn
            .sources
            .iter()
            .enumerate()
            .find(|(i, _)| key == format!("S{}", i + 1))
            .ok_or(MISSING)?
            .1;
        self.turn.current(rows, seq, source.id)
    }
    fn verified(&self, rows: &[Entry], seq: u64) -> Value {
        let sources:Vec<_>=self.turn.sources.iter().filter_map(|c|{
            let e=self.turn.current(rows,seq,c.id).ok()?;
            Some(json!({"ticketId":e.id.to_string(),"label":format!("#{} · {}",e.id,e.title),"text":c.excerpt}))
        }).collect();
        json!({"count":sources.len(),"sources":sources})
    }
    fn render(&self, rows: &[Entry], seq: u64) -> Result<Value> {
        let mut sources = vec![];
        for (i, c) in self.turn.sources.iter().enumerate() {
            let key = format!("S{}", i + 1);
            let e = self.cited(rows, seq, &self.conversation, &key)?;
            sources.push(json!({"key":key,"ticketId":e.id.to_string(),"label":format!("#{} · {}",e.id,e.title),
                "text":c.excerpt,"context":{"private":false,"date":c.date,"event":c.event,"status":e.status}}));
        }
        let count = sources.len();
        Ok(
            json!({"mode":"sources","answer":format!("{} ticket(s) avec un passage public correspondant dans le relevé GLPI.",count),
            "conversationId":self.conversation,"requestId":self.request,"observedAt":self.at,"sources":sources,"count":count,
            "modelExplanation":false,"action":null}),
        )
    }
}

pub(in crate::ui) struct Reader {
    session: Session,
    target: Option<(Citation, String)>,
    epoch: i64,
    connected: Instant,
    started: bool,
    next_probe: Instant,
    result: Option<Answer>,
    read_at: String,
    recovering: Option<Answer>,
    interrupted_at: Option<Instant>,
}
impl Reader {
    pub(in crate::ui) fn new(limits: Option<crate::workspace::sources::Limits>) -> Self {
        let mut session = Session::new();
        session.limits = limits;
        Self {
            session,
            target: None,
            epoch: policy::generation(),
            connected: Instant::now(),
            started: false,
            next_probe: Instant::now(),
            result: None,
            read_at: String::new(),
            recovering: None,
            interrupted_at: None,
        }
    }
    pub(in crate::ui) fn request_grid(&mut self) -> Result<()> {
        if self.started || self.session.capture.is_some() || !self.valid() {
            return Err(LOST);
        }
        self.session.capture = Some(Default::default());
        Ok(())
    }
    pub(in crate::ui) fn take_grid(
        &mut self,
        b: &Browser,
    ) -> Result<(glpi_pilot::copies::lists::List, String)> {
        if !self.ready(b) {
            return Err(LOST);
        }
        let scope = crate::analytics::scope(
            b.site.home(),
            self.session.role,
            self.session.scope.as_deref().ok_or(LOST)?,
        )?;
        let table = self
            .session
            .capture
            .take()
            .ok_or(LOST)?
            .finish(&self.session.run)?;
        if !self.ready(b) {
            return Err(LOST);
        }
        Ok((table, scope))
    }
    pub(in crate::ui) fn valid(&self) -> bool {
        !policy::blocked()
            && self.session.role != Role::User
            && self.epoch == policy::generation()
            && policy::profile().active() == self.session.role
    }
    pub(in crate::ui) fn ready(&self, b: &Browser) -> bool {
        self.valid()
            && matches!(b.page(), Some((_, Page::List)))
            && self.session.verify_relay(b).is_ok()
    }
    pub(in crate::ui) fn progress(&self) -> String {
        if self.started {
            self.session.run.status()
        } else {
            "Connectez-vous puis ouvrez la liste des tickets".into()
        }
    }
    pub(in crate::ui) fn connect(&mut self, b: &Browser) -> Result<bool> {
        if !self.valid() {
            return Err(LOST);
        }
        if !self.started {
            let _ = b.take();
            if self.connected.elapsed() > SCOPE_WAIT {
                return Err(operations::TIMEOUT);
            }
            if Instant::now() < self.next_probe {
                return Ok(false);
            }
            self.next_probe = Instant::now() + Duration::from_millis(650);
            let Some((revision, Page::List)) = b.page() else {
                return Ok(false);
            };
            let Some(scope) = b
                .read_objects(SCOPE.into())
                .and_then(|v| serde_json::from_value(v).ok())
            else {
                return Ok(false);
            };
            self.session.scope = Some(scope);
            if !self.session.confirmed() || b.current() != Some(revision) {
                return Ok(false);
            }
            self.session.revision = Some(revision);
            self.session.deadline = Instant::now() + Duration::from_secs(30);
            self.started = true;
        }
        Ok(true)
    }
    pub(in crate::ui) fn displayed_ready(&self, b: &Browser) -> bool {
        self.valid()
            && self.started
            && self.session.confirmed()
            && matches!(b.page(), Some((rev,Page::List)) if Some(rev)==self.session.revision)
            && b.read_objects(SCOPE.into()) == Some(json!(self.session.scope))
            && b.current() == self.session.revision
            && self.valid()
    }
    pub(in crate::ui) fn displayed_scope(&self, b: &Browser, total: usize) -> Result<String> {
        if !self.displayed_ready(b) {
            return Err(LOST);
        }
        self.session
            .limits
            .unwrap_or_default()
            .check(1, total, Some(total), false)?;
        crate::analytics::scope(
            b.site.home(),
            self.session.role,
            self.session.scope.as_deref().ok_or(LOST)?,
        )
    }
    pub(in crate::ui) fn advance(&mut self, b: &Browser) -> Result<bool> {
        if !self.connect(b)? {
            return Ok(false);
        }
        if self.session.run.step() != Step::Done {
            self.session.advance(b)?;
        }
        if self.session.run.step() != Step::Done {
            return Ok(false);
        }
        if !self.ready(b) {
            return Err(LOST);
        }
        self.read_at = team::stamp();
        Ok(true)
    }
    pub(in crate::ui) fn count(&self) -> usize {
        self.session.run.entries().len()
    }
    pub(in crate::ui) fn ask(&mut self, b: &Browser, args: &Value) -> Result<Value> {
        if !self.ready(b) {
            return Err(LOST);
        }
        let conv = args["conversationId"].as_str().unwrap_or("").trim();
        if !conv.is_empty()
            && self
                .result
                .as_ref()
                .is_none_or(|a| a.conversation != conv || a.turn.created.elapsed() > MAX_AGE)
        {
            return Err(EXPIRED);
        }
        let question = args["question"].as_str().ok_or(EMPTY_RESULT)?.trim();
        let request = args["requestId"].as_str().unwrap_or_default();
        if request.len() > 80
            || !request
                .bytes()
                .all(|c| c.is_ascii_alphanumeric() || c == b'-')
        {
            return Err(EXPIRED);
        }
        let turn = Turn::search(self.session.run.entries(), self.session.sequence, question)?;
        if !self.ready(b) {
            return Err(LOST);
        }
        let answer = Answer {
            conversation: if conv.is_empty() {
                team::guid()?
            } else {
                conv.into()
            },
            request: if request.is_empty() {
                turn.request.clone()
            } else {
                request.into()
            },
            at: self.read_at.clone(),
            turn,
        };
        let response = answer.render(self.session.run.entries(), self.session.sequence)?;
        self.interrupted_at = None;
        self.result = Some(answer);
        Ok(response)
    }
    pub(in crate::ui) fn open(
        &mut self,
        b: &Browser,
        conv: &str,
        key: &str,
        passage: &str,
    ) -> Result<u64> {
        if !self.ready(b) {
            return Err(LOST);
        }
        let answer = self.result.as_ref().ok_or(EXPIRED)?;
        if answer.turn.interrupted {
            return Err(EXPIRED);
        }
        let e = answer.cited(self.session.run.entries(), self.session.sequence, conv, key)?;
        let c = answer
            .turn
            .sources
            .iter()
            .find(|c| c.id == e.id)
            .ok_or(MISSING)?;
        if !c.excerpt.contains(passage) {
            return Err("Passage absent de la citation.");
        }
        b.go(&b.site.ticket(c.id)).map_err(|_| LOST)?;
        self.target = Some((c.clone(), passage.to_string()));
        self.session.phase = Action::Loading;
        self.session.deadline = Instant::now() + Duration::from_secs(30);
        self.session.fields.clear();
        self.session.limited = false;
        Ok(c.id)
    }
    pub(in crate::ui) fn advance_open(&mut self, b: &Browser) -> Result<Option<Value>> {
        let (c, _) = self.target.as_ref().ok_or(MISSING)?;
        let s = &mut self.session;
        let address = b.site.ticket(c.id);
        let Some((phase, scan)) = s.next_scan(b, &address)? else {
            return Ok(None);
        };
        s.due = Instant::now() + Duration::from_millis(380);
        match scan {
            Scan::Busy => s.phase = Action::Read(phase),
            Scan::Opened if phase == "open" => s.phase = Action::Read("wait"),
            Scan::Opened => return Err(LOST),
            Scan::Page {
                view,
                scope,
                treatment,
                limited,
                ..
            } => {
                if view.table.is_some() || s.scope.as_ref() != Some(&scope) || !b.at(&address) {
                    return Err(LOST);
                }
                s.fields.extend(view.sections);
                s.limited |= limited;
                if phase == "landing" && treatment {
                    s.phase = Action::Read("open");
                    return Ok(None);
                }
                let (c, quote) = self.target.take().ok_or(MISSING)?;
                let a = self.result.as_ref().ok_or(EXPIRED)?;
                let e = a.turn.current(s.run.entries(), s.sequence, c.id)?;
                let mut fresh = Entry::new(e.id, &e.title, &e.opened, &e.status)?;
                fresh.read_sections(&s.fields, s.limited);
                s.fields.clear();
                if !self.valid() || b.read_objects(SCOPE.into()) != Some(json!(scope)) {
                    return Err(LOST);
                }
                if quote.is_empty() {
                    return Ok(Some(json!({"opened":true})));
                }
                let same = !fresh.limited && fresh.hidden == 0 && anchor(&fresh) == c.anchor;
                let data = json!({"id":c.id.to_string(),"anchor":c.excerpt,"quote":quote,"kind":if c.event=="Titre"{""}else{&c.event},"date":c.date,"author":"","paint":true});
                let js = format!(
                    "window.frames.length===0 ? ({})({}) : 0",
                    include_str!("highlight.js"),
                    data
                );
                let matched = same && b.read_objects(js) == Some(json!(1));
                if !self.valid() || !b.at(&address) {
                    return Err(LOST);
                }
                return Ok(Some(json!({"opened":true,"matched":matched})));
            }
        }
        Ok(None)
    }
    pub(in crate::ui) fn interrupt(&mut self) {
        if self.session.role == Role::User {
            return;
        }
        if let Some(answer) = self.result.as_mut() {
            if !answer.turn.interrupted {
                self.interrupted_at = Some(Instant::now());
            }
            answer.turn.interrupted = true;
        }
    }
    pub(in crate::ui) fn recovery(&mut self, b: &Browser, args: &Value) -> Result<Option<Value>> {
        if !self.ready(b) {
            return Err(LOST);
        }
        self.prepare_recovery(args)
    }
    fn prepare_recovery(&mut self, args: &Value) -> Result<Option<Value>> {
        let none = Some(json!({"count":0}));
        let Some(answer) = self.result.as_ref() else {
            return Ok(none);
        };
        if !answer.turn.interrupted
            || answer.request.is_empty()
            || args["requestId"] != answer.request
        {
            return Ok(none);
        }
        if args["discard"] == true
            || self
                .interrupted_at
                .is_none_or(|t| t.elapsed() >= Duration::from_secs(300))
            || answer.turn.created.elapsed() > MAX_AGE
        {
            self.result = None;
            self.interrupted_at = None;
            return Ok(none);
        }
        if args["confirmed"] != true {
            return Ok(Some(json!({"count":answer.turn.sources.len()})));
        }
        let mut fresh = Session::new();
        fresh.limits = self.session.limits;
        fresh.scope = self.session.scope.clone();
        fresh.revision = self.session.revision;
        fresh.sequence = self.session.sequence;
        self.session = fresh;
        self.recovering = self.result.take();
        Ok(None)
    }
    pub(in crate::ui) fn recovered(&mut self) -> Result<Value> {
        let a = self.recovering.take().ok_or(EXPIRED)?;
        if self
            .interrupted_at
            .take()
            .is_none_or(|t| t.elapsed() >= Duration::from_secs(300))
        {
            return Err(EXPIRED);
        }
        Ok(a.verified(self.session.run.entries(), self.session.sequence))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn row(id: u64, case: &str) -> Entry {
        let mut e = Entry::new(id, "Imprimante", "2026-03-04", "Résolu").unwrap();
        let mut row = [
            "Suivi",
            "2026-03-11",
            "B",
            "Nouvelle bobine",
            "OK",
            "Publique",
        ];
        match case {
            "author" => row[2] = "C",
            "date" => row[1] = "2026-03-12",
            "body" => row[3] = "Autre texte",
            "confirmation" => row[4] = "Refus",
            "private" => row[5] = "Privée",
            "ambiguous" => row[5] = "Ambiguë",
            "mixed" if id == 42 => row[3] = "Autre texte",
            _ => (),
        }
        e.read_sections(
            &[Section {
                kind: "timeline".into(),
                name: "Échanges".into(),
                headers: [
                    "Type",
                    "Date",
                    "Auteur",
                    "Contenu",
                    "Informations",
                    "Visibilité",
                ]
                .map(String::from)
                .to_vec(),
                rows: vec![row.map(String::from).to_vec()],
            }],
            false,
        );
        e
    }
    fn answer() -> Answer {
        let rows = [row(42, ""), row(75, "")];
        Answer {
            turn: Turn::search(&rows, 1, "bobine;2026-03-11;2026-03-11").unwrap(),
            conversation: "conv".into(),
            request: "abc".into(),
            at: "".into(),
        }
    }
    #[test]
    fn original_recovery_matches_pinned_reference() {
        let cases: Value =
            serde_json::from_str(include_str!("../../../../../parity/live-recovery.json")).unwrap();
        let cases = cases.as_object().unwrap();
        assert_eq!(cases.len(), 13);
        for (case, expected) in cases {
            let mut reader = Reader::new(None);
            reader.session.role = if case == "user" {
                Role::User
            } else {
                Role::Tech
            };
            reader.result = Some(answer());
            reader.interrupt();
            if case == "expired" {
                reader.interrupted_at = Some(Instant::now() - Duration::from_secs(300))
            }
            let request = if case == "other" { "xyz" } else { "abc" };
            let preview = reader
                .prepare_recovery(&json!({"requestId":request,"dropPreview":true}))
                .unwrap()
                .unwrap();
            let command =
                json!({"requestId":"abc","confirmed":case!="discard","discard":case=="discard"});
            let result = reader
                .prepare_recovery(&command)
                .unwrap()
                .unwrap_or_else(|| {
                    let rows = if case == "missing" {
                        vec![]
                    } else {
                        vec![row(42, case), row(75, case)]
                    };
                    reader
                        .recovering
                        .take()
                        .unwrap()
                        .verified(&rows, reader.session.sequence)
                });
            let retry = reader
                .prepare_recovery(&json!({"requestId":"abc","confirmed":true}))
                .unwrap()
                .unwrap();
            assert_eq!(
                json!({"preview":preview["count"],"result":result,"retry":retry["count"]}),
                *expected,
                "{case}"
            );
        }
    }
    #[test]
    fn gui_citations_bind_the_answer_scope_and_exact_source() {
        let rows = [row(42, ""), row(75, "")];
        let a = answer();
        assert_eq!(a.cited(&rows, 1, "conv", "S2").unwrap().id, 75);
        assert!(a.cited(&rows, 2, "conv", "S2").is_err());
        assert!(a.cited(&rows, 1, "other", "S2").is_err());
        assert!(a.cited(&rows, 1, "conv", "75").is_err());
        assert!(a.cited(&[row(75, "author")], 1, "conv", "S2").is_err());
        assert_eq!(
            a.render(&rows, 1).unwrap()["sources"][0]["context"]["date"],
            "2026-03-11"
        );
    }
}
