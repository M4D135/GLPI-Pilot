//! Personal filter from the active calendar and the observed assignment column.
//! A filter narrows a list, never changes authorization or GLPI assignments.
use super::*;
mod choices;
use crate::workspace::{Roster, Store};
use glpi_pilot::context::technician_display;
use std::collections::BTreeSet;

const NO_PERSON: &str = "Sélectionner une identité pour filtrer les tickets attribués.";
const REMOVED: &str =
    "Cette identité n’est plus disponible. Actualisez la liste avant de la choisir.";
const ONE: &str =
    "Saisissez le nom ou l’identifiant d’une seule personne, tel qu’il apparaît dans les données.";
const MISSING: &str = "La colonne du technicien attribué est absente ou non reconnue. Ajoutez-la au relevé ou choisissez sa correspondance dans Réglages → Dashboard.";
const GONE: &str =
    "La ressource choisie n’existe plus. Ajoutez-la au calendrier avant de l’utiliser.";
const UNKNOWN_GROUP: &str =
    "Un groupe sélectionné n’est plus dans le relevé. Actualisez le choix du périmètre.";
const UNKNOWN_TEAM: &str =
    "Une équipe sélectionnée n’est plus dans les paramètres. Actualisez le choix du périmètre.";
const SCOPE: &str = "Une sélection de la carte est invalide. Rechargez les choix.";
const FOCUS: &str = "Chaque sélection doit désigner une équipe ou un groupe du catalogue.";
const CHANGED: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const TOO_MANY: &str =
    "Les équipes et groupes sélectionnés couvrent trop de groupes. Réduisez la sélection.";

fn key(label: &str) -> String {
    technician_display(label).to_uppercase()
}
fn text<'a>(a: &'a Value, k: &str, n: usize) -> Local<&'a str> {
    a.get(k)
        .map_or(Some(""), Value::as_str)
        .filter(|s| s.encode_utf16().count() <= n)
        .ok_or(SCOPE)
}
fn keys<'a>(a: &'a Value, k: &str) -> Local<BTreeSet<&'a str>> {
    let Some(v) = a.get(k) else {
        return Ok(BTreeSet::new());
    };
    let focus = k == "focusKeys";
    let items = v.as_array().filter(|v| v.len() <= 64).ok_or(if focus {
        "Choisissez au maximum 64 équipes ou groupes."
    } else {
        "La sélection technicianKeys accepte au maximum 64 éléments."
    })?;
    items
        .iter()
        .map(|s| {
            s.as_str()
                .filter(|s| !s.trim().is_empty() && s.encode_utf16().count() <= 1200)
                .ok_or(if focus { FOCUS } else { SCOPE })
        })
        .collect()
}

fn include(target: &mut BTreeSet<String>, group: &str) -> Local<()> {
    target.insert(group.into());
    if target.len() > 2048 {
        Err(TOO_MANY)
    } else {
        Ok(())
    }
}

impl LocalFileState {
    fn members(&self, i: usize, role: &str, col: Option<usize>) -> Vec<String> {
        col.and_then(|k| self.table.rows()[i].get(k))
            .map(|raw| self.mapping.names(role, raw))
            .unwrap_or_default()
    }

    /// Intersect in source order before searching, sorting or paging. Never take
    /// the current user, the team rules or a preapproved selection from the page.
    pub(super) fn scoped(
        &self,
        a: &Value,
        settings: &Value,
        revision: u64,
    ) -> Local<Option<Value>> {
        let mine = a
            .get("mine")
            .map_or(Some(false), Value::as_bool)
            .ok_or(SCOPE)?;
        let focus = keys(a, "focusKeys")?;
        let mut techs = keys(a, "technicianKeys")?;
        if !mine && focus.is_empty() && techs.is_empty() {
            return Ok(None);
        }
        if a.get("revision").is_some_and(|v| v != revision)
            || (a.get("indices").is_some()
                || a.get("transform").is_some()
                || a.get("locateRow").is_some())
                && a["revision"] != revision
        {
            return Err(grid::REVISION);
        }
        let columns = self.mapping.indices(&self.table.headers);
        let mut wanted = BTreeSet::new();
        let mut unverified = BTreeSet::new();
        let rules = &self.settings(settings)["dashboard"]["business"]["weatherRules"];
        for choice in focus {
            if let Some(name) = choice.strip_prefix("group:") {
                include(&mut wanted, name)?;
                unverified.insert(name);
            } else if let Some(id) = choice.strip_prefix("team:") {
                let rule = rules
                    .as_array()
                    .into_iter()
                    .flatten()
                    .find(|r| r["kind"] == "team" && r["id"] == id)
                    .ok_or(UNKNOWN_TEAM)?;
                for value in rule["values"].as_array().ok_or(UNKNOWN_TEAM)? {
                    include(&mut wanted, value.as_str().ok_or(UNKNOWN_TEAM)?)?
                }
                if wanted.is_empty() {
                    return Err(UNKNOWN_TEAM);
                }
            } else {
                return Err(UNKNOWN_GROUP);
            }
        }
        let current = key(if self.test_mode {
            self.simulated_roster.personal().unwrap_or("")
        } else {
            settings["dashboard"]["personalTechnician"]
                .as_str()
                .unwrap_or("")
        });
        if mine {
            if current.is_empty() {
                return Err(NO_PERSON);
            }
            techs.clear();
            techs.insert(&current);
        }
        let assignee = columns.get("assignee").copied();
        if !techs.is_empty() && assignee.is_none() {
            return Err("La colonne des techniciens n’est pas disponible dans ce relevé.");
        }
        let group = columns.get("group").copied();
        let status = columns.get("status").copied();
        let mut known = self.table.rows().is_empty();
        let groups_folded = wanted
            .iter()
            .map(|s| s.to_uppercase())
            .collect::<BTreeSet<_>>();
        let mut selected = vec![false; self.table.rows().len()];
        for (i, keep) in selected.iter_mut().enumerate() {
            if !wanted.is_empty() {
                let groups = self.members(i, "group", group);
                for name in &groups {
                    unverified.remove(name.as_str());
                }
                // The 6.4 group-status matrix is explicitly restricted to active tickets.
                let code = status.map_or(0, |col| {
                    crate::signals::status(
                        self.mapping.normalize("status", &self.table.rows()[i][col]),
                    )
                });
                known |= code != 0;
                if !(1..=4).contains(&code)
                    || !groups
                        .iter()
                        .any(|g| groups_folded.contains(&g.to_uppercase()))
                {
                    continue;
                }
            }
            *keep = techs.is_empty() || {
                let people = self.members(i, "assignee", assignee);
                if people.is_empty() {
                    techs.contains("@unassigned")
                } else {
                    people.iter().any(|p| techs.contains(key(p).as_str()))
                }
            }
        }
        if !unverified.is_empty() {
            return Err(UNKNOWN_GROUP);
        }
        if !wanted.is_empty() && (!known || status.is_none() || group.is_none()) {
            return Err("Tableau croisé du filtre indisponible : group-status");
        }
        let mut rows = grid::scope(&self.table, a, a["basketOnly"] == true)?;
        rows.retain(|i| selected[*i]);
        let mut out = a.clone();
        let obj = out.as_object_mut().ok_or(SCOPE)?;
        for k in ["mine", "technicianKeys", "focusKeys"] {
            obj.remove(k);
        }
        out["indices"] = json!(rows);
        out["revision"] = json!(revision);
        Ok(Some(out))
    }
}
#[derive(Default)]
struct Person {
    label: String,
    calendar: bool,
    count: usize,
}
type People = BTreeMap<String, Person>;

fn catalogue(
    roster: &Roster,
    file: Option<&LocalFileState>,
    current_only: bool,
) -> (People, &'static str) {
    let mut people = People::new();
    for (k, name, active) in roster.identity_rows() {
        if active {
            people.insert(
                k.into(),
                Person {
                    label: name.into(),
                    calendar: true,
                    count: 0,
                },
            );
        }
    }
    if current_only {
        return (people, "");
    }
    let Some(f) = file else {
        return (
            people,
            "Sélectionner ou ajouter une identité pour préparer les interventions, même sans relevé.",
        );
    };
    let Some(&column) = f.mapping.indices(&f.table.headers).get("assignee") else {
        return (people, MISSING);
    };
    for i in 0..f.table.rows().len() {
        for name in f.members(i, "assignee", Some(column)) {
            people
                .entry(key(&name))
                .or_insert_with(|| Person {
                    label: name,
                    ..Default::default()
                })
                .count += 1;
        }
    }
    (people, "")
}

pub(in crate::ui::original) fn run(
    roster: &mut Roster,
    file: Option<&LocalFileState>,
    op: &str,
    a: &Value,
    revision: u64,
) -> Local<Value> {
    if op != "identity.get"
        && op != "calendar.identity"
        && (op != "identity.clear" || a.get("revision").is_some())
        && a["revision"] != revision
    {
        return Err(CHANGED);
    }
    let current_only = a
        .get("currentOnly")
        .map_or(Some(false), Value::as_bool)
        .ok_or(SCOPE)?
        && op == "identity.get";
    let (people, message) = catalogue(roster, file, current_only || op == "identity.clear");
    if op == "identity.get" {
        use glpi_pilot::ticket::treatment::contains;
        let q = text(a, "search", 300)?.trim();
        let offset = a
            .get("offset")
            .map_or(Some(0), Value::as_u64)
            .filter(|n| *n <= 1_000_000)
            .ok_or(SCOPE)?;
        let limit = a
            .get("limit")
            .map_or(Some(50), Value::as_u64)
            .filter(|n| (1..=100).contains(n))
            .ok_or(SCOPE)?;
        let current = roster
            .calendar_personal()
            .ok()
            .and_then(|k| people.get(k).map(|p| json!({"key":k,"label":p.label})));
        let mut matches: Vec<_> = people
            .iter()
            .filter(|(k, p)| {
                !current_only && (q.is_empty() || contains(&p.label, q) || contains(k, q))
            })
            .collect();
        matches.sort_by(|(ka, a), (kb, b)| {
            demo::vues::by_text(&a.label, &b.label).then_with(|| ka.cmp(kb))
        });
        let total = matches.len();
        let page:Vec<_>=matches.into_iter().skip(offset as usize).take(limit as usize).map(|(k,p)|json!({
            "key":k,"label":p.label,"fromSource":p.count>0,"fromCalendar":p.calendar,"ticketCount":(p.count>0).then_some(p.count)
        })).collect();
        return Ok(
            json!({"current":current,"revision":revision,"total":total,"people":page,"hasSource":file.is_some(),"message":message,"offset":offset,"limit":limit}),
        );
    }
    let (id, label) = match op {
        "identity.clear" => (String::new(), String::new()),
        "identity.create" => {
            let input = text(a, "label", 300)?;
            if input.chars().any(char::is_control) {
                return Err("Saisissez un nom ou un identifiant sur une seule ligne.");
            }
            let name = technician_display(input);
            if name.is_empty() || crate::harvest::dispatch::labels(&name).len() != 1 {
                return Err(ONE);
            }
            let id = key(&name);
            let mut matching = people
                .iter()
                .filter(|(k, p)| key(k) == id || key(&p.label) == id);
            let known = matching.next();
            if matching.next().is_some() {
                return Err(
                    "Plusieurs identités correspondent à ce nom. Choisissez explicitement la bonne personne dans la liste.",
                );
            }
            known.map_or((id, name), |(k, p)| (k.clone(), p.label.clone()))
        }
        "identity.set" | "calendar.identity" => {
            let k = text(a, "key", 400)?;
            if op == "calendar.identity" && k.is_empty() {
                return Err("Sélectionner une identité dans les ressources du calendrier.");
            }
            let p = people.get(k).ok_or(if op == "calendar.identity" {
                GONE
            } else {
                REMOVED
            })?;
            (k.to_string(), p.label.clone())
        }
        _ => return Err(SCOPE),
    };
    let next = if roster.calendar_personal().unwrap_or("") == id {
        revision
    } else {
        let next = revision.checked_add(1).ok_or(CHANGED)?;
        roster.select_identity((!id.is_empty()).then_some((&id, &label)))?;
        next
    };
    if op == "calendar.identity" {
        Ok(json!({"personalTechnician":id,"label":label}))
    } else {
        Ok(json!({"key":id,"label":label,"revision":next}))
    }
}

pub(in crate::ui::original) fn identity_events(changed: bool) -> &'static [&'static str] {
    const EVENTS: [&str; 4] = [
        "session.changed",
        "settings.changed",
        "workplace.changed",
        "calendar.changed",
    ];
    if changed { &EVENTS } else { &EVENTS[1..] }
}
pub(in crate::ui::original) fn active_store(
    settings: &Value,
    check: bool,
    role: Role,
) -> Local<Store> {
    let home = if settings["portalUrl"] == "" {
        "original:private-local".to_owned()
    } else {
        let root = archives::site(settings)?;
        Site::parse(&root).ok_or(SCOPE)?.home().to_owned()
    };
    Store::open(&work::local(check)?, &home, role)
}
pub(in crate::ui::original) fn hydrate(settings: &mut Value, check: bool, role: Role) -> Local<()> {
    if role == Role::User {
        return Ok(());
    }
    let roster = active_store(settings, check, role)?.identity_roster(role)?;
    settings["dashboard"]["personalTechnician"] = json!(roster.calendar_personal().unwrap_or(""));
    Ok(())
}
impl Host {
    pub(in crate::ui::original) fn active_identity(
        &mut self,
        web: &Original,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let profile = self.profile;
        let role = profile.active();
        let valid = || {
            if role == Role::User
                || epoch != policy::generation()
                || policy::profile() != profile
                || policy::blocked()
                || web.local_source().is_none()
            {
                Err(PROFILE)
            } else {
                Ok(())
            }
        };
        valid()?;
        let write = op != "identity.get";
        if write && (self.relais_live.busy() || self.archives.busy() || self.pending.is_some()) {
            return Err(CHANGED);
        }
        let changed;
        let result = if self.records_cache.testing() {
            let f = self.records_cache.file.as_mut().ok_or(SCOPE)?;
            let mut simulated = std::mem::take(&mut f.simulated_roster);
            let previous = simulated.calendar_personal().ok().map(str::to_owned);
            let result = run(&mut simulated, Some(f), op, a, self.revision);
            changed = previous.as_deref() != simulated.calendar_personal().ok();
            f.simulated_roster = simulated;
            result?
        } else {
            let base = work::local(self.check)?;
            let _guard = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            if archives::read(&base)? != self.archives.source {
                return Err(CHANGED);
            }
            let store = active_store(&self.settings.value, self.check, role)?;
            let mut roster = store.identity_roster(role)?;
            let previous = roster.calendar_personal().ok().map(str::to_owned);
            let result = if op == "calendar.identity" {
                let site = if self.settings.value["portalUrl"] == "" {
                    "original:private-local".to_owned()
                } else {
                    archives::site(&self.settings.value)?
                };
                let prefs = crate::library::sharing::Settings::load(&base, &site, role)?;
                store.choose_calendar_person(
                    role,
                    &mut roster,
                    a,
                    prefs.calendar_author(&store)?,
                    valid,
                    (
                        self.records_cache.file.as_ref(),
                        &self.settings.value,
                        &crate::library::local_zone_id(),
                    ),
                )?
            } else {
                run(
                    &mut roster,
                    self.records_cache.file.as_ref(),
                    op,
                    a,
                    self.revision,
                )?
            };
            valid()?;
            changed = previous.as_deref() != roster.calendar_personal().ok();
            if write && changed {
                if op != "calendar.identity" {
                    store.save_identity_checked(role, &roster, valid)?;
                }
                self.settings.value["dashboard"]["personalTechnician"] =
                    json!(roster.calendar_personal().unwrap_or(""));
            }
            result
        };
        if write && changed {
            self.after_identity_change();
        }
        Ok(result)
    }
    pub(in crate::ui::original) fn after_identity_change(&mut self) {
        self.revision += 1;
        self.remap_grid();
        if let Some(f) = &mut self.records_cache.file {
            f.boards = Default::default();
            f.instance = None;
            if let Some(s) = f.settings.as_mut() {
                s["dashboard"]["personalTechnician"] = if f.test_mode {
                    json!(f.simulated_roster.calendar_personal().unwrap_or(""))
                } else {
                    self.settings.value["dashboard"]["personalTechnician"].clone()
                };
            }
        }
    }
    pub(in crate::ui::original) fn workplace_scope(&self) -> Local<Value> {
        choices::choices(
            self.profile.active(),
            self.records_cache.file.as_ref(),
            &self.current(),
            &self.settings.value,
            self.revision,
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn file(source: &Value) -> Option<LocalFileState> {
        if source["source"] == "none" {
            return None;
        }
        let mut f = LocalFileState::new(
            "source".into(),
            List::from_snapshot(
                serde_json::from_value(source["headers"].clone()).unwrap(),
                serde_json::from_value(source["rows"].clone()).unwrap(),
            )
            .unwrap(),
            false,
        );
        if source["source"] == "browser" {
            f.mapping=demo::correspondance::State::restored(&json!({"columnMappings":{"id":"ID","title":"Titre","status":"Statut","assignee":"Attribution","group":"Équipes"}})).unwrap();
            f.browser = Some("https://session-glpi.test/glpi".into());
            f.fingerprint = Some("scope".into());
        }
        Some(f)
    }
    fn cases() -> Value {
        serde_json::from_str(include_str!("../../../../../parity/people-session.json")).unwrap()
    }
    #[test]
    fn original_640_identity_calendar_and_intersection_of_personal_team_and_ticket_scopes() {
        replay(&cases());
    }
    #[test]
    fn original_640_repeated_identity_preserves_session_and_views() {
        let source: Value =
            serde_json::from_str(include_str!("../../../../../parity/choice-session.json"))
                .unwrap();
        assert_eq!(
            source
                .as_array()
                .unwrap()
                .iter()
                .map(|c| c["calls"].as_array().unwrap().len())
                .sum::<usize>(),
            39
        );
        replay(&source);
    }
    fn replay(cases: &Value) {
        for c in cases.as_array().unwrap() {
            let f = file(c);
            let mut profile = preferences::defaults();
            let mut roster = Roster::default();
            let mut revision = 2u64;
            for step in c["calls"].as_array().unwrap() {
                let op = step["op"].as_str().unwrap();
                let mut a = step["input"].clone();
                if let Some(delta) = a["revision"].as_i64() {
                    a["revision"] = json!(2 + delta)
                }
                let result = if op == "records.list" {
                    let data = f.as_ref().unwrap();
                    data.scoped(&a, &profile, revision).and_then(|scope| {
                        grid::selected_rows(
                            &data.table,
                            scope.as_ref().unwrap_or(&a),
                            &data.mapping,
                        )
                        .map(|indices| json!(indices))
                    })
                } else {
                    run(&mut roster, f.as_ref(), op, &a, revision)
                };
                match result {
                    Ok(mut result) => {
                        assert_eq!(step["error"], "", "{op} {a}");
                        if op != "records.list" && op != "identity.get" {
                            let changed = profile["dashboard"]["personalTechnician"]
                                .as_str()
                                .unwrap_or("")
                                != roster.personal().unwrap_or("");
                            assert_eq!(json!(identity_events(changed)), step["events"], "{op} {a}");
                            revision += u64::from(changed);
                            profile["dashboard"]["personalTechnician"] =
                                json!(roster.personal().unwrap_or(""));
                        }
                        if let Some(n) = result.get("revision").and_then(Value::as_u64) {
                            result["revision"] = json!(n - 2)
                        }
                        assert_eq!(result, step["response"], "{} {op} {a}", c["source"]);
                    }
                    Err(e) => assert_eq!(e, step["error"], "{} {op} {a}", c["source"]),
                }
                assert_eq!(revision - 2, step["delta"]);
            }
        }
    }

    #[test]
    fn overlapping_groups_basket_and_local_identity_compose_before_paging() {
        let mut f = file(&cases()[2]).unwrap();
        f.table.add(&[1, 2, 4, 5]).unwrap();
        let settings = json!({"dashboard":{"business":{"weatherRules":[{"kind":"team","id":"multi","values":["Nord","Sud"]}]},"personalTechnician":"Luc Brun"}});
        let a = json!({"revision":4,"basketOnly":true,"focusKeys":["group:Sud","team:multi"],"mine":true,"view":true});
        let args = f.scoped(&a, &settings, 4).unwrap().unwrap();
        let rows = grid::selected_rows(&f.table, &args, &f.mapping).unwrap();
        assert_eq!(rows, [2]);
        assert!(f.scoped(&a, &settings, 5).is_err());
        assert_eq!(
            f.scoped(
                &json!({"mine":true,"personalTechnician":"Luc Brun"}),
                &json!({}),
                4
            )
            .unwrap_err(),
            NO_PERSON
        );
        f.test_mode = true;
        assert_eq!(f.scoped(&a, &settings, 4).unwrap_err(), NO_PERSON);
    }
    #[test]
    fn roster_restart_and_guard_preserve_personal_identity_and_calendar_resource() {
        let base = std::env::temp_dir().join(format!("glpi-people-{}", team::guid().unwrap()));
        let site = "https://session-glpi.test/glpi/";
        let role = Role::Tech;
        {
            let store = Store::open(&base, site, role).unwrap();
            let mut r = store.identity_roster(role).unwrap();
            run(
                &mut r,
                None,
                "identity.create",
                &json!({"revision":5,"label":"Jo Test"}),
                5,
            )
            .unwrap();
            assert!(
                store
                    .save_identity_checked(role, &r, || Err(PROFILE))
                    .is_err()
            );
            assert!(store.identity_roster(role).unwrap().personal().is_err());
            store.save_identity(role, &r).unwrap();
        }
        {
            let store = Store::open(&base, site, role).unwrap();
            let mut r = store.identity_roster(role).unwrap();
            assert_eq!(r.personal().unwrap(), "JO TEST");
            run(&mut r, None, "identity.clear", &json!({"revision":8}), 8).unwrap();
            store.save_identity(role, &r).unwrap();
            let mut active = store.identity_roster(role).unwrap();
            let result = run(&mut active, None, "identity.get", &json!({}), 9).unwrap();
            assert_eq!(result["total"], 1);
            assert!(result["current"].is_null());
        }
        assert!(Store::open(&base, site, Role::User).is_err());
        assert!(
            Store::open(&base, "https://other.invalid/", role)
                .unwrap()
                .identity_roster(role)
                .unwrap()
                .personal()
                .is_err()
        );
        std::fs::remove_dir_all(&base).unwrap();
    }
}
