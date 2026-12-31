//! Route a technician's question without accessing GLPI or preparing any write.
use super::{
    asked::{asked, normalize},
    references::{MAIL, UNIT, UNREAD, referenced_ids},
    route_patterns::*,
};
use crate::sheets::{content_words, distinctive};
use std::collections::HashSet;
use std::sync::LazyLock;

#[derive(Clone, Copy, PartialEq, Eq)]
enum Command {
    Search,
    Clarify,
    Action,
}

fn command(text: &str) -> Command {
    let text = POLITE.replace(text.trim(), "");
    if CLOSE.is_match(text.trim_end_matches(['?', '.', '!']).trim_end()) || COMMAND.is_match(&text)
    {
        Command::Action
    } else if CLARIFY.is_match(&text) {
        Command::Clarify
    } else {
        Command::Search
    }
}

/// Same read-only boundary as the assistant, before interpreting a question.
pub fn requests_action(q: &str) -> bool {
    NEW_TICKET.is_match(q) || includes_action(q) || command(q) == Command::Action
}

fn includes_action(q: &str) -> bool {
    if q.contains(['«', '"']) || QUERY.is_match(q) {
        return false;
    }
    let mut parts = THEN.split(q);
    let first = parts.next().unwrap_or_default();
    let Some(last) = parts.next() else {
        return false;
    };
    !first.trim().is_empty()
        && parts.next().is_none()
        && command(&HELD.replace(last.trim(), "$1 ce ticket")) == Command::Action
}

/// A request for a summary. Creation and compound actions remain GLPI requests.
pub fn ticket_to_tell(question: &str, held: &str) -> Option<String> {
    if NEW_TICKET.is_match(question) || includes_action(question) {
        None
    } else {
        asked(question, held)
    }
}

fn beside(question: &str) -> (String, usize) {
    static ASKING: LazyLock<HashSet<String>> =
        LazyLock::new(|| content_words(ASKING_TERMS).into_iter().collect());
    let said = REFERENCE
        .replace_all(question, " ")
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ");
    let said = said.trim_matches([' ', ':', ',', ';', '.', '-', '–', '—', '(', ')', '[', ']']);
    let count = distinctive(said)
        .iter()
        .filter(|term| !ASKING.contains(*term))
        .count();
    (said.to_owned(), count)
}

fn names_ticket(q: &str) -> bool {
    let clean = ERROR_NUMBER.replace_all(q, " ");
    TICKET_NUMBER.captures_iter(&clean).any(|cap| {
        cap.name("number")
            .is_none_or(|n| !WIDTH.is_match(&clean[n.end()..]))
    })
}

fn ticket(q: &str) -> bool {
    TICKET
        .find_iter(q)
        .any(|m| m.as_str().contains('#') || !UNIT.is_match(&q[m.end()..]))
}

// An isolated reference can name a ticket, but "#3" beside a printer need not.
fn numbers(q: &str) -> Vec<String> {
    let mut ids = referenced_ids(q);
    if MAIL.is_match(q) && !ids.is_empty() {
        return ids;
    }
    if ids.is_empty() {
        if let Some(cap) = BARE.captures(q)
            && !UNIT.is_match(&q[cap.get(0).unwrap().end()..])
            && beside(&BARE.replace_all(q, " ")).1 == 0
        {
            let id = cap["id"].trim_start_matches('0');
            if !id.is_empty() {
                ids.push(id.to_owned());
            }
        }
        return ids;
    }
    if ids.len() > 1 && LABEL.is_match(q) {
        ids.truncate(1);
    }
    if !ticket(q) && beside(q).1 > 0 {
        ids.clear();
    }
    ids
}

fn calendar(q: &str) -> bool {
    let text = q
        .trim()
        .trim_end_matches(['.', '?', '!', ' '])
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ");
    CALENDAR.captures(&text).is_some_and(|c| {
        c.name("state").unwrap().end() < text.len()
            && c.name("group")
                .or_else(|| c.name("first"))
                .is_none_or(|s| !BAD_GROUP.is_match(&normalize(s.as_str())))
    })
}

struct Reading<'a> {
    q: &'a str,
    plain: String,
    ids: Vec<String>,
    named: bool,
    another: bool,
    status: bool,
    command: Command,
    compound: bool,
}

impl<'a> Reading<'a> {
    fn new(q: &'a str) -> Self {
        let plain = normalize(q);
        let status = STATUS.is_match(TITLE.split(&plain).next().unwrap_or(""));
        let named = names_ticket(q);
        Self {
            q,
            plain,
            ids: numbers(q),
            named,
            another: named && ticket(q) || UNREAD.is_match(q),
            status,
            command: command(q),
            compound: NEW_TICKET.is_match(q) || includes_action(q),
        }
    }

    fn answers(&self) -> bool {
        let p = self.plain.as_str();
        !(self.compound
            || self.named && self.another
            || !self.ids.is_empty()
            || HISTORY.is_match(self.q)
            || matches!(
                p,
                "suite"
                    | "la suite"
                    | "suivant"
                    | "page suivante"
                    | "continuer"
                    | "reprendre la recherche"
                    | "continuer la recherche"
                    | "modules"
                    | "liste des modules"
            )
            || DOCS.find_iter(p).any(|m| {
                let last = m.as_str().split_whitespace().next_back();
                !matches!(last,Some("ticket"|"tickets"|"glpi")) || !EXISTING.is_match(&p[m.end()..])
            })
            || GLPI.is_match(p)
            // The status-list grammar always names a ticket state or
            // begins with one of the explicit GLPI list/count requests.
            || self.status
            || self.command == Command::Action
            || self.command == Command::Clarify && WRITTEN.is_match(p)
            || OWN.is_match(p)
            || calendar(self.q))
    }

    fn helps(&self) -> bool {
        let mail = MAIL.is_match(self.q);
        if self.compound
            || (!mail && HISTORY.is_match(self.q))
            || !(self.command == Command::Search
                || self.command == Command::Clarify && self.plain.starts_with("propos"))
        {
            return false;
        }
        if HELP.is_match(&self.plain) && !NO_HELP.is_match(&self.plain) {
            return true;
        }
        if !mail && !LABEL.is_match(self.q) {
            return false;
        }
        let (said, count) = beside(self.q);
        let plain = normalize(&said);
        !FACT.is_match(&plain)
            && !ORDER.is_match(&plain)
            && (count >= 2 || count == 1 && BROKEN.is_match(&plain))
            && (mail || Reading::new(&said).answers())
    }
}

/// Return whether the assistant serves this question and the ticket whose
/// problem it should help with, if any. Summary requests take precedence.
pub fn assistant_reads(question: &str, held: &str) -> (bool, String) {
    let r = Reading::new(question);
    if let [id] = r.ids.as_slice()
        && r.helps()
    {
        return (true, id.clone());
    }
    let orders = SHORT_ORDER.is_match(&r.plain) || !held.is_empty() && r.status;
    let answers = r.answers();
    if !held.is_empty()
        && r.ids.is_empty()
        && !r.another
        && !orders
        && !GLPI.is_match(&r.plain)
        && (answers || r.helps())
    {
        return (true, held.to_owned());
    }
    (answers && !orders, String::new())
}
