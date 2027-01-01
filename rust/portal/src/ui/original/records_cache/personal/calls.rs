//! AP01. Search only the in-memory rows authorized by the original GUI.
//! An ID identifies a caller, never a row index. Resolve ambiguous identities
//! before building a single ticket card, including for closed-only histories.
use chrono::{DateTime, Timelike};
use glpi_pilot::{copies::lists::mapping, history::parse_date};
use serde_json::{Value, json};
use std::cmp::Reverse;

const MAX_ACTIVE: usize = 50;
const MAX_CLOSED: usize = 3;
const MAX_CHOICES: usize = 10;
const MAX_QUERY: usize = 512;
const BAD: &str = "Requête invalide.";

#[derive(Clone, Copy, PartialEq, Eq)]
enum Col {
    Id,
    Title,
    Status,
    Requester,
    Assignee,
    PersonId,
    AssigneeId,
    Site,
    Entity,
    Asset,
    Kind,
    Closed,
    Resolved,
    Updated,
    Created,
}
struct Columns([Option<usize>; Col::Created as usize + 1]);
fn norm(s: &str) -> String {
    mapping::norm(s)
        .replace(' ', "")
        .replace('œ', "oe")
        .replace('æ', "ae")
}
// Keep the published GLPI aliases, then recognize local column captions.
// Never bind the actor's ID or the group's name as the ticket number.
fn role(h: &str) -> Option<Col> {
    let h = h.trim();
    if h == "#" {
        return Some(Col::Id);
    }
    let words = mapping::norm(h);
    let mut simple = words.as_str();
    for prefix in [
        "tickets ",
        "ticket ",
        "general ",
        "caracteristiques ",
        "characteristics ",
    ] {
        if let Some(tail) = simple.strip_prefix(prefix) {
            simple = tail
        }
    }
    let n = simple.replace(' ', "");
    Some(match n.as_str() {
        "id" | "identifiant" | "ticket" | "ticketid" | "idticket" | "idduticket" | "numero"
        | "numeroticket" | "numeroduticket" | "numticket" | "ref" | "reference" | "noticket"
        | "nticket" | "nduticket" | "noduticket" | "n" | "numerodedossier" | "ticketnumber"
        | "number" | "no" | "num" => Col::Id,
        "titre" | "title" | "sujet" | "subject" | "objet" | "summary" | "intitule"
        | "titreduticket" => Col::Title,
        "statut" | "status" | "etat" | "state" | "statutduticket" | "etatduticket" => Col::Status,
        "demandeur"
        | "demandeurs"
        | "demandeurutilisateur"
        | "demandeurdemandeur"
        | "utilisateurdemandeur"
        | "demandeurutilisateurnom"
        | "requester"
        | "demande"
        | "utilisateur"
        | "user"
        | "caller"
        | "appelant"
        | "nom"
        | "personne"
        | "beneficiaire"
        | "nomdudemandeur"
        | "nomdemandeur"
        | "demandeurnom"
        | "nomutilisateur"
        | "nomprenom"
        | "requestername"
        | "demandeurname" => Col::Requester,
        "technicien"
        | "techniciens"
        | "technician"
        | "assignee"
        | "attribue"
        | "attribuea"
        | "attribueatechnicien"
        | "assigne"
        | "assignea"
        | "agent"
        | "responsable"
        | "assignedto" => Col::Assignee,
        "idutilisateur"
        | "utilisateurid"
        | "iddelutilisateur"
        | "userid"
        | "usersid"
        | "personid"
        | "idpersonne"
        | "identifiantutilisateur"
        | "identifiantdemandeur"
        | "identifiantdudemandeur"
        | "iddemandeur"
        | "iddudemandeur"
        | "demandeurid"
        | "demandeuridentifiant"
        | "demandeurdemandeurid"
        | "demandeurutilisateurid"
        | "demandeuridutilisateur"
        | "demandeurutilisateuridentifiant"
        | "demandeurmatricule"
        | "matricule"
        | "requesterid"
        | "requesteruserid"
        | "iddemandeurutilisateur"
        | "idappelant"
        | "login"
        | "identifiantdelutilisateur"
        | "identifiantutilisateurdemandeur"
        | "nomdeconnexion"
        | "logindemandeur"
        | "demandeurlogin" => Col::PersonId,
        "technicienid"
        | "idtechnicien"
        | "identifianttechnicien"
        | "attribueatechnicienid"
        | "technicianid"
        | "assigneeid" => Col::AssigneeId,
        "site" | "nomdusite" | "location" | "lieu" | "localisation" | "emplacement" | "lieunom"
        | "sitename" | "ville" => Col::Site,
        "type" | "typeticket" | "typeduticket" | "tickettype" => Col::Kind,
        "entite" | "entites" | "entity" | "departement" | "department" => Col::Entity,
        "actif"
        | "asset"
        | "actifs"
        | "materiel"
        | "materiels"
        | "equipement"
        | "equipements"
        | "equipment"
        | "poste"
        | "postes"
        | "computer"
        | "ordinateur"
        | "nomordinateur"
        | "ordinateurnom"
        | "nomposte"
        | "nomduposte"
        | "hostname"
        | "postetravail"
        | "postedetravail"
        | "elementassocie"
        | "elementsassocies"
        | "materielassocie"
        | "materielsassocies"
        | "equipementassocie"
        | "equipementsassocies"
        | "elementslies"
        | "associateditems"
        | "item"
        | "assetname"
        | "numeroinventaire"
        | "numerodinventaire" => Col::Asset,
        "clos"
        | "cloture"
        | "datecloture"
        | "datedefin"
        | "datedecloture"
        | "datefermeture"
        | "datedefermeture"
        | "datedeclotureduticket"
        | "fermeture"
        | "closed"
        | "closedate"
        | "closedat" => Col::Closed,
        "resolution" | "dateresolution" | "datederesolution" | "solutiondate" | "resolved"
        | "solved" => Col::Resolved,
        "dernieremodification"
        | "miseajour"
        | "datedemiseajour"
        | "updated"
        | "modified"
        | "lastmodified" => Col::Updated,
        "date" | "datecreation" | "created" | "creation" | "dateouverture" | "datedouverture"
        | "opened" | "datedebut" => Col::Created,
        _ => return None,
    })
}
impl Columns {
    fn new(headers: &[String]) -> Self {
        let mut cols = Self([None; Col::Created as usize + 1]);
        for binding in mapping::resolve(headers, &mapping::Overrides::new()) {
            let field = match binding.key {
                "id" => Col::Id,
                "title" => Col::Title,
                "status" => Col::Status,
                "requester" => Col::Requester,
                "assignee" => Col::Assignee,
                "location" => Col::Site,
                "entity" => Col::Entity,
                "closed" => Col::Closed,
                "resolved" => Col::Resolved,
                "updated" => Col::Updated,
                "created" => Col::Created,
                _ => continue,
            };
            cols.0[field as usize] = binding.index;
        }
        for (i, h) in headers.iter().enumerate() {
            if let Some(field) = role(h) {
                cols.0[field as usize].get_or_insert(i);
            }
        }
        cols
    }
}
#[derive(Clone, Copy)]
struct Row<'a> {
    cols: &'a Columns,
    raw: &'a [String],
}
impl<'a> Row<'a> {
    fn get(self, col: Col) -> &'a str {
        self.cols.0[col as usize]
            .and_then(|i| self.raw.get(i))
            .map_or("", |s| s.trim())
    }
    fn site(self) -> &'a str {
        let site = self.get(Col::Site);
        if site.is_empty() {
            self.get(Col::Entity)
        } else {
            site
        }
    }
    fn caller(self) -> Actor<'a> {
        Actor {
            name: self.get(Col::Requester),
            id: self.get(Col::PersonId),
        }
    }
    fn tech(self) -> Actor<'a> {
        Actor {
            name: self.get(Col::Assignee),
            id: self.get(Col::AssigneeId),
        }
    }
    fn primary(self) -> Actor<'a> {
        let caller = self.caller();
        if caller.name.is_empty() && caller.id.is_empty() {
            self.tech()
        } else {
            caller
        }
    }
    fn stamp(self) -> Option<(i64, u32)> {
        // A missing closure must not look recent just because of a later
        // metadata edit. Use generic dates only when no end-date field exists.
        let has_end = [Col::Closed, Col::Resolved]
            .into_iter()
            .any(|c| self.cols.0[c as usize].is_some());
        let fields = if has_end {
            [Col::Closed, Col::Resolved]
        } else {
            [Col::Updated, Col::Created]
        };
        let raw = fields
            .into_iter()
            .map(|c| self.get(c))
            .find(|v| !v.is_empty())?;
        if let Ok(iso) = DateTime::parse_from_rfc3339(raw) {
            return Some((iso.timestamp(), iso.timestamp_subsec_nanos()));
        }
        let local = parse_date(raw)?;
        // The Windows calendar conversion round-trips a wall minute.
        // Preserve the sub-minute part for GLPI closures and keep gaps unknown.
        let minute = local.with_second(0)?.with_nanosecond(0)?;
        let utc = crate::schedule::fixed(minute).ok()??;
        Some((
            utc.checked_add(i64::from(local.second()))?,
            local.nanosecond(),
        ))
    }
    fn closed(self) -> bool {
        let status = self.get(Col::Status);
        matches!(crate::signals::status(status), 5 | 6)
            || matches!(
                norm(status).as_str(),
                "termine"
                    | "terminee"
                    | "done"
                    | "ferme"
                    | "fermee"
                    | "cloturee"
                    | "resolue"
                    | "close"
                    | "clos"
                    | "resolu"
                    | "cloture"
            )
    }
    fn view(self, index: usize, person: &str) -> Value {
        json!({"id":self.get(Col::Id),"title":self.get(Col::Title),"status":self.get(Col::Status),
        "site":self.site(),"person":person,"asset":self.get(Col::Asset),"rowIndex":index})
    }
}
#[derive(Clone, Copy)]
struct Actor<'a> {
    name: &'a str,
    id: &'a str,
}
#[derive(Clone, Copy, PartialEq, Eq)]
enum Who<'a> {
    Id(&'a str),
    Name(&'a str, &'a str),
    Unknown,
}
impl<'a> Actor<'a> {
    fn who(self, site: &'a str) -> Who<'a> {
        if !self.id.is_empty() {
            Who::Id(self.id)
        } else if !self.name.is_empty() {
            Who::Name(self.name, site)
        } else {
            Who::Unknown
        }
    }
}
#[derive(Clone, Copy, PartialEq, Eq)]
enum Within<'a> {
    Person,
    Site(&'a str),
    Asset(&'a str),
}
#[derive(Clone, Copy)]
struct Hit<'a> {
    who: Who<'a>,
    person: &'a str,
    within: Within<'a>,
}
impl<'a> Hit<'a> {
    fn new(actor: Actor<'a>, site: &'a str, within: Within<'a>) -> Self {
        Self {
            who: actor.who(site),
            person: actor.name,
            within,
        }
    }
    fn same(self, other: Self) -> bool {
        self.who == other.who && self.within == other.within
    }
    fn choice(self) -> String {
        // Escape the separator before assembling a human-readable exact
        // selector. Re-entering it never falls through to a fuzzy search.
        let part = |s: &str| {
            s.replace('\\', "\\\\")
                .replace('·', "\\·")
                .replace('\r', "\\r")
                .replace('\n', "\\n")
                .replace('\t', "\\t")
        };
        let mut s = match self.who {
            Who::Id(id) => format!("ID {} · {}", part(id), part(self.person)),
            Who::Name(name, site) => format!("Nom {} · Site {}", part(name), part(site)),
            Who::Unknown => "Sans nom".into(),
        };
        match self.within {
            Within::Person => {}
            Within::Site(v) => s.push_str(&format!(" · Lieu {}", part(v))),
            Within::Asset(v) => s.push_str(&format!(" · Poste {}", part(v))),
        }
        let s = s.trim_end();
        if s.encode_utf16().count() <= MAX_QUERY && !s.chars().any(char::is_control) {
            return s.to_owned();
        }
        // Even exceptionally long labels stay selectable without reducing
        // the search to a name prefix that could now match another account.
        let prefix = s
            .chars()
            .take(180)
            .map(|c| if c.is_control() { ' ' } else { c })
            .collect::<String>();
        format!("{prefix} · [{}]", crate::hash(s))
    }
    fn selected(self, row: Row<'a>) -> Option<&'a str> {
        let site = row.site();
        match self.within {
            Within::Person => [row.caller(), row.tech()]
                .into_iter()
                .find(|p| p.who(site) == self.who)
                .map(|p| p.name),
            Within::Site(place) if site == place && row.primary().who(site) == self.who => {
                Some(row.primary().name)
            }
            Within::Asset(asset)
                if row.get(Col::Asset) == asset && row.primary().who(site) == self.who =>
            {
                Some(row.primary().name)
            }
            _ => None,
        }
    }
}

struct Search<'a> {
    raw: &'a str,
    needle: String,
    exact_choice: bool,
    best: u8,
    found: Vec<Hit<'a>>,
    truncated: bool,
}
impl<'a> Search<'a> {
    fn new(raw: &'a str) -> Result<Self, &'static str> {
        if raw.chars().any(char::is_control) {
            return Err(BAD);
        }
        let raw = raw.trim();
        if raw.is_empty() {
            return Err("Requête vide.");
        }
        if raw.encode_utf16().count() > MAX_QUERY {
            return Err(BAD);
        }
        let needle = norm(raw);
        if needle.is_empty() {
            return Err(BAD);
        }
        let exact_choice =
            (raw.starts_with("ID ") || raw.starts_with("Nom ") || raw.starts_with("Sans nom "))
                && raw.contains(" ·");
        Ok(Self {
            raw,
            needle,
            exact_choice,
            best: 0,
            found: vec![],
            truncated: false,
        })
    }
    fn consider(&mut self, hit: Hit<'a>, rank: u8) {
        if rank == 0 || rank < self.best {
            return;
        }
        if rank > self.best {
            self.best = rank;
            self.truncated = false;
            self.found.clear();
        }
        if self.found.iter().any(|v| hit.same(*v)) {
            return;
        }
        if self.found.len() == MAX_CHOICES {
            self.truncated = true
        } else {
            self.found.push(hit)
        }
    }
    fn text(&self, value: &str, exact: u8, partial: u8) -> u8 {
        if value.is_empty() || self.best > exact {
            return 0;
        }
        let n = norm(value);
        if n == self.needle {
            exact
        } else if n.contains(&self.needle) {
            partial
        } else {
            0
        }
    }
    fn visit(&mut self, row: Row<'a>) {
        let site = row.site();
        for actor in [row.caller(), row.tech()] {
            if actor.id.is_empty() && actor.name.is_empty() {
                continue;
            }
            let hit = Hit::new(actor, site, Within::Person);
            let rank = if self.exact_choice {
                u8::from(hit.choice() == self.raw)
            } else if actor.id == self.raw {
                9
            } else if actor.id.eq_ignore_ascii_case(self.raw) {
                8
            } else {
                self.text(actor.name, 7, 3)
            };
            self.consider(hit, rank);
        }
        let asset = row.get(Col::Asset);
        for (value, within, exact, partial) in [
            (asset, Within::Asset(asset), 6, 2),
            (site, Within::Site(site), 5, 1),
        ] {
            if value.is_empty() {
                continue;
            }
            let hit = Hit::new(row.primary(), site, within);
            let rank = if self.exact_choice {
                u8::from(hit.choice() == self.raw)
            } else {
                self.text(value, exact, partial)
            };
            self.consider(hit, rank);
        }
    }
}
mod incidents;
pub(super) fn lookup(
    headers: &[String],
    rows: &[Vec<String>],
    q: &str,
) -> Result<Value, &'static str> {
    let cols = Columns::new(headers);
    let mut search = Search::new(q)?;
    for raw in rows {
        search.visit(Row { cols: &cols, raw });
    }
    let ambiguous = search.found.len() > 1;
    let mut choices = Vec::new();
    let mut matches = Vec::new();
    let mut closed = Vec::new();
    let mut truncated = search.truncated;
    let mut unknown_dates = false;
    let mut incidents = None;
    if ambiguous {
        choices.extend(search.found.into_iter().map(Hit::choice));
        choices.sort_unstable();
    } else if let Some(&target) = search.found.first() {
        incidents = incidents::at_site(&cols, headers, rows, target);
        let mut latest = Vec::with_capacity(MAX_CLOSED + 1);
        for (index, raw) in rows.iter().enumerate() {
            let row = Row { cols: &cols, raw };
            let Some(name) = target.selected(row) else {
                continue;
            };
            if row.closed() {
                let date = row.stamp();
                unknown_dates |= date.is_none();
                latest.push((Reverse(date), index, name));
                latest.sort_unstable();
                latest.truncate(MAX_CLOSED);
            } else if matches.len() < MAX_ACTIVE {
                matches.push(row.view(index, name))
            } else {
                truncated = true
            }
        }
        for (_, index, name) in latest {
            closed.push(
                Row {
                    cols: &cols,
                    raw: &rows[index],
                }
                .view(index, name),
            );
        }
    }
    let mut page = json!({"matches":matches,"closed":closed,"ambiguous":ambiguous,"choices":choices,
        "truncated":truncated,"unknownDates":unknown_dates});
    if let Some(local) = incidents {
        page["incidents"] = local;
    }
    Ok(page)
}

#[cfg(test)]
mod tests {
    use super::*;
    fn strings(row: &[&str]) -> Vec<String> {
        row.iter().map(|s| (*s).to_string()).collect()
    }
    fn call<const N: usize>(headers: [&str; N], rows: &[[&str; N]], q: &str) -> Value {
        let rows = rows.iter().map(|r| strings(r)).collect::<Vec<_>>();
        lookup(&strings(&headers), &rows, q).unwrap()
    }
    fn ids<'a>(v: &'a Value, k: &str) -> Vec<&'a str> {
        v[k].as_array()
            .unwrap()
            .iter()
            .map(|r| r["id"].as_str().unwrap())
            .collect()
    }
    #[test]
    fn atelier_ap01_disambiguate_before_revealing_incidents_and_never_copy_other_identities() {
        let headers = [
            "ID",
            "Demandeur",
            "Site",
            "Statut",
            "Type",
            "Titre",
            "Poste",
            "Entité",
        ];
        let rows = [
            [
                "1", "Test", "Est", "Nouveau", "Incident", "Appel", "A1", "E1",
            ],
            [
                "2",
                "Test",
                "Ouest",
                "Nouveau",
                "Incident",
                "Autre site",
                "A2",
                "E1",
            ],
            [
                "3",
                "Tiers",
                "Est",
                "Attribué",
                "Incident",
                "Texte privé",
                "Poste tiers",
                "E1",
            ],
            [
                "4", "Tiers", "Est", "Résolu", "Incident", "Fermé", "B", "E1",
            ],
            [
                "5", "Tiers", "Est", "Nouveau", "Demande", "Commande", "B", "E1",
            ],
            [
                "6",
                "Tiers",
                "Est",
                "Nouveau",
                "Incident",
                "Entité différente",
                "B",
                "E2",
            ],
            [
                "7",
                "Tiers",
                "Est",
                "Inconnu",
                "Incident",
                "Statut inconnu",
                "B",
                "E1",
            ],
            [
                "8", "Tiers", "Est", "Nouveau", "Incident", "Doublon", "B", "E1",
            ],
            [
                "8", "Tiers", "Sud", "Nouveau", "Demande", "Doublon", "B", "E2",
            ],
            [
                "999x",
                "Tiers",
                "Est",
                "Nouveau",
                "Incident",
                "Numéro incertain",
                "B",
                "E1",
            ],
        ];
        let choices = call(headers, &rows, "Test");
        assert_eq!(choices["ambiguous"], true);
        assert!(choices.get("incidents").is_none());
        let chosen = choices["choices"]
            .as_array()
            .unwrap()
            .iter()
            .filter_map(Value::as_str)
            .find(|s| s.ends_with("Site Est"))
            .unwrap();
        let reply = call(headers, &rows, chosen);
        assert_eq!(ids(&reply, "matches"), ["1"]);
        assert_eq!(
            reply["incidents"],
            json!({"site":"Est","truncated":true,"items":[{"id":"3","rowIndex":2,"status":"Attribué"}]})
        );
        assert_eq!(call(headers, &rows, "A1")["incidents"], reply["incidents"]);
        assert!(!reply.to_string().contains("Tiers"));
        let mut duplicate = headers;
        duplicate[5] = "Type";
        assert!(call(duplicate, &rows, "A1").get("incidents").is_none());
    }
    #[test]
    fn atelier_ap01_no_location_inferred_from_organization_or_conflicting_person_history() {
        let headers = ["ID", "Demandeur", "ID demandeur", "Site", "Statut", "Type"];
        let rows = [
            ["1", "Appel", "44", "Est", "Nouveau", "Incident"],
            ["2", "Appel", "44", "Ouest", "En attente", "Incident"],
        ];
        assert!(call(headers, &rows, "44").get("incidents").is_none());
        let mut no_site = headers;
        no_site[3] = "Entité";
        assert!(call(no_site, &rows, "44").get("incidents").is_none());
        let mut category = headers;
        category[5] = "Catégorie";
        assert!(call(category, &rows, "44").get("incidents").is_none());
    }
    #[test]
    fn accents_et_francais() {
        let v = call(
            [
                "Tickets - ID",
                "Titre",
                "État du ticket",
                "Demandeur - Utilisateur",
                "Entité",
                "Lieu",
                "Éléments associés",
            ],
            &[[
                "1",
                "Panne",
                "En cours",
                "Élodie Brün",
                "Région",
                "Lyon",
                "PC-01",
            ]],
            "elodie brun",
        );
        assert_eq!(
            v,
            json!({"matches":[{"id":"1","title":"Panne","status":"En cours","person":"Élodie Brün","site":"Lyon","asset":"PC-01","rowIndex":0}],
            "closed":[],"ambiguous":false,"choices":[],"truncated":false,"unknownDates":false})
        );
    }
    #[test]
    fn dates_fr_clos_et_ordre_reel() {
        let v = call(
            [
                "ID",
                "Demandeur",
                "Statut",
                "Date de clôture",
                "Date d'ouverture",
            ],
            &[
                ["1", "Zoé", "Clos", "01/01/2027 08:15", "31/12/2026"],
                ["2", "Zoé", "Résolu", "31/12/2026 23:59", "04/03/2027"],
                ["3", "Zoé", "Clôturé", "01/01/2027 08:46:50", "04/03/2026"],
                ["4", "Zoé", "6", "01/01/2027 08:16", "28/12/2026"],
                ["5", "Zoé", "En attente", "", ""],
                ["6", "Autre", "Clos", "01/01/2099", ""],
                ["7", "Autre", "Clos", "", ""],
            ],
            "zoe",
        );
        assert_eq!(ids(&v, "closed"), ["3", "4", "1"]);
        assert_eq!(ids(&v, "matches"), ["5"]);
        assert_eq!(v["closed"][0]["rowIndex"], 2);
        assert_eq!(v["unknownDates"], false);
        assert_eq!(v["truncated"], false);
    }
    #[test]
    fn missing_dates_are_last_stable_and_scoped() {
        let v = call(
            [
                "ID",
                "Demandeur",
                "Statut",
                "Date de résolution",
                "Date de création",
            ],
            &[
                ["1", "Anne", "Clos", "", "07/12/2026"],
                ["2", "Anne", "Résolu", "31/02/2026", "12/12/2026"],
                ["3", "Anne", "5", "01/01/2026", ""],
                ["4", "Anne", "résolu", "2026-01-01", ""],
                ["5", "Autre", "clos", "2029-01-01", ""],
            ],
            "Anne",
        );
        assert_eq!(ids(&v, "closed"), ["3", "4", "1"]);
        assert_eq!(v["unknownDates"], true);
        let rows = [["1", "Anne", "Clos"], ["2", "Autre", "Ouvert"]];
        let v = call(["ID", "Demandeur", "Statut"], &rows, "Anne");
        assert_eq!(ids(&v, "closed"), ["1"]);
        assert_eq!(v["unknownDates"], true);
        let empty = call(["ID", "Demandeur", "Statut"], &rows, "Zed");
        assert_eq!(
            empty,
            json!({"matches":[],"closed":[],"ambiguous":false,"choices":[],"truncated":false,"unknownDates":false})
        );
    }
    #[test]
    fn anglaises_avec_fuseau_et_dates_iso() {
        let v = call(
            [
                "Ticket",
                "Title",
                "Status",
                "Requester",
                "Location",
                "Asset",
                "Closed at",
            ],
            &[
                ["5", "VPN", "New", "Alice", "Paris", "LAP-1", ""],
                [
                    "6",
                    "Imprimante",
                    "Closed",
                    "Alice",
                    "Paris",
                    "LAP-1",
                    "2026-11-02T15:00:00+02:00",
                ],
                [
                    "7",
                    "Écran",
                    "Solved",
                    "Alice",
                    "Paris",
                    "LAP-1",
                    "2026-11-02T13:00:00.101Z",
                ],
                [
                    "8",
                    "Bureau",
                    "Resolved",
                    "Alice",
                    "Paris",
                    "LAP-1",
                    "2026-11-02T13:00:00.100Z",
                ],
            ],
            "alice",
        );
        assert_eq!(ids(&v, "matches"), ["5"]);
        assert_eq!(ids(&v, "closed"), ["7", "8", "6"]);
        assert_eq!(v["unknownDates"], false);
    }
    #[test]
    fn homonymes_meme_site_distinction_par_identifiant_sur_tout_le_releve() {
        let headers = [
            "N° du ticket",
            "Demandeur - Demandeur",
            "Demandeur - Utilisateur - ID",
            "Site",
            "Statut",
            "Date",
        ];
        let rows = [
            ["1", "Jean Dupont", "U1", "Nord", "Clos", ""],
            ["2", "Jean Dupont", "U2", "Nord", "Ouvert", ""],
            ["3", "Jean Dupont", "U2", "Nord", "Résolu", "20/09/2026"],
            ["4", "Jean Dupont", "U1", "Nord", "Clos", "01/12/2026"],
        ];
        let v = call(headers, &rows, "Jean Dupont");
        assert_eq!(v["ambiguous"], true);
        assert_eq!(v["matches"], json!([]));
        assert_eq!(v["closed"], json!([]));
        assert_eq!(v["unknownDates"], false);
        assert_eq!(
            v["choices"],
            json!(["ID U1 · Jean Dupont", "ID U2 · Jean Dupont"])
        );
        let one = call(headers, &rows, v["choices"][0].as_str().unwrap());
        assert_eq!(ids(&one, "closed"), ["4", "1"]);
        assert_eq!(one["matches"], json!([]));
        let two = call(headers, &rows, v["choices"][1].as_str().unwrap());
        assert_eq!(ids(&two, "matches"), ["2"]);
        assert_eq!(ids(&two, "closed"), ["3"]);
        assert_eq!(two["unknownDates"], false);
        assert_eq!(two, call(headers, &rows, "U2"));
        let stale = call(headers, &rows, "ID U3 · Jean Dupont");
        assert_eq!(stale["matches"], json!([]));
        assert_eq!(stale["closed"], json!([]));
    }
    #[test]
    fn identifiant_exact_ne_recupere_pas_un_autre_site_un_poste_ou_un_nom() {
        let v = call(
            [
                "ID",
                "IDUtilisateur",
                "Demandeur",
                "Poste",
                "Site",
                "Statut",
            ],
            &[
                ["1", "U-2", "Jean Dupont", "U2", "Sud", "Clos"],
                ["2", "U2", "Jean Dupont", "PC-9", "Nord", "Ouvert"],
                ["3", "U3", "U2", "X", "U2", "Nouveau"],
                ["4", "", "Jean Dupont", "U2", "Sud", "Clos"],
            ],
            "U2",
        );
        assert_eq!(v["ambiguous"], false);
        assert_eq!(ids(&v, "matches"), ["2"]);
        assert_eq!(v["closed"], json!([]));
    }
    #[test]
    fn nom_sans_identifiant_et_choix_par_site_et_poste() {
        let headers = ["ID", "Demandeur", "Site", "Matériel associé", "Statut"];
        let rows = [
            ["1", "Jean Dupont", "Nord", "LAP1", "Ouvert"],
            ["2", "Jean Dupont", "Sud", "LAP2", "Clos"],
            ["3", "Jeanne Dupont", "Sud", "LAP2", "Nouveau"],
        ];
        let v = call(headers, &rows, "Jean Dupont");
        assert_eq!(v["ambiguous"], true);
        assert_eq!(v["choices"].as_array().unwrap().len(), 2);
        let nord = call(headers, &rows, v["choices"][0].as_str().unwrap());
        assert_eq!(ids(&nord, "matches"), ["1"]);
        assert_eq!(nord["closed"], json!([]));
        let sud = call(headers, &rows, "Sud");
        assert_eq!(sud["ambiguous"], true);
        for item in sud["choices"].as_array().unwrap() {
            let picked = call(headers, &rows, item.as_str().unwrap());
            assert_eq!(picked["ambiguous"], false);
            assert_eq!(
                ids(&picked, "matches").len() + ids(&picked, "closed").len(),
                1
            );
            assert!(!ids(&picked, "matches").contains(&"1"));
        }
        let v = call(headers, &rows, "lap1");
        assert_eq!(ids(&v, "matches"), ["1"]);
        assert_eq!(v["ambiguous"], false);
        assert_eq!(
            call(headers, &rows, "Dupont")["choices"]
                .as_array()
                .unwrap()
                .len(),
            3
        );
    }
    #[test]
    fn aide_technicien_et_colonnes_manquantes_ou_dupliquees() {
        let v = call(
            [
                "ID",
                "ID",
                "Demandeur",
                "Attribué à - Technicien",
                "Attribué à - Groupe de techniciens",
            ],
            &[["7", "99", "Bob", "Fanny", "Malo"]],
            "fanny",
        );
        assert_eq!(v["matches"][0]["id"], "7");
        assert_eq!(v["matches"][0]["person"], "Fanny");
        let v = call(["Demandeur"], &[["Bob"]], "bob");
        assert_eq!(v["matches"][0]["id"], "");
        assert_eq!(v["matches"][0]["status"], "");
        let v = call(["ID", "Poste", "Site"], &[["1", "PC-42", "Lyon"]], "pc-42");
        assert_eq!(ids(&v, "matches"), ["1"]);
        let headers = strings(&["ID", "Demandeur", "Statut", "Date"]);
        let rows = vec![vec![], strings(&["42", "Bob", "Clos"])];
        let v = lookup(&headers, &rows, "Bob").unwrap();
        assert_eq!(v["unknownDates"], true);
        assert_eq!(v["closed"][0]["rowIndex"], 1);
    }
    #[test]
    fn caps_do_not_mask_late_homonyms_or_late_closures() {
        let headers = strings(&[
            "ID",
            "Demandeur",
            "Identifiant du demandeur",
            "Statut",
            "Date",
        ]);
        let mut rows = (1..=51)
            .map(|i| strings(&[&i.to_string(), "Eve", "U0", "Nouveau", ""]))
            .collect::<Vec<_>>();
        rows.push(strings(&["52", "Eve", "U0", "Clos", "01/02/2026"]));
        let v = lookup(&headers, &rows, "Eve").unwrap();
        assert_eq!(ids(&v, "matches").len(), 50);
        assert_eq!(ids(&v, "closed"), ["52"]);
        assert_eq!(v["truncated"], true);
        for i in 1..=11 {
            rows.push(strings(&["0", "Eve", &format!("U{i}"), "Clos", ""]));
        }
        let a = lookup(&headers, &rows, "Eve").unwrap();
        assert_eq!(a["ambiguous"], true);
        assert_eq!(a["truncated"], true);
        assert_eq!(a["choices"].as_array().unwrap().len(), 10);
        assert_eq!(a["matches"], json!([]));
        assert_eq!(a["closed"], json!([]));
        assert_eq!(lookup(&headers, &rows, "U0").unwrap(), v);
    }
    #[test]
    fn invalid_queries_and_very_long_names_do_not_leak_a_different_person() {
        let headers = strings(&["ID", "Demandeur", "ID utilisateur"]);
        let rows = vec![
            strings(&["1", &"Eve".repeat(300), "1"]),
            strings(&["2", "Eve Martin", "2"]),
        ];
        for bad in ["", "  ", "...", "x\ty", "x\n"] {
            assert!(lookup(&headers, &rows, bad).is_err());
        }
        let v = lookup(&headers, &rows, "eve").unwrap();
        assert_eq!(v["choices"].as_array().unwrap().len(), 2);
        for q in v["choices"].as_array().unwrap() {
            let picked = lookup(&headers, &rows, q.as_str().unwrap()).unwrap();
            assert_eq!(ids(&picked, "matches").len(), 1);
            assert_eq!(picked["ambiguous"], false);
        }
    }
}
