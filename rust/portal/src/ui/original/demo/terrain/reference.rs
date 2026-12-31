//! Exercise reference. Editing is isolated from saved decisions until a
//! versioned, explicitly confirmed preview has been applied.
use super::*;
use tours::page;
pub(in crate::ui::original) mod detect;
pub(in crate::ui::original) mod merge;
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
pub(in crate::ui::original) const CSV_COLUMNS: [&str; 21] = [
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
    version: u64,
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
const LINKED_SITES: &str =
    "Déplacez ou retirez les sites rattachés avant de supprimer cette ville.";
const LINKED_BUILDINGS: &str =
    "Déplacez ou retirez les bâtiments rattachés avant de supprimer ce site.";
const GONE: &str = "La référence à retirer n’existe plus.";
const CONTEXT: &str = "Le test accepte 32 colonnes de contexte de 2 000 caractères au maximum.";
const STATES: [&str; 5] = [
    "Matched",
    "Unmatched",
    "Ambiguous",
    "TitleUnavailable",
    "SiteOnly",
];
const SOURCES: [(&str, &str); 6] = [
    ("manual", "correction locale"),
    ("location", "champ GLPI"),
    ("site", "site dans le titre"),
    ("title", "ville dans le titre"),
    ("building", "bâtiment dans le titre"),
    ("combined", "titre complet"),
];
/// CityText.ValidText: 120 UTF-16 units and no control character.
fn short<'a>(v: &'a Value, k: &str) -> Local<&'a str> {
    let s = field(v, k, 120).map_err(|_| INVALID)?;
    if s.chars().any(char::is_control) {
        return Err(INVALID);
    }
    Ok(s)
}
/// CityText.ValidTerms: 12 terms at most, each one holding a word.
fn terms<'a>(v: &'a Value, k: &str) -> Local<Vec<&'a str>> {
    let list = strings(v, k)?;
    if list.len() > 12
        || list
            .iter()
            .any(|s| s.encode_utf16().count() > 120 || detect::tokens(s).is_empty())
    {
        return Err(INVALID);
    }
    Ok(list)
}
fn check_rule(v: &Value, ids: &mut BTreeSet<String>) -> Local<()> {
    let id = field(v, "id", 40).map_err(|_| INVALID)?;
    if !crate::analytics::guid(id) || !ids.insert(id.to_lowercase()) {
        return Err(INVALID);
    }
    if detect::tokens(&required(v, "term", 120)?).is_empty() {
        return Err(INVALID);
    }
    short(v, "contextColumn")?;
    if !field(v, "titlePattern", 512)?.is_empty() {
        return Err("Les expressions régulières ne sont pas prises en charge dans cet exercice.");
    }
    terms(v, "requiredTerms")?;
    terms(v, "excludedTerms")?;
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
/// The limits of CitySettings.Validate, without repairing the entry.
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
            if detect::tokens(short(x, "name")?).is_empty() {
                return Err(INVALID);
            }
            terms(x, "aliases")?;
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
                    for key in ["postalCode", "region", "department", "sector"] {
                        short(x, key)?;
                    }
                    let path = field(x, "territoryPath", 1500).map_err(|_| INVALID)?;
                    if path.split('/').count() > 12
                        || path.split('/').any(|part| {
                            part.trim().encode_utf16().count() > 120
                                || part.chars().any(char::is_control)
                        })
                    {
                        return Err(INVALID);
                    }
                    terms(x, "excludedTerms")?;
                    let rules = rows(x, "rules")?;
                    if rules.len() > 16 {
                        return Err(INVALID);
                    }
                    let mut rule_ids = BTreeSet::new();
                    for rule in rules {
                        check_rule(rule, &mut rule_ids)?;
                    }
                }
                "sites" => {
                    if x["cityId"] != "" {
                        entry(data, "cities", &x["cityId"])?;
                    }
                    for key in ["address", "contact", "equipment"] {
                        short(x, key)?;
                    }
                    if !rows(x, "openings")?.is_empty() || !strings(x, "closedDates")?.is_empty() {
                        return Err(
                            "Les horaires d’ouverture personnalisés ne sont pas disponibles en simulation.",
                        );
                    }
                }
                _ => {
                    entry(data, "sites", &x["siteId"])?;
                    short(x, "floor")?;
                }
            }
        }
    }
    let c = &data["configuration"];
    short(c, "titleColumn")?;
    short(c, "locationColumn")?;
    let p = strings(c, "sourcePriority")?;
    if !c["enabled"].is_boolean()
        || !(1..=6).contains(&p.len())
        || p.iter().collect::<BTreeSet<_>>().len() != p.len()
        || p.iter().any(|key| !SOURCES.iter().any(|s| s.0 == *key))
    {
        return Err(INVALID);
    }
    Ok(())
}
/// CityDetectionReview.Promote on a copy of the draft.
fn promote(draft: &Value, a: &Value, id: String) -> Local<Value> {
    let term = required(a, "term", 120)?;
    let context = field(a, "requiredContext", 120)?.trim();
    let column = field(a, "contextColumn", 120)?.trim();
    let mut next = draft.clone();
    let city = next["cities"]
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
    rules.push(json!({"id":id,"term":term,"requiredTerms":if context.is_empty(){vec![]}else{vec![context]},"excludedTerms":[],"priority":0,"position":"any","tokenPosition":0,"contextColumn":column,"titlePattern":""}));
    Ok(next)
}
/// The lines of the C# export, in the order of the draft.
pub(in crate::ui::original) fn table(draft: &Value) -> Local<Vec<Vec<String>>> {
    let mut data = vec![];
    for (k, name) in [
        ("cities", "Ville"),
        ("sites", "Site"),
        ("buildings", "Bâtiment"),
    ] {
        for v in rows(draft, k)? {
            let mut row = vec![String::new(); CSV_COLUMNS.len()];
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
                        other if i == 13 && other.is_array() => merge::rules_out(other)?,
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
    Ok(data)
}
/// CityDetectionService.Enrich for one line. An explicit local correction is
/// kept whatever the configured order; then the first source that recognises
/// a place, or hesitates between several, stops the search.
pub(in crate::ui::original) fn decision(
    data: &Value,
    matcher: &detect::Matcher<'_>,
    title: &str,
    ctx: &Value,
    manual: Option<Location>,
) -> Local<Value> {
    if let Some(l) = manual {
        return Ok(matched(l, true));
    }
    let config = &data["configuration"];
    if config["enabled"] != true {
        return Ok(detect::blank(3, "Détection désactivée dans le brouillon."));
    }
    let mut found = detect::blank(
        3,
        "Aucune source de localisation configurée n’a fourni de lieu.",
    );
    for source in strings(config, "sourcePriority")? {
        if source == "manual" {
            continue;
        }
        let value = if source == "location" {
            let column = field(config, "locationColumn", 120)?;
            if column.is_empty() {
                ""
            } else {
                ctx[column].as_str().unwrap_or("")
            }
        } else {
            title
        };
        if value.trim().is_empty() {
            continue;
        }
        let kind = if source == "location" {
            "combined"
        } else {
            source
        };
        found = matcher.find(value, ctx, kind)?;
        let label = SOURCES
            .iter()
            .find(|s| s.0 == source)
            .map_or("titre complet", |s| s.1);
        let explanation = format!(
            "Source « {label} » : {}",
            found["explanation"].as_str().unwrap_or("")
        );
        found["explanation"] = json!(explanation);
        if matches!(found["state"].as_u64(), Some(0 | 2 | 4)) {
            break;
        }
    }
    Ok(found)
}
fn matched(l: Location, manual: bool) -> Value {
    let term = l.label();
    let explanation = if manual {
        "Correction locale appliquée."
    } else {
        "Lieu reconnu dans le référentiel local."
    };
    json!({"cityName":l.city(),"cityId":l.city_id(),"siteId":if l.city_only{String::new()}else{l.site_id()},"siteName":l.name(),"buildingId":"","buildingName":"","isOverride":manual,"state":0,"confidence":"Lieu reconnu","explanation":explanation,"evidence":[{"cityName":l.city(),"siteName":l.name(),"term":term,"decision":"Retenue","explanation":explanation}]})
}

impl Reference {
    fn state(&self, rev: u64) -> Local<Value> {
        let sites = rows(&self.draft, "sites")?;
        let mut warnings = vec![LIMITED.to_owned()];
        warnings.extend(detect::inspect(&self.draft)?);
        warnings.truncate(100);
        Ok(
            json!({"revision":rev,"draftVersion":self.version,"dirty":self.draft!=self.saved,"conflicted":false,"cities":rows(&self.draft,"cities")?.len(),"sites":sites.len(),"buildings":rows(&self.draft,"buildings")?.len(),"sitesWithoutCity":sites.iter().filter(|s|s["cityId"]=="").count(),"configuration":self.draft["configuration"],"warnings":warnings,"sourceLoaded":true,"historical":false,"preservedObservation":false,"observationKind":"simulation","target":"simulation"}),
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
                // An absent flag keeps the detection enabled, as in the reference.
                let enabled = a
                    .get("enabled")
                    .filter(|v| !v.is_null())
                    .cloned()
                    .unwrap_or(json!(true));
                draft["configuration"] = json!({"enabled":enabled,"locationColumn":field(a,"locationColumn",120)?,"titleColumn":field(a,"titleColumn",120)?,"sourcePriority":a["sourcePriority"]})
            }
            "terrain.reference.promote" => draft = promote(&draft, a, team::guid()?)?,
            "terrain.reference.upsert" => {
                let mut e = a["entry"].clone();
                if !e.is_object() || e.to_string().len() > 128 * 1024 {
                    return Err(INVALID);
                }
                // The editor sends a new entry without identifier.
                if e["id"].is_null() || e["id"] == "" {
                    e["id"] = json!(team::guid()?)
                }
                let items = draft[kind(a)?].as_array_mut().ok_or(INVALID)?;
                if let Some(row) = items.iter_mut().find(|r| r["id"] == e["id"]) {
                    *row = e
                } else {
                    items.push(e)
                }
            }
            "terrain.reference.delete" => {
                let k = kind(a)?;
                let id = &a["id"];
                // Linked references are never silently removed with their parent.
                if k == "cities" && rows(&draft, "sites")?.iter().any(|s| s["cityId"] == *id) {
                    return Err(LINKED_SITES);
                }
                if k == "sites"
                    && rows(&draft, "buildings")?
                        .iter()
                        .any(|b| b["siteId"] == *id)
                {
                    return Err(LINKED_BUILDINGS);
                }
                let items = draft[k].as_array_mut().ok_or(INVALID)?;
                let i = items.iter().position(|v| v["id"] == *id).ok_or(GONE)?;
                items.remove(i);
            }
            _ => return Err(BAD),
        }
        validate(&draft)?;
        self.preview = None;
        self.import = None;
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
            let hierarchy;
            let parent = match k {
                "cities" => {
                    let path = field(row, "territoryPath", 1500)?;
                    if path.is_empty() {
                        hierarchy = ["region", "department", "sector"]
                            .iter()
                            .filter_map(|key| row[*key].as_str())
                            .filter(|s| !s.is_empty())
                            .collect::<Vec<_>>()
                            .join(" / ");
                        hierarchy.as_str()
                    } else {
                        path
                    }
                }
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
        v["revision"] = json!(p.revision);
        v["draftVersion"] = json!(p.version);
        v["observationKind"] = json!("simulation");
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
                    json!({"revision":rev,"row":i,"id":row[0],"title":row[1],"titleTruncated":false,"match":m,"highlights":detect::highlights(&row[1],&m),"correction":correction,"fields":fields}),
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
        let (changes, mapped, valid, version) = {
            let r = &self.terrain.reference;
            r.check(a, rev)?;
            validate(&r.draft)?;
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
            let matcher = detect::Matcher::new(&r.draft)?;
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
                let proposed = decision(&r.draft, &matcher, &row[1], &ctx, manual)?;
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
                    let state = proposed["state"]
                        .as_u64()
                        .and_then(|n| STATES.get(n as usize))
                        .copied()
                        .unwrap_or(STATES[1]);
                    changes.push(json!({"rowIndex":i,"before":current.label(),"after":after,"stateBefore":STATES[0],"stateAfter":state,"explanation":proposed["explanation"]}));
                }
            }
            (changes, mapped, valid, r.version)
        };
        let preview = Preview {
            token: team::guid()?,
            revision: rev,
            version,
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
        glpi_pilot::copies::lists::List::from_snapshot(
            CSV_COLUMNS.map(String::from).to_vec(),
            table(&r.draft)?,
        )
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
        // The comparison works on a copy: the draft only changes once confirmed.
        let (next, changes) = merge::merge(&r.draft, &csv.headers, csv.rows(), &mut team::guid)?;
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
                                    || k.encode_utf16().count() > 120
                                    || k.chars().any(char::is_control)
                                    || s.as_str().is_none_or(|s| s.encode_utf16().count() > 2000)
                            })
                    })
                {
                    return Err(CONTEXT);
                }
                // The test reads the whole title, whatever the configured order.
                let m = detect::explain(&r.draft, title, ctx)?;
                Ok(
                    json!({"title":title,"match":m,"highlights":detect::highlights(title,&m),"draftVersion":r.version}),
                )
            }
            "terrain.reference.preview" => self.prepare_reference(a, rev),
            "terrain.reference.previewPage" | "terrain.reference.apply" => {
                let p = r
                    .preview
                    .as_ref()
                    .filter(|p| {
                        p.revision == rev
                            && p.version == r.version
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
        // Without its context column the rule stays undecided, as in the reference.
        assert_eq!(
            call(&mut d, "simulate", json!({"title":"Imprimante"})).unwrap()["match"]["state"],
            2
        );
        assert_eq!(call(&mut d, "reset", json!({})).unwrap()["dirty"], false);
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
    fn sample() -> Value {
        serde_json::from_str(include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/terrain.json"
        )))
        .unwrap()
    }
    fn read(draft: &Value, text: &str) -> Local<(Value, Vec<Value>)> {
        let csv = glpi_pilot::copies::lists::List::csv(text)?;
        // Every line of the sample names its identifier or an existing place.
        merge::merge(draft, &csv.headers, csv.rows(), &mut || -> Local<String> {
            Err(INVALID)
        })
    }
    fn same_lines(draft: &Value, expected: &Value, text: &str) {
        let got = table(draft).unwrap();
        let want = expected.as_array().unwrap();
        assert_eq!(got.len(), want.len(), "{text}");
        for w in want {
            let g = got
                .iter()
                .find(|g| w[0] == g[0].as_str() && w[1] == g[1].as_str())
                .unwrap_or_else(|| panic!("{text} {}", w[1]));
            for i in 2..CSV_COLUMNS.len() {
                let (a, b) = (g[i].as_str(), w[i].as_str().unwrap());
                let parse = |s: &str| serde_json::from_str::<Value>(s).unwrap();
                match i {
                    10 | 11 => {
                        assert_eq!(a.parse::<f64>().ok(), b.parse::<f64>().ok(), "{text} {i}")
                    }
                    13 if !b.is_empty() => assert_eq!(parse(a), parse(b), "{text}"),
                    _ => assert_eq!(a, b, "{text} colonne {}", CSV_COLUMNS[i]),
                }
            }
        }
    }
    #[test]
    fn csv_sequences_promotion_and_detection_follow_the_reference_sample() {
        let f = sample();
        let mut draft = json!({"cities":[],"sites":[],"buildings":[],"configuration":initial()["configuration"]});
        let cases = f["cases"].as_array().unwrap();
        assert_eq!(cases.len(), 20);
        for case in cases {
            let text = case["input"].as_str().unwrap();
            let result = read(&draft, text);
            if case["changes"].is_null() {
                assert!(result.is_err(), "{text}");
            } else {
                let (next, changes) = result.unwrap_or_else(|e| panic!("{text} {e}"));
                let got = changes
                    .iter()
                    .map(|c| json!([c["kind"], c["type"], c["id"], c["name"]]))
                    .collect::<Vec<_>>();
                assert_eq!(case["changes"], json!(got), "{text}");
                draft = next;
            }
            // A refused file leaves every line of the previous state.
            same_lines(&draft, &case["rows"], text);
        }
        let a = json!({"cityId":"1".repeat(32),"term":"Entrepôt","requiredContext":"Informatique"});
        let promoted = promote(&draft, &a, "6".repeat(32)).unwrap();
        validate(&promoted).unwrap();
        same_lines(&promoted, &f["promoted"], "promotion");
        let names = f["detection"].as_array().unwrap();
        assert_eq!(names.len(), 16);
        for item in names {
            let title = item["title"].as_str().unwrap();
            let m = detect::explain(&promoted, title, &Value::Null).unwrap();
            let state = STATES[m["state"].as_u64().unwrap() as usize];
            assert_eq!(
                item["expected"],
                json!([state, m["cityId"], m["siteId"], m["buildingId"]]),
                "{title}"
            );
        }
        // The exported lines come back unchanged, rules included.
        let headers = CSV_COLUMNS.map(String::from).to_vec();
        let lines = table(&promoted).unwrap();
        let (again, changes) =
            merge::merge(&promoted, &headers, &lines, &mut || -> Local<String> {
                Err(INVALID)
            })
            .unwrap();
        assert_eq!(again, promoted);
        assert!(changes.iter().all(|c| c["kind"] == "Identique"));
    }
    fn simulate(d: &mut Demo, title: &str, context: Value) -> Value {
        call(d, "simulate", json!({"title":title,"context":context})).unwrap()["match"].clone()
    }
    #[test]
    fn simulation_reads_whole_words_positions_and_unknown_contexts() {
        let mut d = init();
        let city = Location::site(0).city_id();
        let mut entry =
            call(&mut d, "detail", json!({"kind":"city","id":city})).unwrap()["entry"].clone();
        entry["rules"] = json!([
            {"id":"9".repeat(32),"term":"Réseau","requiredTerms":[],"excludedTerms":["Wi-Fi"],"contextColumn":"","priority":0,"position":"start","tokenPosition":0,"titlePattern":""},
            {"id":"8".repeat(32),"term":"Borne","requiredTerms":["accueil"],"excludedTerms":[],"contextColumn":"Domaine","priority":5,"position":"token","tokenPosition":2,"titlePattern":""}
        ]);
        call(&mut d, "upsert", json!({"kind":"city","entry":entry})).unwrap();
        // Accents, case and punctuation never hide a whole word at its position.
        let full = call(&mut d, "simulate", json!({"title":"« RESEAU » : coupure"})).unwrap();
        assert_eq!(full["match"]["state"], 0);
        assert_eq!(full["match"]["cityId"], city);
        assert_eq!(full["match"]["confidence"], "contexte");
        assert_eq!(full["highlights"], json!([{"start":2,"length":6}]));
        let late = simulate(&mut d, "Coupure réseau", Value::Null);
        assert_eq!(late["state"], 1);
        assert_eq!(late["evidence"][0]["decision"], "Écartée");
        assert_eq!(
            simulate(&mut d, "Réseau wi fi instable", Value::Null)["state"],
            1
        );
        let part = simulate(&mut d, "Réseaux en panne", Value::Null);
        assert_eq!(part["state"], 1);
        assert_eq!(part["evidence"], json!([]));
        let context = json!({"Domaine":"Accueil du public"});
        let second = simulate(&mut d, "Nouvelle borne", context.clone());
        assert_eq!(second["state"], 0);
        assert_eq!(second["evidence"][0]["priority"], 5);
        assert_eq!(simulate(&mut d, "Borne nouvelle", context)["state"], 1);
        // A missing context neither accepts nor refuses: no city is attributed.
        let unknown = simulate(&mut d, "Nouvelle borne", Value::Null);
        assert_eq!(unknown["state"], 2);
        assert_eq!(unknown["cityId"], "");
        assert_eq!(unknown["evidence"][0]["decision"], "Indéterminée");
        let named = simulate(&mut d, "Ville exemple A", Value::Null);
        assert_eq!(
            [&named["state"], &named["confidence"], &named["siteId"]],
            [&json!(0), &json!("nom"), &json!("")]
        );
        let two = simulate(&mut d, "Site exemple B et Ville exemple A", Value::Null);
        assert_eq!(two["state"], 2);
        assert_eq!(two["candidateIds"].as_array().unwrap().len(), 2);
        assert_eq!(simulate(&mut d, "  ", Value::Null)["state"], 3);
        let long = json!({"x".repeat(121):"valeur"});
        assert_eq!(
            call(&mut d, "simulate", json!({"title":"Borne","context":long})).unwrap_err(),
            CONTEXT
        );
    }
    #[test]
    fn preview_keeps_a_local_correction_outside_the_configured_sources() {
        let mut d = init();
        let site = Location::site(0).site_id();
        assert_eq!(d.table.rows()[0][19], "Site exemple B");
        d.correct(
            "terrain.review.correct",
            &json!({"revision":7,"row":0,"siteId":site,"reason":"Visite déplacée"}),
            7,
        )
        .unwrap();
        call(
            &mut d,
            "configure",
            json!({"locationColumn":"Lieu","titleColumn":"Titre","sourcePriority":["location"]}),
        )
        .unwrap();
        assert_eq!(d.terrain.reference.draft["configuration"]["enabled"], true);
        let p = call(&mut d, "preview", json!({})).unwrap();
        assert_eq!(p["changedRows"], 0);
        assert_eq!(p["draftVersion"], d.terrain.reference.version);
        call(
            &mut d,
            "apply",
            json!({"token":p["token"],"confirmed":true}),
        )
        .unwrap();
        assert_eq!(
            d.terrain.label(&d.table.rows()[0]).unwrap(),
            "Site exemple A"
        );
        assert_eq!(d.terrain.changes.len(), 1);
        assert_eq!(d.table.rows()[0][19], "Site exemple B");
    }
    #[test]
    fn preview_leaves_unknown_contexts_to_review_and_refuses_their_application() {
        let mut d = init();
        let city = Location::site(0).city_id();
        call(&mut d,"promote",json!({"cityId":city,"term":"Imprimante","requiredContext":"réseau","contextColumn":" Domaine "})).unwrap();
        assert_eq!(
            d.terrain.reference.draft["cities"][0]["rules"][0]["contextColumn"],
            "Domaine"
        );
        call(&mut d,"configure",json!({"enabled":true,"locationColumn":"Lieu","titleColumn":"Titre","sourcePriority":["manual","title","site","location"]})).unwrap();
        let p = call(&mut d, "preview", json!({})).unwrap();
        // The simulated list has no « Domaine » column: ten titles stay undecided.
        assert_eq!(p["changedRows"], 10);
        assert_eq!(p["items"][0]["rowIndex"], 0);
        assert_eq!(p["items"][0]["after"], "À vérifier");
        assert_eq!(p["items"][0]["stateBefore"], "Matched");
        assert_eq!(p["items"][0]["stateAfter"], "Ambiguous");
        let saved = d.terrain.reference.saved.clone();
        assert_eq!(
            call(
                &mut d,
                "apply",
                json!({"token":p["token"],"confirmed":true})
            )
            .unwrap_err(),
            LIMITED
        );
        assert_eq!(d.terrain.reference.saved, saved);
        assert!(d.terrain.detected.is_empty());
        assert_eq!(call(&mut d, "state", json!({})).unwrap()["dirty"], true);
    }
    #[test]
    fn csv_completion_keeps_known_values_and_stale_comparisons_are_refused() {
        let mut d = init();
        let before = d.terrain.reference.draft.clone();
        let id = before["sites"][0]["id"].as_str().unwrap();
        let import = |d: &mut Demo, data: &str| {
            let a = json!({"revision":7,"draftVersion":d.terrain.reference.version});
            d.import_reference(&a, 7, "fictif.csv", data.as_bytes())
        };
        let data = format!(
            "Type;Id;Nom;Adresse;Alias;Matériel;Fusion\r\nSite;{id};Autre nom;Rue remplacée;Accueil;Postes;Compléter\r\n"
        );
        let p = import(&mut d, &data).unwrap();
        assert_eq!(p["modifications"], 1);
        assert_eq!(p["items"][0]["id"], id);
        assert_eq!(d.terrain.reference.draft, before);
        let approved = json!({"token":p["token"],"confirmed":true});
        d.references("terrain.reference.importApply", &approved, 7)
            .unwrap();
        let site = &d.terrain.reference.draft["sites"][0];
        for k in ["id", "name", "cityId", "address", "latitude", "longitude"] {
            assert_eq!(site[k], before["sites"][0][k], "{k}");
        }
        assert_eq!(site["aliases"], json!(["Accueil"]));
        assert_eq!(site["equipment"], "Postes");
        // Without Fusion the same line replaces the name and the address.
        let replaced = import(&mut d, &data.replace(";Compléter", ";")).unwrap();
        assert_eq!(replaced["modifications"], 1);
        call(&mut d, "reset", json!({})).unwrap();
        let old = json!({"token":replaced["token"],"confirmed":true});
        assert!(
            d.references("terrain.reference.importApply", &old, 7)
                .is_err()
        );
        assert!(
            d.references("terrain.reference.importPage", &old, 7)
                .is_err()
        );
        assert_eq!(d.terrain.reference.draft, before);
        for refused in [
            "Type;Nom;VilleId\r\nSite;Nouveau lieu;Ville absente\r\n",
            "Type;Nom;SiteId\r\nBâtiment;Salle fictive;Site absent\r\n",
            "Type;Nom;Fusion\r\nVille;Ville exemple A;Effacer\r\n",
            "Type;Nom\r\nVille;Ville exemple A\r\nVille;ville exemple a\r\n",
        ] {
            assert!(import(&mut d, refused).is_err(), "{refused}");
            assert_eq!(d.terrain.reference.draft, before);
        }
        // Parents are named by identifier or by name, whatever the line order.
        let p = import(
            &mut d,
            "Type;Nom;VilleId;SiteId\r\nBâtiment;Salle fictive;;nouveau lieu\r\nSite;Nouveau lieu;ville exemple b;\r\n",
        )
        .unwrap();
        assert_eq!(p["additions"], 2);
        assert_eq!(p["items"][0]["type"], "Site");
        assert_eq!(p["items"][1]["type"], "Bâtiment");
        let approved = json!({"token":p["token"],"confirmed":true});
        d.references("terrain.reference.importApply", &approved, 7)
            .unwrap();
        let draft = &d.terrain.reference.draft;
        assert_eq!(draft["sites"][4]["cityId"], Location::site(1).city_id());
        assert_eq!(draft["buildings"][0]["siteId"], draft["sites"][4]["id"]);
        assert_eq!(draft["sites"][4]["id"], p["items"][0]["id"]);
        assert_eq!(d.terrain.reference.saved, before);
    }
    #[test]
    fn editor_entries_receive_an_identifier_and_the_reference_limits() {
        let mut d = init();
        let site = Location::site(0).site_id();
        let s = call(&mut d,"upsert",json!({"kind":"building","entry":{"id":"","siteId":site,"name":"Bâtiment fictif","aliases":["Bloc Z"]}})).unwrap();
        assert_eq!(s["buildings"], 1);
        let id = d.terrain.reference.draft["buildings"][0]["id"].clone();
        assert!(crate::analytics::guid(id.as_str().unwrap()));
        let found = simulate(&mut d, "Panne au bloc-z", Value::Null);
        assert_eq!(found["state"], 0);
        assert_eq!(found["buildingId"], id);
        assert_eq!(found["siteId"], site);
        assert_eq!(
            call(&mut d, "delete", json!({"kind":"site","id":site})).unwrap_err(),
            LINKED_BUILDINGS
        );
        assert_eq!(
            call(
                &mut d,
                "delete",
                json!({"kind":"city","id":Location::site(0).city_id()})
            )
            .unwrap_err(),
            LINKED_SITES
        );
        assert_eq!(
            call(
                &mut d,
                "delete",
                json!({"kind":"building","id":"7".repeat(32)})
            )
            .unwrap_err(),
            GONE
        );
        let version = d.terrain.reference.version;
        let draft = d.terrain.reference.draft.clone();
        let city = Location::site(1).city_id();
        let entry =
            call(&mut d, "detail", json!({"kind":"city","id":city})).unwrap()["entry"].clone();
        let rule = |i: usize| json!({"id":format!("{:032x}", 0xa000 + i),"term":format!("Terme {i}"),"requiredTerms":[],"excludedTerms":[],"contextColumn":"","priority":0,"position":"any","tokenPosition":0,"titlePattern":""});
        let mut many = entry.clone();
        many["aliases"] = json!((0..13).map(|i| format!("Variante {i}")).collect::<Vec<_>>());
        let mut ruled = entry.clone();
        ruled["rules"] = json!((0..17).map(rule).collect::<Vec<_>>());
        let mut twice = entry.clone();
        twice["rules"] = json!([rule(1), rule(1)]);
        let mut empty = entry.clone();
        empty["aliases"] = json!(["…"]);
        for refused in [many, ruled, twice, empty] {
            assert!(call(&mut d, "upsert", json!({"kind":"city","entry":refused})).is_err());
        }
        let config = |sources: Value| json!({"enabled":true,"locationColumn":"Lieu","titleColumn":"Titre","sourcePriority":sources});
        assert!(call(&mut d, "configure", config(json!(["manual", "regex"]))).is_err());
        assert!(call(&mut d, "configure", config(json!([]))).is_err());
        assert_eq!(d.terrain.reference.version, version);
        assert_eq!(d.terrain.reference.draft, draft);
        let mut ruled = entry.clone();
        ruled["rules"] = json!((0..16).map(rule).collect::<Vec<_>>());
        ruled["aliases"] = json!(["Ville exemple A"]);
        let state = call(&mut d, "upsert", json!({"kind":"city","entry":ruled})).unwrap();
        // A term shared by two cities is announced and never decided silently.
        assert_eq!(state["warnings"].as_array().unwrap().len(), 2);
        assert_eq!(
            state["warnings"][1],
            "Terme partagé « Ville exemple A » : Ville exemple A, Ville exemple B. Vérifiez les contextes et priorités."
        );
        assert_eq!(simulate(&mut d, "Ville exemple A", Value::Null)["state"], 2);
        call(&mut d, "configure", config(json!(["manual", "combined"]))).unwrap();
        let p = call(&mut d, "preview", json!({})).unwrap();
        assert_eq!(p["changedRows"], 0);
    }
}
