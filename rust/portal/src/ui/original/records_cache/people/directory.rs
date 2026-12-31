//! Identity selection in the active, verified installation. The personal key
//! is private. Calendar resources are the only documents eligible for sharing.
use super::*;
use demo::diary::live::schedule::{slots, zone};

const RETIRED: &str = "Cette identité a été retirée du calendrier. Actualisez la liste avant de choisir une personne.";
const AMBIGUOUS: &str = "Plusieurs identités correspondent à ce nom. Choisissez explicitement la bonne personne dans la liste.";

pub(super) struct Directory<'a> {
    pub store: &'a Store,
    pub role: Role,
    pub settings: &'a Value,
    pub file: Option<&'a LocalFileState>,
    pub author: &'a str,
    pub local_zone: &'a str,
    pub revision: u64,
}

fn field<'a>(v: &'a Value, limit: usize, error: &'static str) -> Local<&'a str> {
    if v.is_null() {
        return Ok("");
    }
    v.as_str()
        .filter(|s| s.encode_utf16().count() <= limit)
        .ok_or(error)
}

pub(super) struct Page<'a> {
    q: &'a str,
    offset: usize,
    limit: usize,
    pub current_only: bool,
}
impl<'a> Page<'a> {
    pub(super) fn parse(a: &'a Value) -> Local<Self> {
        let q = field(&a["search"], 300, "Champ texte invalide : search")?.trim();
        let offset = a
            .get("offset")
            .map_or(Some(0), Value::as_u64)
            .filter(|n| *n <= 1_000_000)
            .ok_or("Valeur numérique hors limites : offset")? as usize;
        let limit = a
            .get("limit")
            .map_or(Some(50), Value::as_u64)
            .filter(|n| (1..=100).contains(n))
            .ok_or("Valeur numérique hors limites : limit")? as usize;
        let current_only = a
            .get("currentOnly")
            .map_or(Some(false), Value::as_bool)
            .ok_or("Choix invalide : currentOnly")?;
        Ok(Self {
            q,
            offset,
            limit,
            current_only,
        })
    }
    pub(super) fn show(
        &self,
        people: &People,
        current: Option<&str>,
        message: &str,
        has_source: bool,
        revision: u64,
    ) -> Value {
        use glpi_pilot::ticket::treatment::contains;
        let current =
            current.map(|k| json!({"key":k,"label":people.get(k).map_or(k,|p|p.label.as_str())}));
        let mut matches: Vec<_> = people
            .iter()
            .filter(|(k, p)| {
                !self.current_only
                    && (self.q.is_empty() || contains(&p.label, self.q) || contains(k, self.q))
            })
            .collect();
        matches.sort_by(|(ka, a), (kb, b)| {
            demo::vues::by_text(&a.label, &b.label)
                .then_with(|| ka.encode_utf16().cmp(kb.encode_utf16()))
        });
        let total = matches.len();
        let page:Vec<_>=matches.into_iter().skip(self.offset).take(self.limit).map(|(k,p)|json!({
            "key":k,"label":p.label,"fromSource":p.count>0,"fromCalendar":p.calendar,"ticketCount":(p.count>0).then_some(p.count)
        })).collect();
        json!({"current":current,"revision":revision,"total":total,"people":page,"hasSource":has_source,
            "message":message,"offset":self.offset,"limit":self.limit})
    }
}

fn planning(people: &mut People, id: &str) {
    if !id.is_empty() {
        people
            .entry(id.to_owned())
            .or_insert_with(|| Person {
                label: id.to_owned(),
                ..Default::default()
            })
            .calendar = true;
    }
}

pub(super) fn create_label(a: &Value, separators: &str) -> Local<String> {
    let input = field(&a["label"], 300, "Champ texte invalide : label")?;
    if input.chars().any(char::is_control) {
        return Err("Saisissez un nom ou un identifiant sur une seule ligne.");
    }
    let name = technician_display(input);
    // Split the entered label with the same separators as the assignee
    // column, but never translate an explicit name through a value dictionary.
    let count = if separators.is_empty() || separators == ";\n|" {
        crate::harvest::dispatch::labels(&name).len()
    } else {
        demo::correspondance::State::restored(&json!({"multiValueSeparators":separators}))?
            .names("assignee", &name)
            .len()
    };
    if name.is_empty() || count != 1 {
        return Err(ONE);
    }
    Ok(name)
}
pub(super) fn matching(people: &People, name: String) -> Local<(String, String)> {
    let id = key(&name);
    let mut matching = people
        .iter()
        .filter(|(k, p)| key(k) == id || key(&p.label) == id);
    let known = matching.next();
    if matching.next().is_some() {
        return Err(AMBIGUOUS);
    }
    Ok(known.map_or((id, name), |(k, p)| (k.clone(), p.label.clone())))
}

impl Directory<'_> {
    fn catalogue(&self, roster: &Roster, only: bool) -> Local<(People, &'static str)> {
        // The always-visible button needs at most one saved resource. In
        // particular a broken planning file must not make it scan the table.
        let filter = only.then(|| roster.calendar_personal().unwrap_or_default());
        let mut people = People::new();
        for (k, label) in self
            .store
            .calendar_identity_labels(self.role, roster, filter)?
        {
            people.insert(
                k,
                Person {
                    label,
                    calendar: true,
                    count: 0,
                },
            );
        }
        if only {
            return Ok((people, ""));
        }
        let message = from_table(&mut people, self.file);
        let directory = self.store.calendar_directory(self.role, None)?;
        for k in directory.keys() {
            planning(&mut people, k)
        }
        // A tour belongs to a verified browser observation. Never enumerate
        // arbitrary stores when only a local file or no source is open.
        if let Some(f) = self.file
            && let Some(scope) = f.calendar_scope()
        {
            f.calendar_site(self.settings)?.ok_or(CHANGED)?;
            for k in self.store.tours(self.role, scope)?.scheduled_people() {
                planning(&mut people, &k)
            }
        }
        Ok((people, message))
    }
    pub(super) fn request(
        &self,
        roster: &mut Roster,
        op: &str,
        a: &Value,
        notice: &mut Option<Value>,
        guard: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        slots::access(self.role)?;
        guard()?;
        if op == "identity.get" {
            let page = Page::parse(a)?;
            let (people, message) = self.catalogue(roster, page.current_only)?;
            let value = page.show(
                &people,
                roster.calendar_personal().ok(),
                message,
                self.file.is_some(),
                self.revision,
            );
            guard()?;
            return Ok(value);
        }
        if a["revision"] != self.revision {
            return Err(CHANGED);
        }
        let (id, label, new) = match op {
            "identity.create" => {
                let separators = self.file.map_or_else(
                    || {
                        self.settings["dashboard"]["multiValueSeparators"]
                            .as_str()
                            .unwrap_or_default()
                    },
                    |f| f.mapping.separators(),
                );
                let name = create_label(a, separators)?;
                let (people, _) = self.catalogue(roster, false)?;
                let (id, label) = matching(&people, name)?;
                let new = !people.contains_key(&id);
                (id, label, new)
            }
            "identity.set" => {
                let id = field(&a["key"], 400, "Champ texte invalide : key")?;
                let (people, _) = self.catalogue(roster, false)?;
                let person = people.get(id).ok_or(REMOVED)?;
                (id.to_owned(), person.label.clone(), false)
            }
            _ => return Err(SCOPE),
        };
        let changed = roster.calendar_personal().ok() != Some(id.as_str());
        let revision = self
            .revision
            .checked_add(u64::from(changed))
            .ok_or(CHANGED)?;
        guard()?;
        if new {
            let zone = zone(self.local_zone)?;
            let resource = json!({"key":id,"label":label,"timeZoneId":zone.name()});
            self.store.create_calendar_identity(
                self.role,
                roster,
                &resource,
                self.author,
                &guard,
            )?;
        } else {
            if self.store.retired_identity(&id) {
                return Err(RETIRED);
            }
            self.store.choose_calendar_person(
                self.role,
                roster,
                &json!({"key":id}),
                self.author,
                &guard,
                (self.file, self.settings, self.local_zone),
            )?;
        }
        // 6.4 announces a resource only for a newly created person. A known
        // calendar or planning identity remains a selection, even via create.
        *notice = Some(if new {
            json!({"resource":id})
        } else {
            json!({"identity":id})
        });
        Ok(json!({"key":id,"label":label,"revision":revision}))
    }
}

#[cfg(test)]
mod session;
