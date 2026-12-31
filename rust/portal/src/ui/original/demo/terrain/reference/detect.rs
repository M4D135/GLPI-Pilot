//! Whole-word location detection on the reference draft, after
//! CityDetectionService.MatchTitle of the C# 6.4 reference. Words ignore case
//! and accents; punctuation, apostrophes and hyphens are boundaries. Regular
//! expressions stay refused by the draft validation.
use super::*;

const OUTSIDE: &str = "Le terme est présent hors de la position demandée dans le titre.";
const TOO_MANY: &str = "Un titre produit trop de correspondances de lieu pour être analysé. Réduisez les termes du dictionnaire.";
/// (start, length, pattern, accepted). `None` is an undetermined context.
type Hit = (usize, usize, usize, Option<bool>);

pub(super) fn tokens(text: &str) -> Vec<String> {
    glpi_pilot::context::plain(text)
        .split(|c: char| !c.is_alphanumeric())
        .filter(|w| !w.is_empty())
        .map(str::to_owned)
        .collect()
}
pub(super) fn key(text: &str) -> String {
    tokens(text).concat()
}
pub(in crate::ui::original) fn phrase(text: &str) -> String {
    tokens(text).join(" ")
}
fn has(words: &[String], term: &[String]) -> bool {
    !term.is_empty() && words.windows(term.len()).any(|w| w == term)
}
fn text<'a>(v: Option<&'a Value>, k: &str) -> &'a str {
    v.and_then(|x| x[k].as_str()).unwrap_or("")
}

// Only linear-time regular expressions are accepted for real records.
pub(in crate::ui::original) fn title_format(pattern: &str) -> Local<regex::Regex> {
    regex::RegexBuilder::new(pattern)
        .case_insensitive(true)
        .size_limit(256 * 1024)
        .dfa_size_limit(128 * 1024)
        .build()
        .map_err(|_| "Le format de titre de la règle est invalide.")
}

struct Pattern<'a> {
    words: Vec<String>,
    term: &'a str,
    city: Option<&'a Value>,
    site: Option<&'a Value>,
    building: Option<&'a Value>,
    rule: Option<&'a Value>,
    canonical: bool,
}
impl Pattern<'_> {
    fn priority(&self) -> u64 {
        self.rule.and_then(|r| r["priority"].as_u64()).unwrap_or(0)
    }
}
pub(in crate::ui::original) struct Matcher<'a> {
    data: &'a Value,
    patterns: Vec<Pattern<'a>>,
    index: BTreeMap<String, Vec<usize>>,
    formats: BTreeMap<&'a str, regex::Regex>,
}
/// A decision without any place, with the fields of a located one.
pub(super) fn blank(state: u8, explanation: &str) -> Value {
    json!({"state":state,"cityId":"","cityName":"","siteId":"","siteName":"","buildingId":"","buildingName":"","siteState":"unmatched","candidateIds":[],"isOverride":false,"confidence":"none","explanation":explanation,"evidence":[]})
}
/// CityDetectionService.ExplainTitle: the whole title, every kind of place.
pub(in crate::ui::original) fn explain(data: &Value, title: &str, ctx: &Value) -> Local<Value> {
    if data["configuration"]["enabled"] != true
        || rows(data, "cities")?.is_empty() && rows(data, "sites")?.is_empty()
    {
        return Ok(blank(1, "Le dictionnaire est désactivé ou vide."));
    }
    if title.trim().is_empty() {
        return Ok(blank(3, "Titre vide."));
    }
    Matcher::new(data)?.find(title, ctx, "combined")
}

impl<'a> Matcher<'a> {
    pub(in crate::ui::original) fn new(data: &'a Value) -> Local<Self> {
        let mut m = Self {
            data,
            patterns: vec![],
            index: BTreeMap::new(),
            formats: BTreeMap::new(),
        };
        for city in rows(data, "cities")? {
            let rules = rows(city, "rules")?;
            let contextual: BTreeSet<String> = rules
                .iter()
                .map(|r| phrase(r["term"].as_str().unwrap_or("")))
                .collect();
            let name = field(city, "name", 200)?;
            let mut seen = BTreeSet::new();
            for term in std::iter::once(name).chain(strings(city, "aliases")?) {
                if seen.insert(term.to_lowercase()) && !contextual.contains(&phrase(term)) {
                    m.add(Pattern {
                        words: tokens(term),
                        term,
                        city: Some(city),
                        site: None,
                        building: None,
                        rule: None,
                        canonical: term == name,
                    });
                }
            }
            for rule in rules {
                let term = field(rule, "term", 120)?;
                let pattern = field(rule, "titlePattern", 500)?;
                if !pattern.is_empty() && !m.formats.contains_key(pattern) {
                    if m.formats.len() >= 256 {
                        return Err("Trop de formats de titre distincts pour une même détection.");
                    }
                    m.formats.insert(pattern, title_format(pattern)?);
                }
                m.add(Pattern {
                    words: tokens(term),
                    term,
                    city: Some(city),
                    site: None,
                    building: None,
                    rule: Some(rule),
                    canonical: false,
                });
            }
        }
        for site in rows(data, "sites")? {
            let city = entry(data, "cities", &site["cityId"]).ok();
            m.place(site, city, site, None)?;
        }
        for building in rows(data, "buildings")? {
            let site = entry(data, "sites", &building["siteId"])?;
            let city = entry(data, "cities", &site["cityId"]).ok();
            m.place(building, city, site, Some(building))?;
        }
        Ok(m)
    }
    fn place(
        &mut self,
        named: &'a Value,
        city: Option<&'a Value>,
        site: &'a Value,
        building: Option<&'a Value>,
    ) -> Local<()> {
        let mut seen = BTreeSet::new();
        for term in std::iter::once(field(named, "name", 200)?).chain(strings(named, "aliases")?) {
            if seen.insert(term.to_lowercase()) {
                self.add(Pattern {
                    words: tokens(term),
                    term,
                    city,
                    site: Some(site),
                    building,
                    rule: None,
                    canonical: false,
                });
            }
        }
        Ok(())
    }
    fn add(&mut self, p: Pattern<'a>) {
        if let Some(first) = p.words.first() {
            self.index
                .entry(first.clone())
                .or_default()
                .push(self.patterns.len());
            self.patterns.push(p);
        }
    }
    fn accept(
        &self,
        p: &Pattern<'a>,
        words: &[String],
        ctx: &Value,
        title: &str,
    ) -> Local<(Option<bool>, String)> {
        if let Some(city) = p.city
            && strings(city, "excludedTerms")?
                .iter()
                .any(|t| has(words, &tokens(t)))
        {
            return Ok((
                Some(false),
                "Une exclusion de cette ville est présente dans le titre.".into(),
            ));
        }
        let Some(rule) = p.rule else {
            let detail = if p.site.is_some() {
                "Nom ou alias exact du site."
            } else if p.canonical {
                "Nom de ville exact."
            } else {
                "Alias par mots entiers."
            };
            return Ok((Some(true), detail.into()));
        };
        if let Some(format) = self.formats.get(text(Some(rule), "titlePattern")) {
            if title.encode_utf16().count() > 20_000 {
                return Ok((
                    None,
                    "Titre trop long pour vérifier son format ; aucune attribution automatique."
                        .into(),
                ));
            }
            if !format.is_match(title) {
                return Ok((
                    Some(false),
                    "Le titre ne correspond pas au format déclaré.".into(),
                ));
            }
        }
        let column = field(rule, "contextColumn", 120)?;
        let other;
        let context: &[String] = if column.is_empty() {
            words
        } else {
            // An absent or empty context never accepts nor refuses the term.
            let Some(value) = ctx[column].as_str().filter(|s| !s.trim().is_empty()) else {
                return Ok((
                    None,
                    format!("Contexte absent, vide ou ambigu : colonne « {column} »."),
                ));
            };
            other = tokens(value);
            &other
        };
        if strings(rule, "excludedTerms")?
            .iter()
            .any(|t| has(context, &tokens(t)))
        {
            return Ok((
                Some(false),
                "Un terme exclu par la règle est présent dans le contexte.".into(),
            ));
        }
        let missing: Vec<&str> = strings(rule, "requiredTerms")?
            .into_iter()
            .filter(|t| !has(context, &tokens(t)))
            .collect();
        if !missing.is_empty() {
            return Ok((
                Some(false),
                format!("Contexte requis absent : {}", missing.join(" ; ")),
            ));
        }
        Ok((
            Some(true),
            format!(
                "Tous les contextes requis sont présents, aucune exclusion ; priorité {}.",
                p.priority()
            ),
        ))
    }
    fn building(&self, hits: &[Hit], site: &Value) -> Option<&'a Value> {
        let mut list: Vec<&'a Value> = vec![];
        for hit in hits {
            if hit.3 == Some(true)
                && let Some(b) = self.patterns[hit.2].building
                && b["siteId"] == site["id"]
                && !list.iter().any(|x| x["id"] == b["id"])
            {
                list.push(b)
            }
        }
        if list.len() == 1 { Some(list[0]) } else { None }
    }
    /// `kind` restricts the patterns: "title" to cities, "site" to sites,
    /// "building" to buildings; any other value keeps them all.
    pub(super) fn find(&self, title: &str, ctx: &Value, kind: &str) -> Local<Value> {
        let words = tokens(title);
        let mut proofs: BTreeMap<usize, (Option<bool>, String)> = BTreeMap::new();
        let mut hits: Vec<Hit> = vec![];
        for start in 0..words.len() {
            let Some(list) = self.index.get(&words[start]) else {
                continue;
            };
            for &pi in list {
                let p = &self.patterns[pi];
                let len = p.words.len();
                if start + len > words.len() || words[start..start + len] != p.words[..] {
                    continue;
                }
                if kind == "title" && p.site.is_some()
                    || kind == "site" && (p.site.is_none() || p.building.is_some())
                    || kind == "building" && p.building.is_none()
                {
                    continue;
                }
                if proofs.get(&pi).is_none_or(|v| v.1 == OUTSIDE) {
                    let proof = self.accept(p, &words, ctx, title)?;
                    proofs.insert(pi, proof);
                }
                let accepted = proofs.get(&pi).and_then(|v| v.0);
                let placed = p.rule.is_none_or(|r| match r["position"].as_str() {
                    Some("start") => start == 0,
                    Some("end") => start + len == words.len(),
                    Some("token") => r["tokenPosition"].as_u64() == Some(start as u64 + 1),
                    _ => true,
                });
                if accepted != Some(false) && placed {
                    hits.push((start, len, pi, accepted));
                } else if !placed && !hits.iter().any(|h| h.2 == pi) {
                    proofs.insert(pi, (Some(false), OUTSIDE.into()));
                }
                if hits.len() > 20_000 {
                    return Err(TOO_MANY);
                }
            }
        }
        // The longest overlapping term wins among places of the same kind only.
        let mut longest = [vec![0usize; words.len()], vec![0usize; words.len()]];
        for &(start, len, pi, _) in &hits {
            let group = usize::from(self.patterns[pi].site.is_some());
            for n in &mut longest[group][start..start + len] {
                *n = (*n).max(len)
            }
        }
        hits.retain(|&(start, len, pi, _)| {
            let group = usize::from(self.patterns[pi].site.is_some());
            longest[group][start..start + len].iter().all(|&n| n == len)
        });
        let top = hits
            .iter()
            .filter(|h| self.patterns[h.2].site.is_none())
            .map(|h| self.patterns[h.2].priority())
            .max();
        let cities: Vec<&Hit> = hits
            .iter()
            .filter(|h| {
                let p = &self.patterns[h.2];
                p.site.is_none() && Some(p.priority()) == top
            })
            .collect();
        let mut sites: Vec<&'a Value> = vec![];
        for hit in &hits {
            if hit.3 == Some(true)
                && let Some(s) = self.patterns[hit.2].site
                && !sites.iter().any(|x| x["id"] == s["id"])
            {
                sites.push(s)
            }
        }
        let mut ids: BTreeSet<&str> = BTreeSet::new();
        for hit in &cities {
            ids.insert(text(self.patterns[hit.2].city, "id"));
        }
        for site in &sites {
            ids.insert(text(Some(*site), "cityId"));
        }
        ids.remove("");
        let candidates: Vec<&str> = ids.into_iter().collect();
        let mut sorted: Vec<(u64, &str, Value)> = proofs
            .iter()
            .map(|(&pi, (accepted, detail))| {
                let p = &self.patterns[pi];
                let decision = match accepted {
                    Some(true) => "Retenue",
                    Some(false) => "Écartée",
                    None => "Indéterminée",
                };
                (
                    p.priority(),
                    text(p.city, "name"),
                    json!({"cityId":text(p.city,"id"),"cityName":text(p.city,"name"),"term":p.term,"ruleId":text(p.rule,"id"),"priority":p.priority(),"decision":decision,"explanation":detail,"siteId":text(p.site,"id"),"siteName":text(p.site,"name")}),
                )
            })
            .collect();
        sorted.sort_by(|a, b| b.0.cmp(&a.0).then_with(|| a.1.cmp(b.1)));
        let evidence: Vec<Value> = sorted.into_iter().take(80).map(|v| v.2).collect();
        let answer = |state: u8,
                      city: Option<&Value>,
                      site: Option<&Value>,
                      building: Option<&Value>,
                      site_state: &str,
                      confidence: &str,
                      explanation: String| {
            json!({"state":state,"cityId":text(city,"id"),"cityName":text(city,"name"),"siteId":text(site,"id"),"siteName":text(site,"name"),"buildingId":text(building,"id"),"buildingName":text(building,"name"),"siteState":site_state,"candidateIds":candidates,"isOverride":false,"confidence":confidence,"explanation":explanation,"evidence":evidence})
        };
        if sites.iter().any(|s| s["cityId"] == "") {
            // A known site never proves its municipality, even beside a city name.
            if sites.len() != 1 {
                return Ok(answer(2, None, None, None, "ambiguous", "none", "Plusieurs sites correspondent, dont un sans commune renseignée. Aucun site ni commune n’est choisi.".into()));
            }
            let alone = sites[0];
            let mut v = answer(
                4,
                None,
                Some(alone),
                self.building(&hits, alone),
                "matched",
                "site",
                format!(
                    "Site unique « {} » reconnu par son nom ou un alias. Commune non renseignée dans le référentiel ; aucune ville n’est déduite du titre.",
                    text(Some(alone), "name")
                ),
            );
            v["candidateIds"] = json!([]);
            return Ok(v);
        }
        if candidates.is_empty() {
            let explanation = if evidence.is_empty() {
                "Aucun nom, alias ou site configuré ne correspond par mots entiers."
            } else {
                "Les termes présents ont été écartés par leurs contextes ou exclusions."
            };
            return Ok(answer(
                1,
                None,
                None,
                None,
                "unmatched",
                "none",
                explanation.into(),
            ));
        }
        if candidates.len() != 1 || !cities.iter().any(|h| h.3 == Some(true)) && sites.is_empty() {
            let explanation = if candidates.len() > 1 {
                "Plusieurs villes restent possibles après contexte, termes les plus longs et priorités explicites. Aucune ville n’est choisie."
            } else {
                "Le terme est présent mais son contexte est indisponible : aucune ville n’est attribuée."
            };
            return Ok(answer(
                2,
                None,
                None,
                None,
                "unmatched",
                "none",
                explanation.into(),
            ));
        }
        let selected = entry(self.data, "cities", &json!(candidates[0]))?;
        let local: Vec<&'a Value> = sites
            .iter()
            .copied()
            .filter(|s| s["cityId"] == selected["id"])
            .collect();
        let site = if local.len() == 1 {
            Some(local[0])
        } else {
            None
        };
        let building = site.and_then(|s| self.building(&hits, s));
        let confidence = if site.is_some() {
            "site"
        } else if cities.iter().any(|h| self.patterns[h.2].canonical) {
            "nom"
        } else if cities.iter().any(|h| self.patterns[h.2].rule.is_some()) {
            "contexte"
        } else {
            "alias"
        };
        let tail = match site {
            Some(s) => format!(" Site unique : {}.", text(Some(s), "name")),
            None if local.len() > 1 => {
                " Plusieurs sites correspondent dans cette ville ; le site reste indéterminé."
                    .to_owned()
            }
            None => " Aucun site précis attribué.".to_owned(),
        };
        let site_state = if local.len() > 1 {
            "ambiguous"
        } else if site.is_some() {
            "matched"
        } else {
            "unmatched"
        };
        Ok(answer(
            0,
            Some(selected),
            site,
            building,
            site_state,
            confidence,
            format!(
                "Ville unique « {} » après comparaison littérale et contextes. Origine : {confidence}.{tail}",
                text(Some(selected), "name")
            ),
        ))
    }
}

/// UTF-16 ranges of the retained terms, merged when they touch or overlap.
pub(in crate::ui::original) fn highlights(title: &str, found: &Value) -> Value {
    if title.encode_utf16().count() > 20_000 {
        return json!([]);
    }
    let mut words: Vec<(usize, usize, String)> = vec![];
    let (mut at, mut start, mut word) = (0usize, 0usize, String::new());
    for c in title.chars() {
        if c.is_alphanumeric() || ('\u{300}'..='\u{36f}').contains(&c) {
            if word.is_empty() {
                start = at
            }
            word.push(c);
        } else if !word.is_empty() {
            words.push((start, at, key(&word)));
            word.clear();
        }
        at += c.len_utf16();
    }
    if !word.is_empty() {
        words.push((start, at, key(&word)));
    }
    let mut ranges: Vec<(usize, usize)> = vec![];
    for proof in found["evidence"].as_array().into_iter().flatten() {
        if proof["decision"] != "Retenue" {
            continue;
        }
        let term = tokens(proof["term"].as_str().unwrap_or(""));
        if term.is_empty() {
            continue;
        }
        for w in words.windows(term.len()) {
            if w.iter().map(|x| &x.2).eq(term.iter()) {
                ranges.push((w[0].0, w[term.len() - 1].1));
            }
        }
    }
    ranges.sort_by(|a, b| a.0.cmp(&b.0).then(b.1.cmp(&a.1)));
    let mut merged: Vec<(usize, usize)> = vec![];
    for range in ranges {
        match merged.last_mut() {
            Some(last) if range.0 <= last.1 => last.1 = last.1.max(range.1),
            _ => merged.push(range),
        }
    }
    json!(
        merged
            .iter()
            .map(|r| json!({"start":r.0,"length":r.1 - r.0}))
            .collect::<Vec<_>>()
    )
}

/// CityDetectionService.InspectDictionary: shared and very short city terms.
pub(in crate::ui::original) fn inspect(data: &Value) -> Local<Vec<String>> {
    let mut groups: Vec<(String, &str, Vec<&Value>)> = vec![];
    let mut known: BTreeMap<String, usize> = BTreeMap::new();
    for city in rows(data, "cities")? {
        let mut terms = vec![field(city, "name", 200)?];
        terms.extend(strings(city, "aliases")?);
        for rule in rows(city, "rules")? {
            terms.push(field(rule, "term", 120)?)
        }
        for term in terms {
            let k = phrase(term);
            if let Some(&i) = known.get(&k) {
                if !groups[i].2.iter().any(|c| c["id"] == city["id"]) {
                    groups[i].2.push(city)
                }
            } else {
                known.insert(k.clone(), groups.len());
                groups.push((k, term, vec![city]));
            }
        }
    }
    let mut warnings = vec![];
    for (k, term, cities) in groups {
        if cities.len() > 1 {
            let names = cities
                .iter()
                .map(|c| text(Some(*c), "name"))
                .collect::<Vec<_>>()
                .join(", ");
            warnings.push(format!(
                "Terme partagé « {term} » : {names}. Vérifiez les contextes et priorités."
            ));
        }
        if k.chars().count() <= 2 {
            warnings.push(format!(
                "Terme court « {term} » : un contexte explicite réduit les faux rapprochements."
            ));
        }
    }
    warnings.truncate(200);
    Ok(warnings)
}
