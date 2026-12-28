//! Ticket identities in the shared calendar use WorkplaceStore.TicketKey.
use super::*;
use crate::{
    harvest::{Run, Step},
    site::Site,
};
const STALE: &str = "Relevé absent, incomplet ou modifié.";
const TICKETS: &str =
    "Recherche facultative par numéro, titre ou lieu, puis ;décalage (50 lignes par page).";
const LINK: &str = "Saisissez identifiant de l’intervention;révision;numéro du ticket.";
pub(crate) fn key(site: &Site, id: u64) -> Result<String> {
    let url = site.ticket(id);
    let path = url.split_once('?').ok_or(EDIT)?.0;
    Ok(crate::document::hash(format!("{path}\n{id}")))
}
impl Run {
    pub fn calendar_catalog(&self, site: &Site, input: &str) -> Result<String> {
        if self.step() != Step::Done {
            return Err(STALE);
        }
        let (search, offset) = input.split_once(';').unwrap_or((input, "0"));
        let offset = offset
            .trim()
            .parse::<usize>()
            .ok()
            .filter(|n| *n <= 100_000)
            .ok_or(TICKETS)?;
        if search.chars().count() > 300 {
            return Err(TICKETS);
        }
        let term = search.trim().to_lowercase();
        let places = self.locations().ok();
        let mut count = 0;
        let mut lines = Vec::new();
        for (i, t) in self.entries().iter().enumerate() {
            let place = places
                .and_then(|p| p.get(i))
                .map(String::as_str)
                .unwrap_or_default();
            if !term.is_empty()
                && !format!("{} {} {place}", t.id, t.title)
                    .to_lowercase()
                    .contains(&term)
            {
                continue;
            }
            if count >= offset && lines.len() < 50 {
                lines.push(format!(
                    "#{} • {} • {} • {} • {}",
                    t.id,
                    t.title.chars().take(240).collect::<String>(),
                    t.status.chars().take(40).collect::<String>(),
                    place.chars().take(100).collect::<String>(),
                    key(site, t.id)?
                ))
            }
            count += 1
        }
        Ok(format!(
            "{count} résultat(s) • décalage {offset} • {} affiché(s).\r\n{}",
            lines.len(),
            lines.join("\r\n")
        ))
    }
}
impl Cache {
    pub fn link_ticket(&mut self, site: &Site, run: &Run, input: &str) -> Result<String> {
        let fields = input.split(';').map(str::trim).collect::<Vec<_>>();
        let [item_id, revision, number] = fields.as_slice() else {
            return Err(LINK);
        };
        let id = number
            .parse::<u64>()
            .ok()
            .filter(|id| *id != 0)
            .ok_or(LINK)?;
        if run.step() != Step::Done || self.conflicts.contains_key(*item_id) {
            return Err(STALE);
        }
        let t = run.entries().iter().find(|t| t.id == id).ok_or(STALE)?;
        if t.title.encode_utf16().count() > 500 || t.title.chars().any(char::is_control) {
            return Err(EDIT);
        }
        let mut item = self.items.get(*item_id).ok_or(EDIT)?.clone();
        if revision.parse() != Ok(item.central_revision) {
            return Err(STALE);
        }
        let mut data = payload(&item)?;
        if !data["recurrence"].is_null() {
            return Err("Choisissez une intervention sans récurrence.");
        }
        let tickets = data["tickets"].as_array_mut().ok_or(EDIT)?;
        let key = key(site, id)?;
        if tickets.len() >= 100 || tickets.iter().any(|r| r["key"] == key) {
            return Err("Ticket déjà lié ou limite atteinte.");
        }
        let installation = site.home().trim_end_matches('/');
        tickets.push(json!({"key":key,"id":id.to_string(),"installation":installation,"title":t.title,"url":site.ticket(id)}));
        data.as_object_mut().ok_or(EDIT)?.remove("mergeBase");
        item.payload = Some(serde_json::value::to_raw_value(&data).map_err(|_| EDIT)?);
        let preview = format!(
            "Préparer un lien public pour l’équipe ?\n{installation}\n{} • {item_id}\nTicket #{id} • {}\nLe titre et l’adresse du ticket seront partagés après publication.",
            item.title, t.title
        );
        self.stage(item.appointment_change()?)?;
        Ok(preview)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn catalog_and_links_use_631_installation_keys_and_only_public_metadata() {
        let fixture: V =
            serde_json::from_str(include_str!("../../../../parity/agenda.json")).unwrap();
        let mut run = Run::default();
        run.titles_only();
        let mut c = Cache::default();
        c.meeting(16, "Visite\n2026-10-26T08:00;2026-10-26T09:00;UTC;Alice")
            .unwrap();
        let (id, mut p) = c.pending.pop_first().unwrap();
        p.item.central_revision = 2;
        c.items.insert(id.clone(), p.item);
        let form = format!("{id};2;42");
        for pass in 0..2 {
            run.page(
                &["ID".into(), "Titre".into(), "Lieu".into()],
                &[vec!["42".into(), "Essai".into(), "Paris".into()]],
                Some(1),
                false,
            )
            .unwrap();
            if pass == 0 {
                assert!(
                    c.link_ticket(&Site::parse("https://one.example").unwrap(), &run, &form)
                        .is_err()
                )
            }
        }
        assert_eq!(fixture["keys"].as_array().unwrap().len(), 3);
        for case in fixture["keys"].as_array().unwrap() {
            let site = Site::parse(case["site"].as_str().unwrap()).unwrap();
            let key = case["key"].as_str().unwrap();
            assert!(
                run.calendar_catalog(&site, "paris;0")
                    .unwrap()
                    .contains(key)
            );
            assert!(!run.calendar_catalog(&site, "42;1").unwrap().contains(key));
            assert!(c.link_ticket(&site, &run, &format!("{id};1;42")).is_err());
            assert!(c.link_ticket(&site, &run, &format!("{id};2;43")).is_err());
            c.link_ticket(&site, &run, &form).unwrap();
            assert!(c.link_ticket(&site, &run, &form).is_err());
            let item = &c.pending.pop_first().unwrap().1.item;
            let data = payload(item).unwrap();
            let r = &data["tickets"][0];
            assert_eq!(r["key"], case["key"]);
            assert_eq!(r["installation"], case["installation"]);
            assert_eq!(r.as_object().unwrap().len(), 5);
        }
    }
}
