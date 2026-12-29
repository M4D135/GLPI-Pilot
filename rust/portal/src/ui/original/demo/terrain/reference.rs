//! Exercise reference. Editing is isolated from saved decisions until a
//! versioned, explicitly confirmed preview has been applied.
use super::*;
use tours::page;
pub(in crate::ui::original) const OPS: &[&str] = &[
    "terrain.review.list",
    "terrain.review.detail",
    "terrain.reference.import",
    "terrain.reference.importApply",
    "terrain.reference.importPage",
    "terrain.reference.state",
    "terrain.reference.list",
    "terrain.reference.detail",
    "terrain.reference.upsert",
    "terrain.reference.delete",
    "terrain.reference.configure",
    "terrain.reference.reset",
    "terrain.reference.simulate",
    "terrain.reference.promote",
    "terrain.reference.preview",
    "terrain.reference.previewPage",
    "terrain.reference.apply",
];
const INVALID: &str = "Vérifiez les identifiants, les champs et les rattachements du référentiel.";
const LIMITED: &str = "La simulation conserve les quatre sites et communes d’origine. Testez vos variantes dans le brouillon.";
fn kind(a: &Value) -> Local<&'static str> {
    match a["kind"].as_str() {
        Some("city") => Ok("cities"),
        Some("site") => Ok("sites"),
        Some("building") => Ok("buildings"),
        _ => Err(INVALID),
    }
}
fn rows<'a>(data: &'a Value, k: &str) -> Local<&'a [Value]> {
    data[k].as_array().map(Vec::as_slice).ok_or(INVALID)
}
fn entry<'a>(data: &'a Value, k: &str, id: &Value) -> Local<&'a Value> {
    rows(data, k)?
        .iter()
        .find(|r| r["id"] == *id)
        .ok_or(INVALID)
}
fn initial() -> Value {
    let mut v = reference(true, &Value::Null);
    for l in sites() {
        let c = &mut v["cities"][l.index];
        c["territoryPath"] = json!(format!("Territoire fictif / Secteur {}", LABELS[l.index]));
        c["aliases"] = json!([]);
        c["rules"] = json!([]);
        c["excludedTerms"] = json!([]);
        let s = &mut v["sites"][l.index];
        s["aliases"] = json!([]);
        s["openings"] = json!([]);
        s["closedDates"] = json!([]);
    }
    v["buildings"] = json!([]);
    v["configuration"] = json!({"enabled":true,"titleColumn":"Titre","locationColumn":"Lieu","sourcePriority":["manual","location","building","site","title"]});
    v
}
const CSV_COLUMNS: [&str; 21] = [
    "Type",
    "Id",
    "VilleId",
    "Nom",
    "Alias",
    "CodePostal",
    "Region",
    "Departement",
    "Secteur",
    "Adresse",
    "Latitude",
    "Longitude",
    "Exclusions",
    "Regles",
    "Territoire",
    "SiteId",
    "Etage",
    "Ouvertures",
    "Fermetures",
    "Contact",
    "Materiel",
];
const CSV_KEYS: [&str; 21] = [
    "",
    "id",
    "cityId",
    "name",
    "aliases",
    "postalCode",
    "region",
    "department",
    "sector",
    "address",
    "latitude",
    "longitude",
    "excludedTerms",
    "rules",
    "territoryPath",
    "siteId",
    "floor",
    "openings",
    "closedDates",
    "contact",
    "equipment",
];
struct Import {
    rev: u64,
    version: u64,
    token: String,
    name: String,
    next: Value,
    changes: Vec<Value>,
}
struct Preview {
    token: String,
    revision: u64,
    started: Instant,
    changes: Vec<Value>,
    mapped: BTreeMap<String, Location>,
    valid: bool,
}
pub(super) struct Reference {
    saved: Value,
    draft: Value,
    version: u64,
    preview: Option<Preview>,
    import: Option<Import>,
}
impl Default for Reference {
    fn default() -> Self {
        let saved = initial();
        Self {
            draft: saved.clone(),
            saved,
            version: 1,
            preview: None,
            import: None,
        }
    }
}
fn required(a: &Value, k: &str, n: usize) -> Local<String> {
    let v = field(a, k, n)?.trim();
    if v.is_empty() || v.chars().any(char::is_control) {
        return Err(INVALID);
    }
    Ok(v.into())
}
fn strings<'a>(v: &'a Value, k: &str) -> Local<Vec<&'a str>> {
    if v.get(k).is_none() {
        return Ok(vec![]);
    }
    let a = rows(v, k)?;
    if a.len() > 200 {
        return Err(INVALID);
    }
    a.iter()
        .map(|x| {
            x.as_str()
                .filter(|s| {
                    !s.trim().is_empty()
                        && s.encode_utf16().count() <= 200
                        && !s.chars().any(char::is_control)
                })
                .ok_or(INVALID)
        })
        .collect()
}
fn check_rule(v: &Value) -> Local<()> {
    required(v, "term", 120)?;
    field(v, "contextColumn", 120)?;
    if !field(v, "titlePattern", 512)?.is_empty() {
        return Err("Les expressions régulières ne sont pas prises en charge dans cet exercice.");
    }
    strings(v, "requiredTerms")?;
    strings(v, "excludedTerms")?;
    if !matches!(
        v["position"].as_str(),
        Some("any" | "start" | "end" | "token")
    ) || v["priority"].as_u64().is_none_or(|n| n > 100)
        || v["tokenPosition"]
            .as_u64()
            .is_none_or(|n| n > 10000 || v["position"] == "token" && n == 0)
    {
        return Err(INVALID);
    }
    Ok(())
}
fn validate(data: &Value) -> Local<()> {
    if data.to_string().len() > 1_000_000 {
        return Err(INVALID);
    }
    let mut ids = BTreeSet::new();
    for k in ["cities", "sites", "buildings"] {
        let items = rows(data, k)?;
        if items.len() > 500 {
            return Err(INVALID);
        }
        for x in items {
            let id = required(x, "id", 40)?;
            if !crate::analytics::guid(&id) || !ids.insert(id) {
                return Err(INVALID);
            }
            required(x, "name", 200)?;
            strings(x, "aliases")?;
            let lat = &x["latitude"];
            let lon = &x["longitude"];
            if !(lat.is_null() && lon.is_null()
                || lat.as_f64().is_some_and(|v| v.abs() <= 90.)
                    && lon.as_f64().is_some_and(|v| v.abs() <= 180.))
            {
                return Err(INVALID);
            }
            match k {
                "cities" => {
                    strings(x, "excludedTerms")?;
                    for rule in rows(x, "rules")? {
                        check_rule(rule)?;
                    }
                }
                "sites" => {
                    if x["cityId"] != "" {
                        entry(data, "cities", &x["cityId"])?;
                    }
                    if !rows(x, "openings")?.is_empty() || !strings(x, "closedDates")?.is_empty() {
                        return Err(
                            "Les horaires d’ouverture personnalisés ne sont pas disponibles en simulation.",
                        );
                    }
                }
                _ => {
                    entry(data, "sites", &x["siteId"])?;
                }
            }
        }
    }
    let c = &data["configuration"];
    field(c, "titleColumn", 120)?;
    field(c, "locationColumn", 120)?;
    let p = strings(c, "sourcePriority")?;
    if !c["enabled"].is_boolean()
        || p.is_empty()
        || p.iter().collect::<BTreeSet<_>>().len() != p.len()
        || p.iter()
            .any(|key| !matches!(*key, "manual" | "location" | "building" | "site" | "title"))
    {
        return Err(INVALID);
    }
    Ok(())
}
fn contains(hay: &str, needle: &str) -> bool {
    if needle.is_empty() {
        return false;
    }
    let term = needle.to_uppercase();
    let s = hay.to_uppercase();
    s.match_indices(&term).any(|(i, _)| {
        !s[..i].ends_with(char::is_alphanumeric)
            && !s[i + term.len()..].starts_with(char::is_alphanumeric)
    })
}
fn rule_matches(rule: &Value, title: &str, ctx: &Value) -> Local<bool> {
    let col = field(rule, "contextColumn", 120)?;
    let context = if col.is_empty() {
        title
    } else {
        ctx[col].as_str().unwrap_or("")
    };
    if strings(rule, "requiredTerms")?
        .iter()
        .any(|t| !contains(context, t))
        || strings(rule, "excludedTerms")?
            .iter()
            .any(|t| contains(context, t))
    {
        return Ok(false);
    }
    let s = title.to_uppercase();
    let t = required(rule, "term", 120)?.to_uppercase();
    Ok(contains(title, &t)
        && match rule["position"].as_str() {
            Some("start") => s.trim_start().starts_with(&t),
            Some("end") => s.trim_end().ends_with(&t),
            Some("token") => {
                s.split_whitespace()
                    .nth(rule["tokenPosition"].as_u64().ok_or(INVALID)? as usize - 1)
                    == Some(t.as_str())
            }
            _ => true,
        })
}
fn decision(data: &Value, title: &str, ctx: &Value, manual: Option<Location>) -> Local<Value> {
    let config = &data["configuration"];
    if config["enabled"] == true {
        for source in strings(config, "sourcePriority")? {
            if source == "manual" {
                if let Some(l) = manual {
                    return Ok(matched(l, true));
                }
                continue;
            }
            let value = if source == "location" {
                ctx[field(config, "locationColumn", 120)?]
                    .as_str()
                    .unwrap_or("")
            } else {
                title
            };
            let mut candidates = vec![];
            let kinds: &[&str] = match source {
                "location" => &["buildings", "sites", "cities"],
                "building" => &["buildings"],
                "site" => &["sites"],
                _ => &["cities"],
            };
            for &k in kinds {
                for e in rows(data, k)? {
                    if strings(e, "excludedTerms")?
                        .iter()
                        .any(|t| contains(title, t))
                    {
                        continue;
                    }
                    let mut terms = strings(e, "aliases")?;
                    terms.push(field(e, "name", 200)?);
                    for t in terms {
                        if contains(value, t) {
                            candidates.push((0, t, k, e));
                            break;
                        }
                    }
                    if k == "cities" && source == "title" {
                        for rule in rows(e, "rules")? {
                            if rule_matches(rule, title, ctx)? {
                                candidates.push((
                                    rule["priority"].as_u64().ok_or(INVALID)? + 1,
                                    field(rule, "term", 120)?,
                                    k,
                                    e,
                                ))
                            }
                        }
                    }
                }
                if !candidates.is_empty() {
                    break;
                }
            }
            candidates.sort_by_key(|v| std::cmp::Reverse(v.0));
            if let Some(&(score, term, k, item)) = candidates.first() {
                if candidates
                    .iter()
                    .any(|x| x.0 == score && x.3["id"] != item["id"])
                {
                    return Ok(
                        json!({"state":2,"cityName":"","siteName":"","buildingName":"","explanation":"Plusieurs lieux possibles.","evidence":[]}),
                    );
                }
                let building = (k == "buildings").then_some(item);
                let site = if let Some(b) = building {
                    Some(entry(data, "sites", &b["siteId"])?)
                } else {
                    (k == "sites").then_some(item)
                };
                let city = if let Some(s) = site {
                    entry(data, "cities", &s["cityId"]).ok()
                } else {
                    Some(item)
                };
                let name = |v: Option<&Value>, key: &str| v.map_or(json!(""), |r| r[key].clone());
                let explanation = format!("Terme « {term} » reconnu dans la source {source}.");
                return Ok(
                    json!({"state":if city.is_some(){0}else{4},"cityName":name(city,"name"),"siteName":name(site,"name"),"buildingName":name(building,"name"),"cityId":name(city,"id"),"siteId":name(site,"id"),"isOverride":false,"confidence":"Terme reconnu","explanation":explanation,"evidence":[{"cityName":name(city,"name"),"siteName":name(site,"name"),"term":term,"decision":"Retenu","explanation":explanation}]}),
                );
            }
        }
    }
    Ok(
        json!({"state":1,"cityName":"","siteName":"","buildingName":"","explanation":"Aucune correspondance.","evidence":[]}),
    )
}
fn highlights(title: &str, v: &Value) -> Value {
    if let Some(term) = v["evidence"][0]["term"].as_str()
        && let Some(i) = title.find(term)
    {
        return json!([{"start":title[..i].encode_utf16().count(),"length":term.encode_utf16().count()}]);
    }
    json!([])
}
fn matched(l: Location, manual: bool) -> Value {
    let term = l.label();
    let explanation = if manual {
        "Correction locale appliquée."
    } else {
        "Lieu reconnu dans le référentiel local."
    };
    json!({"cityName":l.city(),"cityId":l.city_id(),"siteId":if l.city_only{String::new()}else{l.site_id()},"siteName":l.name(),"buildingName":"","isOverride":manual,"state":0,"confidence":"Lieu reconnu","explanation":explanation,"evidence":[{"cityName":l.city(),"siteName":l.name(),"term":term,"decision":"Retenu","explanation":explanation}]})
}

impl Reference {
    fn state(&self, rev: u64) -> Local<Value> {
        let sites = rows(&self.draft, "sites")?;
        Ok(
            json!({"revision":rev,"draftVersion":self.version,"dirty":self.draft!=self.saved,"conflicted":false,"cities":rows(&self.draft,"cities")?.len(),"sites":sites.len(),"buildings":rows(&self.draft,"buildings")?.len(),"sitesWithoutCity":sites.iter().filter(|s|s["cityId"]=="").count(),"configuration":self.draft["configuration"],"warnings":[LIMITED],"sourceLoaded":true,"historical":false,"preservedObservation":false,"observationKind":"simulation","target":"simulation"}),
        )
    }
    fn check(&self, a: &Value, rev: u64) -> Local<()> {
        if a["draftVersion"] != self.version || a["revision"] != rev {
            return Err(STALE);
        }
        Ok(())
    }
    fn change(&mut self, op: &str, a: &Value, rev: u64) -> Local<Value> {
        self.check(a, rev)?;
        let mut draft = self.draft.clone();
        match op {
            "terrain.reference.reset" => draft = self.saved.clone(),
            "terrain.reference.configure" => {
                draft["configuration"] = json!({"enabled":a["enabled"],"locationColumn":field(a,"locationColumn",120)?,"titleColumn":field(a,"titleColumn",120)?,"sourcePriority":a["sourcePriority"]})
            }
            "terrain.reference.promote" => {
                let term = required(a, "term", 120)?;
                let context = field(a, "requiredContext", 120)?.trim();
                let column = field(a, "contextColumn", 120)?;
                let city = draft["cities"]
                    .as_array_mut()
                    .ok_or(INVALID)?
                    .iter_mut()
                    .find(|c| c["id"] == a["cityId"])
                    .ok_or(INVALID)?;
                let rules = city["rules"].as_array_mut().ok_or(INVALID)?;
                if rules
                    .iter()
                    .any(|r| r["term"] == term && r["contextColumn"] == column)
                {
                    return Err("Règle déjà présente.");
                }
                rules.push(json!({"id":team::guid()?,"term":term,"requiredTerms":if context.is_empty(){vec![]}else{vec![context]},"excludedTerms":[],"priority":0,"position":"any","tokenPosition":0,"contextColumn":column,"titlePattern":""}));
            }
            "terrain.reference.upsert" | "terrain.reference.delete" => {
                let items = draft[kind(a)?].as_array_mut().ok_or(INVALID)?;
                if op == "terrain.reference.delete" {
                    let i = items
                        .iter()
                        .position(|v| v["id"] == a["id"])
                        .ok_or(INVALID)?;
                    items.remove(i);
                } else {
                    let e = &a["entry"];
                    if let Some(row) = items.iter_mut().find(|r| r["id"] == e["id"]) {
                        row.clone_from(e)
                    } else {
                        items.push(e.clone())
                    }
                }
            }
            _ => return Err(BAD),
        }
        validate(&draft)?;
        self.preview = None;
        self.version += 1;
        self.draft = draft;
        self.state(rev)
    }
    fn list(&self, a: &Value, rev: u64, choices: bool) -> Local<Value> {
        let mut out = vec![];
        let k = kind(a)?;
        let term = field(a, "search", 120)?.trim().to_uppercase();
        let scope = field(a, "parent", 400)?;
        for row in rows(&self.draft, k)? {
            if choices && k == "sites" && !scope.is_empty() && row["cityId"] != scope {
                continue;
            }
            let parent = match k {
                "cities" => field(row, "territoryPath", 1000)?,
                "sites" => entry(&self.draft, "cities", &row["cityId"])
                    .ok()
                    .and_then(|v| v["name"].as_str())
                    .unwrap_or("Commune non renseignée"),
                _ => field(entry(&self.draft, "sites", &row["siteId"])?, "name", 200)?,
            };
            let detail = field(
                row,
                match k {
                    "cities" => "postalCode",
                    "sites" => "address",
                    _ => "floor",
                },
                2000,
            )?;
            let aliases = strings(row, "aliases")?.join(" ; ");
            if ![field(row, "name", 200)?, parent, detail, &aliases]
                .iter()
                .any(|s| s.to_uppercase().contains(&term))
            {
                continue;
            }
            let rules = row[if k == "sites" { "openings" } else { "rules" }]
                .as_array()
                .map_or(0, Vec::len);
            out.push(json!({"id":row["id"],"value":row["id"],"name":row["name"],"label":row["name"],"parent":parent,"aliases":aliases,"detail":if choices{parent}else{detail},"rules":rules,"latitude":row["latitude"],"longitude":row["longitude"]}))
        }
        out.sort_by_key(|r| r["name"].to_string().to_uppercase());
        let mut result = page(a, out)?;
        result["draftVersion"] = json!(self.version);
        result["revision"] = json!(rev);
        Ok(result)
    }
    fn changes(&self, a: &Value, n: usize) -> Local<Value> {
        let p = self.preview.as_ref().ok_or(STALE)?;
        let mut v = page(a, p.changes.clone())?;
        v["token"] = json!(p.token);
        v["totalRows"] = json!(n);
        v["changedRows"] = json!(p.changes.len());
        v["limited"] = json!(false);
        v["preservedObservation"] = json!(false);
        v["target"] = json!("simulation");
        Ok(v)
    }
}
impl Demo {
    fn review(&self, op: &str, a: &Value, rev: u64) -> Local<Value> {
        if a["revision"] != rev {
            return Err(STALE);
        }
        let detail = op == "terrain.review.detail";
        let query = field(a, "search", 120)?.trim().to_uppercase();
        let filter = field(a, "filter", 20)?;
        if !matches!(
            filter,
            "" | "review" | "all" | "matched" | "manual" | "unmatched" | "ambiguous"
        ) {
            return Err(BAD);
        }
        let mut items = vec![];
        let mut manual_count = 0;
        for (i, row) in self.table.rows().iter().enumerate() {
            let (l, manual) = self.terrain.at(row)?;
            if detail {
                if a["row"] != i {
                    continue;
                }
                let m = matched(l, manual);
                let correction=self.terrain.changes.get(&row[0]).map(|(_,reason)|json!({"cityId":l.city_id(),"siteId":m["siteId"],"reason":reason,"updatedUtc":self.terrain.corrected_at.get(&row[0])}));
                let fields=self.table.headers.iter().zip(row).take(100).map(|(name,value)|json!({"name":name,"value":value.chars().take(2000).collect::<String>()})).collect::<Vec<_>>();
                return Ok(
                    json!({"revision":rev,"row":i,"id":row[0],"title":row[1],"titleTruncated":false,"match":m,"highlights":highlights(&row[1],&m),"correction":correction,"fields":fields}),
                );
            }
            manual_count += usize::from(manual);
            if !(matches!(filter, "all" | "matched") || filter == "manual" && manual) {
                continue;
            }
            if ![&row[0], &row[1], &l.city(), &l.name()]
                .iter()
                .any(|s| s.to_uppercase().contains(&query))
            {
                continue;
            }
            let mut v = matched(l, manual);
            v["rowIndex"] = json!(i);
            v["id"] = json!(row[0]);
            v["title"] = json!(row[1]);
            items.push(v);
        }
        if detail {
            return Err(BAD);
        }
        let mut v = page(a, items)?;
        v["revision"] = json!(rev);
        v["summary"] = json!({"applied":true,"matchedCount":self.table.rows().len(),"siteOnlyCount":0,"unmatchedCount":0,"ambiguousCount":0,"titleUnavailableCount":0,"manualCount":manual_count,"message":""});
        Ok(v)
    }
    fn prepare_reference(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let r = &self.terrain.reference;
        r.check(a, rev)?;
        let base = initial();
        let mut valid = r.draft["buildings"] == base["buildings"]
            && r.draft["sites"] == base["sites"]
            && rows(&r.draft, "cities")?.len() == 4;
        for c in rows(&r.draft, "cities")? {
            if !entry(&base, "cities", &c["id"]).is_ok_and(|v| {
                ["name", "latitude", "longitude"]
                    .iter()
                    .all(|&k| c[k] == v[k])
            }) {
                valid = false
            }
        }
        let mut mapped = BTreeMap::new();
        let mut changes = vec![];
        for (i, row) in self.table.rows().iter().enumerate() {
            let ctx: Value = self
                .table
                .headers
                .iter()
                .zip(row)
                .map(|(k, v)| (k.clone(), json!(v)))
                .collect();
            let current = self.terrain.at(row)?.0;
            let manual = self.terrain.changes.get(&row[0]).map(|c| c.0);
            let proposed = decision(&r.draft, &row[1], &ctx, manual)?;
            let loc = sites()
                .find(|l| l.city_id() == proposed["cityId"])
                .map(|l| Location {
                    city_only: proposed["siteId"] == "",
                    ..l
                });
            let after = loc.map_or_else(|| "À vérifier".into(), Location::label);
            if let Some(l) = loc {
                if !l.city_only && proposed["siteId"] != l.site_id() {
                    valid = false
                }
                if manual.is_some_and(|m| m != l) {
                    valid = false
                }
                mapped.insert(row[0].clone(), l);
            } else {
                valid = false
            }
            if current.label() != after {
                changes.push(json!({"rowIndex":i,"before":current.label(),"after":after,"explanation":proposed["explanation"]}));
            }
        }
        let preview = Preview {
            token: team::guid()?,
            revision: rev,
            started: Instant::now(),
            changes,
            mapped,
            valid,
        };
        self.terrain.reference.preview = Some(preview);
        self.terrain.reference.changes(a, self.table.rows().len())
    }
    pub(in crate::ui::original) fn ref_table(
        &self,
        a: &Value,
        rev: u64,
    ) -> Local<glpi_pilot::copies::lists::List> {
        let r = &self.terrain.reference;
        r.check(a, rev)?;
        validate(&r.draft)?;
        let headers = CSV_COLUMNS.map(String::from).to_vec();
        let mut data = vec![];
        for (k, name) in [
            ("cities", "Ville"),
            ("sites", "Site"),
            ("buildings", "Bâtiment"),
        ] {
            for v in rows(&r.draft, k)? {
                let mut row = vec![String::new(); headers.len()];
                row[0] = name.into();
                for (i, key) in CSV_KEYS.iter().enumerate().skip(1) {
                    let allowed = match k {
                        "cities" => matches!(i,1|3..=8|10..=14),
                        "sites" => matches!(i,1..=4|9..=11|17..=20),
                        _ => matches!(i, 1 | 3 | 4 | 15 | 16),
                    };
                    if allowed {
                        row[i] = match &v[*key] {
                            Value::String(s) => s.clone(),
                            Value::Null => String::new(),
                            Value::Array(values) if matches!(i, 4 | 12 | 18) => values
                                .iter()
                                .map(|x| x.as_str().ok_or(BAD))
                                .collect::<Local<Vec<_>>>()?
                                .join(" | "),
                            other => other.to_string(),
                        }
                    }
                }
                data.push(row)
            }
        }
        glpi_pilot::copies::lists::List::from_snapshot(headers, data)
    }
    pub(in crate::ui::original) fn import_reference(
        &mut self,
        a: &Value,
        rev: u64,
        name: &str,
        bytes: &[u8],
    ) -> Local<Value> {
        let r = &mut self.terrain.reference;
        r.check(a, rev)?;
        if bytes.len() > 8 * 1024 * 1024 {
            return Err(INVALID);
        }
        let csv =
            glpi_pilot::copies::lists::List::csv(std::str::from_utf8(bytes).map_err(|_| INVALID)?)?;
        let mut cols = BTreeMap::new();
        for (i, key) in csv.headers.iter().enumerate() {
            let col = CSV_COLUMNS
                .iter()
                .position(|k| k.eq_ignore_ascii_case(key.trim()))
                .ok_or(INVALID)?;
            if cols.insert(col, i).is_some() {
                return Err(INVALID);
            }
        }
        if !cols.contains_key(&3) || !(1..=8000).contains(&csv.rows().len()) {
            return Err(INVALID);
        }
        let mut next = r.draft.clone();
        let mut changes = vec![];
        let mut ids = BTreeSet::new();
        for row in csv.rows() {
            let col = |i: usize| cols.get(&i).map_or("", |&n| row[n].trim());
            let (k, label) = match col(0).to_lowercase().as_str() {
                "" | "ville" => ("cities", "Ville"),
                "site" => ("sites", "Site"),
                "bâtiment" | "batiment" => ("buildings", "Bâtiment"),
                _ => return Err(INVALID),
            };
            let name = col(3);
            let mut matching = rows(&next, k)?.iter().enumerate().filter(|(_, x)| {
                if !col(1).is_empty() {
                    x["id"] == col(1)
                } else {
                    x["name"]
                        .as_str()
                        .is_some_and(|s| s.to_lowercase() == name.to_lowercase())
                }
            });
            let old = matching.next();
            if matching.next().is_some() {
                return Err(INVALID);
            }
            let mut v = if let Some((_, x)) = old {
                x.clone()
            } else {
                let id = if col(1).is_empty() {
                    team::guid()?
                } else {
                    col(1).to_owned()
                };
                let mut x = json!({"id":id,"aliases":[]});
                if k == "sites" {
                    x["cityId"] = json!("");
                    x["openings"] = json!([]);
                    x["closedDates"] = json!([])
                }
                if k == "cities" {
                    x["rules"] = json!([]);
                    x["excludedTerms"] = json!([])
                }
                x
            };
            if !ids.insert(v["id"].clone().to_string()) {
                return Err(INVALID);
            }
            let mut fields = vec![];
            for &i in cols.keys().filter(|&&c| c > 1) {
                let allowed = match k {
                    "cities" => matches!(i,3..=8|10..=14),
                    "sites" => matches!(i,2..=4|9..=11|17..=20),
                    _ => matches!(i, 3 | 4 | 15 | 16),
                };
                let raw = col(i);
                if !allowed {
                    if !raw.is_empty() {
                        return Err(INVALID);
                    }
                    continue;
                }
                let key = CSV_KEYS[i];
                let value = match i {
                    4 | 12 | 18 => json!(
                        raw.split('|')
                            .map(str::trim)
                            .filter(|s| !s.is_empty())
                            .collect::<Vec<_>>()
                    ),
                    10 | 11 if raw.is_empty() => Value::Null,
                    10 | 11 => json!(
                        raw.replace(',', ".")
                            .parse::<f64>()
                            .ok()
                            .filter(|n| n.is_finite())
                            .ok_or(INVALID)?
                    ),
                    13 | 17 if raw.is_empty() => json!([]),
                    13 | 17 => serde_json::from_str(raw).map_err(|_| INVALID)?,
                    _ => json!(raw),
                };
                if value != v[key] && !(raw.is_empty() && v.get(key).is_none()) {
                    fields.push(CSV_COLUMNS[i]);
                    v[key] = value
                }
            }
            let (index, kind) = match old {
                None => (None, "Ajout"),
                Some((i, prev)) => (
                    Some(i),
                    if *prev == v {
                        "Identique"
                    } else {
                        "Modification"
                    },
                ),
            };
            let entries = next[k].as_array_mut().ok_or(INVALID)?;
            if let Some(idx) = index {
                entries[idx] = v
            } else {
                entries.push(v)
            }
            changes.push(json!({"name":name,"type":label,"kind":kind,"detail":fields.join(", ")}))
        }
        validate(&next)?;
        let token = team::guid()?;
        r.import = Some(Import {
            token: token.clone(),
            name: name.into(),
            changes,
            next,
            rev,
            version: r.version,
        });
        self.references("terrain.reference.importPage", &json!({"token":token}), rev)
    }
    pub(in crate::ui::original) fn references(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        let r = &mut self.terrain.reference;
        match op {
            "terrain.review.list" | "terrain.review.detail" => self.review(op, a, rev),
            "terrain.reference.importPage" | "terrain.reference.importApply" => {
                let p = r
                    .import
                    .as_ref()
                    .filter(|p| p.rev == rev && p.version == r.version && a["token"] == p.token)
                    .ok_or(STALE)?;
                if op.ends_with("Page") {
                    let mut view = page(a, p.changes.clone())?;
                    view["fileName"] = json!(p.name);
                    view["draftVersion"] = json!(p.version);
                    view["token"] = json!(p.token);
                    for (field, kind) in [
                        ("additions", "Ajout"),
                        ("modifications", "Modification"),
                        ("identical", "Identique"),
                    ] {
                        view[field] = json!(p.changes.iter().filter(|c| c["kind"] == kind).count())
                    }
                    return Ok(view);
                }
                if a["confirmed"] != true {
                    return Err("Confirmez la fusion proposée dans le brouillon.");
                }
                let p = r.import.take().ok_or(STALE)?;
                r.draft = p.next;
                r.version += 1;
                r.preview = None;
                r.state(rev)
            }
            "terrain.reference.state" => r.state(rev),
            "terrain.reference.detail" => Ok(
                json!({"entry":entry(&r.draft,kind(a)?,&a["id"])?,"draftVersion":r.version,"revision":rev}),
            ),
            "terrain.reference.list" | "terrain.reference.lookup" => {
                r.list(a, rev, op == "terrain.reference.lookup")
            }
            "terrain.reference.simulate" => {
                r.check(a, rev)?;
                let title = field(a, "title", 20000)?;
                let ctx = &a["context"];
                if !ctx.is_null()
                    && ctx.as_object().is_none_or(|v| {
                        v.len() > 32
                            || v.iter().any(|(k, s)| {
                                k.trim().is_empty()
                                    || k.len() > 200
                                    || s.as_str().is_none_or(|s| s.encode_utf16().count() > 2000)
                            })
                    })
                {
                    return Err(BAD);
                }
                let m = decision(&r.draft, title, ctx, None)?;
                Ok(
                    json!({"title":title,"match":m,"highlights":highlights(title,&m),"draftVersion":r.version}),
                )
            }
            "terrain.reference.preview" => self.prepare_reference(a, rev),
            "terrain.reference.previewPage" | "terrain.reference.apply" => {
                let p = r
                    .preview
                    .as_ref()
                    .filter(|p| {
                        p.revision == rev
                            && a["token"] == p.token
                            && p.started.elapsed() < Duration::from_secs(600)
                    })
                    .ok_or(STALE)?;
                if op == "terrain.reference.previewPage" {
                    return r.changes(a, self.table.rows().len());
                }
                if a["confirmed"] != true {
                    return Err("Confirmez l’application du référentiel.");
                }
                if !p.valid {
                    return Err(LIMITED);
                }
                let next = rev.checked_add(1).ok_or(BAD)?;
                self.terrain.detected = p.mapped.clone();
                r.saved = r.draft.clone();
                r.version += 1;
                r.preview = None;
                self.terrain.selection = None;
                r.state(next)
            }
            _ => r.change(op, a, rev),
        }
    }
    pub(in crate::ui::original) fn reference_map(&self, a: &Value, rev: u64) -> Local<Value> {
        let r = &self.terrain.reference;
        r.check(a, rev)?;
        let mut ask = a.clone();
        ask["referenceDraft"] = json!(false);
        preview(false, &json!({"cities":r.draft}), &ask)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn csv_review_preserves_parent_and_never_changes_the_saved_reference() {
        let mut d = init();
        let a = json!({"revision":4,"draftVersion":1});
        let before = d.terrain.reference.saved.clone();
        let id = before["sites"][0]["id"].as_str().unwrap();
        let data = format!("Type;Id;Nom;Alias\r\nSite;{id};Centre local;Nord | Sud\r\n");
        let p = d
            .import_reference(&a, 4, "test.csv", data.as_bytes())
            .unwrap();
        assert_eq!(p["modifications"], 1);
        assert!(
            d.references("terrain.reference.importApply", &p, 4)
                .is_err()
        );
        let approved = json!({"token":p["token"],"confirmed":true});
        assert!(
            d.references("terrain.reference.importApply", &approved, 5)
                .is_err()
        );
        d.references("terrain.reference.importApply", &approved, 4)
            .unwrap();
        assert!(
            d.references("terrain.reference.importApply", &approved, 4)
                .is_err()
        );
        assert_eq!(
            d.terrain.reference.draft["sites"][0]["cityId"],
            before["sites"][0]["cityId"]
        );
        assert_eq!(d.terrain.reference.saved, before);
    }
    fn init() -> Demo {
        Demo::at(
            Value::Null,
            super::super::super::time("01/03/2024 16:00").unwrap(),
        )
        .unwrap()
    }
    fn call(d: &mut Demo, n: &str, mut a: Value) -> Local<Value> {
        let op = format!("terrain.reference.{n}");
        assert!(OPS.contains(&op.as_str()));
        a["revision"] = json!(7);
        a["draftVersion"] = json!(d.terrain.reference.version);
        d.references(&op, &a, 7)
    }
    #[test]
    fn original_reference_preview_bound_to_draft_and_revision() {
        let mut d = init();
        let before = d.table.rows().to_vec();
        let first = call(&mut d, "preview", json!({})).unwrap();
        assert_eq!(first["changedRows"], 0);
        let city = Location::site(0).city_id();
        let promoted=call(&mut d,"promote",json!({"cityId":city,"term":"Imprimante","requiredContext":"réseau","contextColumn":"Domaine"})).unwrap();
        assert_eq!(promoted["dirty"], true);
        assert!(
            call(
                &mut d,
                "apply",
                json!({"confirmed":true,"token":first["token"]})
            )
            .is_err()
        );
        let matched = call(
            &mut d,
            "simulate",
            json!({"title":"🖨 Imprimante","context":{"Domaine":"Réseau"}}),
        )
        .unwrap();
        assert_eq!(matched["match"]["cityId"], city);
        assert_eq!(matched["highlights"][0]["start"], 3);
        assert_eq!(
            call(&mut d, "simulate", json!({"title":"Imprimante"})).unwrap()["match"]["state"],
            1
        );
        call(&mut d,"configure",json!({"enabled":true,"locationColumn":"Lieu","titleColumn":"Titre","sourcePriority":["manual","title","site","location"]})).unwrap();
        call(&mut d, "promote", json!({"cityId":city,"term":"Connexion"})).unwrap();
        let p = call(&mut d, "preview", json!({})).unwrap();
        assert_eq!(p["changedRows"], 10);
        let req = json!({"token":p["token"],"confirmed":true});
        assert_eq!(
            call(
                &mut d,
                "previewPage",
                json!({"token":p["token"],"offset":1,"limit":2})
            )
            .unwrap()["items"]
                .as_array()
                .unwrap()
                .len(),
            2
        );
        assert!(d.references("terrain.reference.apply", &req, 8).is_err());
        assert!(call(&mut d, "apply", json!({"token":p["token"]})).is_err());
        assert_eq!(call(&mut d, "apply", req.clone()).unwrap()["dirty"], false);
        assert_eq!(
            d.terrain.label(&d.table.rows()[1]).unwrap(),
            "Ville exemple A"
        );
        assert!(call(&mut d, "apply", req).is_err());
        assert_eq!(before, d.table.rows());
    }
    #[test]
    fn original_reference_links_review_and_reset() {
        let mut d = init();
        let id = Location::site(0).city_id();
        assert!(call(&mut d, "delete", json!({"kind":"city","id":id})).is_err());
        let s = call(
            &mut d,
            "list",
            json!({"kind":"site","search":"ville exemple a"}),
        )
        .unwrap();
        assert_eq!(s["total"], 1);
        let site = &s["items"][0]["id"];
        let mut entry =
            call(&mut d, "detail", json!({"kind":"site","id":site})).unwrap()["entry"].clone();
        entry["name"] = json!("Bureau de test");
        call(&mut d, "upsert", json!({"kind":"site","entry":entry})).unwrap();
        let p = call(&mut d, "preview", json!({})).unwrap();
        assert!(
            call(
                &mut d,
                "apply",
                json!({"token":p["token"],"confirmed":true})
            )
            .is_err()
        );
        assert_eq!(call(&mut d, "reset", json!({})).unwrap()["dirty"], false);
        d.correct(
            "terrain.review.correct",
            &json!({"revision":7,"row":0,"siteId":site,"reason":"Visite déplacée"}),
            7,
        )
        .unwrap();
        let list = d
            .references(
                "terrain.review.list",
                &json!({"revision":8,"filter":"manual"}),
                8,
            )
            .unwrap();
        assert_eq!(list["summary"]["manualCount"], 1);
        assert_eq!(list["items"][0]["siteName"], "Site exemple A");
        let detail = d
            .references("terrain.review.detail", &json!({"revision":8,"row":0}), 8)
            .unwrap();
        assert_eq!(detail["fields"][19]["value"], "Site exemple B");
        assert_eq!(detail["correction"]["reason"], "Visite déplacée");
    }
}
