//! Scoped local projection for the original Library view. Runs on the
//! cancellable library thread, never the WebView message pump.
use super::*;
use chrono::{DateTime, Datelike, NaiveDateTime, Utc};
use glpi_pilot::collection::{
    LibraryCollectionOptions as Options, LibraryCollectionState as State, TimeZones,
};
use serde_json::{Value, json};
use windows_sys::Win32::System::Time::*;
const POLICY: &str = "collection/options";
const INVALID: &str = "Réglages de collecte invalides.";
struct Zones;
fn name(z: &DYNAMIC_TIME_ZONE_INFORMATION) -> String {
    String::from_utf16_lossy(
        &z.TimeZoneKeyName[..z
            .TimeZoneKeyName
            .iter()
            .position(|c| *c == 0)
            .unwrap_or(z.TimeZoneKeyName.len())],
    )
}
pub(super) fn local_id() -> String {
    let mut z = DYNAMIC_TIME_ZONE_INFORMATION::default();
    // SAFETY: Windows initializes a writable structure.
    if unsafe { GetDynamicTimeZoneInformation(&mut z) } == u32::MAX || name(&z).is_empty() {
        "UTC".into()
    } else {
        name(&z)
    }
}
fn dynamic(id: &str) -> Option<DYNAMIC_TIME_ZONE_INFORMATION> {
    let mut zone = DYNAMIC_TIME_ZONE_INFORMATION::default();
    for i in 0.. {
        // SAFETY: one writable structure per synchronous enumeration.
        if unsafe { EnumDynamicTimeZoneInformation(i, &mut zone) } != 0 {
            return None;
        }
        if name(&zone).eq_ignore_ascii_case(id) {
            return Some(zone);
        }
    }
    None
}
impl TimeZones for Zones {
    fn known(&self, id: &str) -> bool {
        id.parse::<chrono_tz::Tz>().is_ok() || dynamic(id).is_some()
    }
    fn local_time(&self, id: &str, utc: DateTime<Utc>) -> Option<NaiveDateTime> {
        if let Ok(zone) = id.parse::<chrono_tz::Tz>() {
            return Some(utc.with_timezone(&zone).naive_local());
        }
        let z = dynamic(id)?;
        let mut rules = TIME_ZONE_INFORMATION::default();
        // SAFETY: fixed Windows input and output structures, no borrowed storage escapes.
        if unsafe { GetTimeZoneInformationForYear(utc.year().try_into().ok()?, &z, &mut rules) }
            == 0
        {
            return None;
        }
        crate::schedule::wall(utc.naive_utc(), &rules)
    }
}
pub(crate) fn apply(state: &mut State, args: &Value) -> Result<()> {
    let raw = args
        .get("options")
        .filter(|o| o.is_object())
        .ok_or(INVALID)?;
    let options: Options = serde_json::from_value(raw.clone()).map_err(|_| INVALID)?;
    options.validate(&Zones)?;
    if options.automatic && args["confirmedCollector"] != true {
        return Err("Confirmez le rôle de collecteur de ce poste.");
    }
    if args["revision"].as_i64() != Some(state.revision) {
        return Err("Les réglages ont changé. Actualisez le menu de collecte.");
    }
    if state.state == "running" {
        return Err("Mettez la collecte en pause avant de modifier son rythme.");
    }
    if options.automatic {
        if !state.scope.enabled || state.run_id.is_empty() {
            return Err("Lancez une première collecte ciblée avant toute programmation.");
        }
        return Err("Aucune session de collecte automatique attachée à cette fenêtre.");
    }
    state.options = options;
    state.next_at = None;
    state.validate_for_save(state.revision, &Zones)?;
    state.revision = state.revision.checked_add(1).ok_or(INVALID)?;
    Ok(())
}
fn summary(doc: &Doc) -> Value {
    let mut row = json!({"key":doc.key,"installation":doc.installation,"conflicts":0,"detailComplete":doc.complete(),"detailsCurrent":doc.confirmed()});
    row.as_object_mut().unwrap().extend(
        serde_json::to_value(&doc.seed)
            .unwrap()
            .as_object()
            .unwrap()
            .clone(),
    );
    row["ticket"]["active"] = json!(!matches!(doc.seed.status_code, Some(5 | 6)));
    row
}
pub(crate) fn lookup(
    site: &str,
    args: &Value,
    get: impl FnOnce(&str) -> Result<Option<(String, Value)>>,
) -> Result<Value> {
    let id = args["id"].as_str().ok_or(BAD)?;
    let address = args["url"]
        .as_str()
        .filter(|s| s.len() <= 8192)
        .ok_or(BAD)?;
    let normalized = id.trim_start_matches('0');
    let url = url::Url::parse(address).map_err(|_| BAD)?;
    let mut ids = url.query_pairs().filter(|(k, _)| k == "id");
    let (_, actual) = ids.next().ok_or(BAD)?;
    if ids.next().is_some()
        || actual.trim_start_matches('0') != normalized
        || id.len() > 20
        || !id.bytes().all(|v| v.is_ascii_digit())
    {
        return Err(BAD);
    }
    let ticket = serde_json::from_value(json!({"id":actual,"url":address})).map_err(|_| BAD)?;
    let key = crate::document::key(&ticket, site)?;
    let hit = get(normalized)?;
    if let Some((stored, t)) = hit {
        if stored != key {
            return Err(BAD);
        }
        Ok(json!({"found":true,"key":key,"installation":site,"ticket":t}))
    } else {
        Ok(json!({"found":false,"key":null,"installation":site,"ticket":{"id":id,"url":address}}))
    }
}
impl Library {
    /// Do not create an empty ticket collection just to inspect one dossier.
    pub(crate) fn inventory_copy(&self, id: &str) -> Result<Option<Doc>> {
        self.local_copy(id)
    }
    pub(crate) fn private_copy(
        base: &std::path::Path,
        site: &str,
        role: Role,
        personal: &Value,
    ) -> Result<Option<(Value, Value)>> {
        let Some(db) = Self::existing_local(base, site, role)? else {
            return Ok(None);
        };
        let id = personal["id"]
            .as_str()
            .filter(|s| s.parse::<u64>().is_ok_and(|n| n > 0))
            .ok_or(BAD)?;
        match db.local_copy(id)? {
            None => Ok(None),
            Some(doc) => doc.workplace_copy(personal),
        }
    }
    pub(crate) fn existing_local(
        base: &std::path::Path,
        site: &str,
        role: Role,
    ) -> Result<Option<Self>> {
        require(role, false)?;
        let dir = sharing::Settings::load(base, site, role)?.directory(base, site)?;
        if !dir.join("tickets.redb").try_exists().map_err(|_| IO)? {
            return Ok(None);
        }
        Self::open(base, site, role).map(Some)
    }

    /// A partial or disputed ticket can be opened by a technician, but its
    /// timeline may not be used to infer which party needs to respond.
    pub(crate) fn waiting_copy(
        &self,
        row: &Value,
        check: &impl Fn() -> Result<()>,
    ) -> Result<Option<Value>> {
        check()?;
        let id = row["id"]
            .as_str()
            .filter(|v| v.parse::<u64>().is_ok_and(|n| n > 0 && n.to_string() == *v))
            .ok_or(BAD)?;
        let Some(doc) = self.local_copy(id)? else {
            return Ok(None);
        };
        if !doc.complete()
            || !doc.confirmed()
            || doc.conflict_count() != 0
            || !self
                .conflicts_for(&doc, check)?
                .as_array()
                .is_some_and(Vec::is_empty)
        {
            return Ok(None);
        }
        check()?;
        Ok(doc.workplace_copy(row)?.map(|(detail, _)| detail))
    }
    pub(crate) fn original_read(
        &self,
        op: &str,
        args: &Value,
        role: Role,
        check: &impl Fn() -> Result<()>,
    ) -> Result<Value> {
        require(role, false)?;
        check()?;
        if op.starts_with("library.history.") || op == "advance" {
            return self.history_command(op, role, check);
        }
        let site = &self.state.site;
        if op == "library.reference" {
            return lookup(site, args, |id| {
                let doc = self.local_copy(id)?;
                check()?;
                Ok(doc.map(|d| (d.key, json!(d.seed.ticket))))
            });
        }
        if matches!(op, "library.collection.get" | "library.collection.settings") {
            let mut state = get::<State>(&self.db, POLICY)?.unwrap_or_else(|| State {
                options: Options::new(&local_id()),
                ..State::default()
            });
            state.validate_for_save(state.revision, &Zones)?;
            if op == "library.collection.settings" {
                apply(&mut state, args)?;
                self.commit(&[(POLICY.into(), encoded(POLICY, &state)?)], None, || {
                    if check().is_ok() { role } else { Role::User }
                })?;
                return Ok(json!(state));
            }
            return Ok(
                json!({"state":state,"installation":site,"activity":{"state":"idle"},"applicationMustRemainOpen":true,"scope":state.scope,"teams":[],"warnings":[],"available":false,"catalog":[],"message":"Bibliothèque locale, sans collecte en arrière-plan.","maxRows":10000,"windowSize":10000}),
            );
        }
        if matches!(op, "library.ticket" | "library.conflicts" | "library.open") {
            let key = args["key"].as_str().ok_or(BAD)?;
            let id = key.rsplit(':').next().ok_or(BAD)?;
            if id.is_empty() || id.len() > 20 || !id.bytes().all(|c| c.is_ascii_digit()) {
                return Err(BAD);
            }
            let d = self.local_copy(id)?.ok_or(BAD)?;
            if d.key != key {
                return Err(BAD);
            }
            if op == "library.conflicts" {
                return self.conflicts_for(&d, check);
            }
            if op == "library.open" {
                return Ok(json!({"number":id.parse::<u64>().map_err(|_|BAD)?}));
            }
            let mut value = json!(d);
            if !self.keys(&format!("alternative/{id}/"))?.is_empty() {
                value["conflicts"] = json!(1);
                value["detailsCurrent"] = json!(false)
            }
            return Ok(value);
        }
        let mut ids = self.local_ids()?;
        if op == "library.get" {
            let (mut content, mut solved) = (0, 0);
            for id in &ids {
                check()?;
                let d = self.local_copy(id)?.ok_or(BAD)?;
                content += usize::from(d.complete());
                solved += usize::from(matches!(d.seed.status_code, Some(5 | 6)));
            }
            let n = ids.len();
            let sources = if n == 0 {
                json!([])
            } else {
                json!([{"installation":site,"label":site,"ticketCount":n}])
            };
            return Ok(
                json!({"administration":role==Role::Admin,"stats":{"ticketCount":n,"contentCount":content,"resolvedCount":solved,"conflictCount":self.state.conflicts+self.keys("alternative/")?.len() as u64,"pendingCount":self.keys("pending/")?.len()},"sources":sources,"settings":{"syncMode":"local"},"sync":{"state":"idle"},"team":{"pending":0},"relaisExport":{"available":n>0,"installation":site,"message":"Ajoutez des tickets confirmés pour préparer un fichier Relais."}}),
            );
        }
        if op != "library.search" {
            return Err(BAD);
        }
        let requested = args["installation"].as_str().unwrap_or("");
        if !requested.is_empty() && requested != site {
            return Err(BAD);
        }
        let offset = args
            .get("offset")
            .map_or(Ok(0), |v| v.as_u64().ok_or(BAD))?;
        let limit = args
            .get("limit")
            .map_or(Ok(25), |v| v.as_u64().ok_or(BAD))?
            .clamp(1, 100);
        let text = args["text"].as_str().unwrap_or("").trim().to_lowercase();
        if text.len() > 8000 {
            return Err(BAD);
        }
        let words: Vec<_> = text.split_whitespace().take(20).collect();
        self.exclude_misses(&mut ids, role, &words, &text, check)?;
        let mut hits = Vec::new();
        for id in ids {
            check()?;
            let d = self.local_copy(&id)?.ok_or(BAD)?;
            if args["resolvedOnly"] == true && !matches!(d.seed.status_code, Some(5 | 6)) {
                continue;
            }
            let e = d.searchable()?;
            let exact = text.trim_start_matches('#') == id;
            let title = d.seed.title.to_lowercase();
            let score = words
                .iter()
                .filter(|w| {
                    title.contains(**w)
                        || e.visible_passages().any(|p| p.to_lowercase().contains(**w))
                })
                .count();
            if !text.is_empty() && !exact && score == 0 {
                continue;
            }
            hits.push((std::cmp::Reverse((exact, score)), id));
        }
        hits.sort_unstable();
        let total = hits.len();
        let mut rows = vec![];
        for (_, id) in hits.into_iter().skip(offset as usize).take(limit as usize) {
            check()?;
            let d = self.local_copy(&id)?.ok_or(BAD)?;
            let entry = d.searchable()?;
            let mut row = summary(&d);
            let alternatives = self.keys(&format!("alternative/{id}/"))?.len();
            row["conflicts"] = json!(d.conflict_count() as usize + alternatives);
            if alternatives > 0 {
                row["detailsCurrent"] = json!(false)
            }
            let citations:Vec<_>=entry.visible_passages().filter(|p|words.iter().any(|w|p.to_lowercase().contains(w))).take(3)
      .map(|p|json!({"section":"Contenu conservé","excerpt":p.chars().take(400).collect::<String>(),"current":d.confirmed()})).collect();
            row["citations"] = json!(citations);
            for field in ["fields", "indexHeaders", "indexValues"] {
                row.as_object_mut().unwrap().remove(field);
            }
            rows.push(row);
        }
        Ok(json!({"offset":offset,"limit":limit,"total":total,"rows":rows}))
    }
}

fn excerpt(d: &Doc) -> Value {
    let doc = json!(d);
    let seed = &doc["seed"];
    let mut available = 200_000usize;
    let mut sections = Vec::new();
    for part in doc["detail"]["sections"].as_array().into_iter().flatten() {
        let mut rows = vec![];
        for row in part["data"]["rows"].as_array().into_iter().flatten() {
            if available == 0 {
                break;
            }
            let line = row
                .as_array()
                .into_iter()
                .flatten()
                .filter_map(Value::as_str)
                .collect::<Vec<_>>()
                .join("\n");
            let mut shown = String::new();
            for c in line.chars() {
                if c.len_utf16() > available {
                    shown.push_str("\n[Suite conservée dans la base ; aperçu limité.]");
                    available = 0;
                    break;
                }
                available -= c.len_utf16();
                shown.push(c)
            }
            rows.push(json!([shown]))
        }
        sections.push(json!({"name":part["name"],"data":{"rows":rows}}));
        if available == 0 {
            break;
        }
    }
    json!({"seed":{"ticket":seed["ticket"],"title":seed["title"],"status":seed["status"],"category":seed["category"],
   "lastModifiedRaw":seed["lastModifiedRaw"],"lastModifiedAt":seed["lastModifiedAt"]},"readAt":doc["readAt"],"detail":{"sections":sections}})
}
impl Library {
    fn conflicts_for(&self, d: &Doc, check: &impl Fn() -> Result<()>) -> Result<Value> {
        let id = &d.seed.ticket.id;
        let mut rows = vec![];
        let mut push = |key: &str, current: &Doc, original: Doc, reason: &str| -> Result<()> {
            original.validate(&self.state.site)?;
            current.validate(&self.state.site)?;
            if original.key != d.key || current.key != d.key {
                return Err(BAD);
            }
            rows.push(json!({"id":hash(key),"reason":reason,"recordedAt":null,"current":excerpt(current),"incoming":excerpt(&original)}));
            Ok(())
        };
        let mut left = 3;
        for key in self.keys(&format!("alternative/{id}/"))? {
            check()?;
            push(
                &key,
                d,
                get(&self.db, &key)?.ok_or(IO)?,
                "Version concurrente issue d’un import",
            )?;
            left -= 1;
            if left == 0 {
                break;
            }
        }
        if left > 0 {
            for key in self.keys(&format!("history/{id}/"))?.into_iter().rev() {
                check()?;
                let (current, reason): (Doc, String) = get(&self.db, &key)?.ok_or(IO)?;
                let other = format!("conflict/{}", current.central_revision);
                if let Some(incoming) = get(&self.db, &other)? {
                    push(&other, &current, incoming, &reason)?;
                    left -= 1;
                    if left == 0 {
                        break;
                    }
                }
            }
        }
        Ok(json!(rows))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn handover_reads_confirmed_local_tickets_only_and_never_opens_an_absent_database() {
        const SITE: &str = "https://glpi.invalid/support";
        let base = std::env::temp_dir().join(format!("glpi-brief-{}", team::guid().unwrap()));
        std::fs::create_dir(&base).unwrap();
        let data: Value =
            serde_json::from_str(include_str!("../../../parity/corpus.json")).unwrap();
        let sample = data["records"]
            .as_array()
            .unwrap()
            .iter()
            .find(|r| r["document"]["detail"]["ticket"]["id"] == "42")
            .unwrap();
        let mut row = sample["document"]["detail"]["ticket"].clone();
        row["key"] = json!("fictif");
        let mut doc = Doc::parse(&sample["document"].to_string(), SITE).unwrap();
        let key = "import/42";
        let tech = || Role::Tech;
        assert!(Library::existing_local(&base, SITE, Role::User).is_err());
        assert!(
            Library::existing_local(&base, SITE, tech())
                .unwrap()
                .is_none()
        );
        {
            let db = Library::open(&base, SITE, tech()).unwrap();
            assert!(db.waiting_copy(&row, &|| Ok(())).unwrap().is_none());
            db.commit(&[(key.into(), encoded(key, &doc).unwrap())], None, tech)
                .unwrap();
        }
        {
            let db = Library::existing_local(&base, SITE, tech())
                .unwrap()
                .unwrap();
            assert_eq!(
                db.waiting_copy(&row, &|| Ok(())).unwrap().unwrap()["ticket"]["id"],
                "42"
            );
            assert_eq!(db.waiting_copy(&row, &|| Err("revoked")), Err("revoked"));
            let mut foreign = row.clone();
            foreign["url"] = json!("https://other.invalid/front/ticket.form.php?id=42");
            assert!(db.waiting_copy(&foreign, &|| Ok(())).is_err());
            doc.mark_disputed();
            db.commit(&[(key.into(), encoded(key, &doc).unwrap())], None, tech)
                .unwrap();
            assert!(db.waiting_copy(&row, &|| Ok(())).unwrap().is_none());
        }
        std::fs::remove_dir_all(base).unwrap()
    }
    #[test]
    fn collection_windows_against_published_options_and_daylight_saving() {
        let reference: Value =
            serde_json::from_str(include_str!("../../../parity/collection-window.json")).unwrap();
        let time = reference["instant"].as_str().unwrap().parse().unwrap();
        for c in reference["cases"].as_array().unwrap() {
            let options: Options = serde_json::from_value(c["options"].clone()).unwrap();
            assert_eq!(json!(options.allows(time, &Zones).ok()), c["allowed"])
        }
        for row in reference["held"].as_array().unwrap() {
            let state: State = serde_json::from_value(row.clone()).unwrap();
            assert_eq!(state.held(), row["held"])
        }
    }
    #[test]
    fn pinned_reference_resolves_existing_and_rejects_ambiguous_urls() {
        let site = "https://fixture.example/glpi";
        let cases: Vec<Value> =
            serde_json::from_str(include_str!("../../../parity/library-lookup.json")).unwrap();
        for case in &cases {
            let result = lookup(site, &case["input"], |id| {
                Ok((id == "7").then(|| {
                    (
                        format!("{}:ticket:7", &hash(site)[..24]),
                        cases[0]["input"].clone(),
                    )
                }))
            });
            assert_eq!(result.ok().unwrap_or(Value::Null), case["output"], "{case}")
        }
        assert!(lookup("https://other.invalid", &cases[0]["input"], |_| panic!()).is_err())
    }
    #[test]
    fn collection_revision_authority_and_stop_guard() {
        let dir = std::env::temp_dir().join(team::guid().unwrap());
        let site = "https://fixture.invalid/glpi";
        let db = Library::open(&dir, site, Role::Tech).unwrap();
        let read = |role| db.original_read("library.collection.get", &json!({}), role, &|| Ok(()));
        assert!(read(Role::User).is_err());
        let mut opts = read(Role::Tech).unwrap()["state"]["options"].clone();
        opts["batchSize"] = json!(47);
        let args = json!({"revision":0,"options":opts});
        let save =
            |a: &Value| db.original_read("library.collection.settings", a, Role::Tech, &|| Ok(()));
        opts["automatic"] = json!(true);
        assert!(save(&json!({"revision":0,"options":opts,"confirmedCollector":true})).is_err());
        assert!(
            db.original_read("library.collection.settings", &args, Role::Tech, &|| Err(
                "stop"
            ))
            .is_err()
        );
        assert_eq!(save(&args).unwrap()["revision"], 1);
        assert!(save(&args).is_err());
        drop(db);
        let db = Library::open(&dir, site, Role::Tech).unwrap();
        let state = db
            .original_read("library.collection.get", &json!({}), Role::Tech, &|| Ok(()))
            .unwrap();
        assert_eq!(state["state"]["options"]["batchSize"], 47);
        drop(db);
        std::fs::remove_dir_all(dir).unwrap()
    }
}
