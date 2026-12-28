//! Explicit local summary. One role plus the ticket ID, never a row uploaded to a provider.
use super::{Local, Path, Role, View, mapping, team};
use crate::workspace::{require, sealed, unseal};
use glpi_pilot::{context::plain, ticket::normalize_id};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};
use std::time::{Duration, Instant};
const BAD: &str =
    "Réglages invalides. Gardez une limite de 1 à 200 tickets et un délai de 10 à 180 secondes.";
const STALE: &str = "Cette préparation a expiré. Vérifiez le périmètre et les réglages.";
const FIELD: &str = "Associez un champ disponible et une colonne d’identifiants. Exemples • synthèse par statut, résumé par catégorie.";
const EMPTY: &str = "Aucun ticket à identifiant unique dans la sélection.";
const SIZE: &str = "Préparation de plus de 256 Kio. Réduisez le nombre de tickets.";
const NAME: &str = "language-local.v1";
fn len(text: &str) -> usize {
    text.encode_utf16().count()
}
fn clip(text: &str, n: usize) -> &str {
    let mut used = 0;
    for (i, c) in text.char_indices() {
        used += c.len_utf16();
        if used > n {
            return &text[..i];
        }
    }
    text
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(super) struct Settings {
    version: u32,
    revision: u64,
    provider: String,
    endpoint: String,
    model: String,
    maximum_tickets: usize,
    timeout_seconds: u64,
}
impl Default for Settings {
    fn default() -> Self {
        Self {
            version: 1,
            revision: 0,
            provider: "local".into(),
            endpoint: String::new(),
            model: String::new(),
            maximum_tickets: 50,
            timeout_seconds: 90,
        }
    }
}
impl Settings {
    fn validate(&self) -> Local<()> {
        if self.version != 1
            || !matches!(self.provider.as_str(), "local" | "compatible")
            || !(1..=200).contains(&self.maximum_tickets)
            || !(10..=180).contains(&self.timeout_seconds)
            || len(&self.endpoint) > 2000
            || len(&self.model) > 120
            || self.model.chars().any(char::is_control)
        {
            return Err(BAD);
        }
        if self.provider == "compatible"
            && (self.endpoint.is_empty() || self.model.trim().is_empty())
        {
            return Err(BAD);
        }
        if !self.endpoint.is_empty() {
            let u = url::Url::parse(&self.endpoint).map_err(|_| BAD)?;
            let loopback = match u.host() {
                Some(url::Host::Ipv4(ip)) => ip.is_loopback(),
                Some(url::Host::Ipv6(ip)) => ip.is_loopback(),
                Some(url::Host::Domain(host)) => host == "localhost",
                None => false,
            };
            if !u.has_host()
                || !u.username().is_empty()
                || u.password().is_some()
                || u.query().is_some()
                || u.fragment().is_some()
                || self.endpoint.chars().any(|c| c.is_control() || c == '@')
                || !(u.scheme() == "https" || u.scheme() == "http" && loopback)
            {
                return Err(BAD);
            }
        }
        Ok(())
    }
    pub(super) fn load(base: &Path, role: Role) -> Local<Self> {
        require(role, false)?;
        let p = base.join(NAME);
        if !p.try_exists().map_err(|_| BAD)? {
            return Ok(Self::default());
        }
        let config: Self = unseal(&team::read(&p, 65536)?)?;
        config.validate()?;
        if config.revision == 0 {
            return Err(BAD);
        }
        Ok(config)
    }
    pub(super) fn form(&self) -> Local<String> {
        serde_json::to_string_pretty(self).map_err(|_| BAD)
    }
    pub(super) fn save(
        base: &Path,
        role: Role,
        text: &str,
        valid: impl Fn() -> bool,
    ) -> Local<Self> {
        require(role, false)?;
        let mut next: Self = serde_json::from_str(text).map_err(|_| BAD)?;
        next.validate()?;
        if !valid() {
            return Err(STALE);
        }
        team::make_local(base)?;
        let _lease = team::exclusive(&base.join("language-local.lock"))?;
        let current = Self::load(base, role)?;
        if next.revision != current.revision {
            return Err(STALE);
        }
        next.revision = next.revision.checked_add(1).ok_or(BAD)?;
        team::write_checked(&base.join(NAME), &sealed(&next)?, true, || {
            if valid() { Ok(()) } else { Err(STALE) }
        })?;
        Ok(next)
    }
}
fn role_of(line: &str) -> Local<&'static str> {
    let normal = plain(line);
    let s = normal.trim_end_matches(['.', '?']).trim();
    let key = if matches!(
        s,
        "synthese" | "resume" | "synthese des tickets" | "resume des tickets"
    ) {
        "statut"
    } else {
        s.strip_prefix("synthese ")
            .or_else(|| s.strip_prefix("resume "))
            .map(|p| p.strip_prefix("des tickets ").unwrap_or(p))
            .and_then(|p| p.strip_prefix("par "))
            .ok_or(FIELD)?
    };
    Ok(match key {
        "id" | "identifiant" => "id",
        "titre" | "objet" => "title",
        "statut" | "etat" => "status",
        "priorite" => "priority",
        "urgence" => "urgency",
        "impact" => "impact",
        "type" => "type",
        "ville" => "city",
        "lieu" => "location",
        "categorie" => "category",
        "entite" => "entity",
        "technicien" | "technicien attribue" => "assignee",
        "groupe" | "groupe attribue" => "group",
        "demandeur" => "requester",
        "date d'ouverture" | "ouverture" => "created",
        "echeance" => "due",
        "modification" => "updated",
        "resolution" => "resolved",
        "cloture" => "closed",
        "satisfaction" => "satisfaction",
        "source" | "origine" => "source",
        "code postal" => "postal",
        _ => return Err(FIELD),
    })
}
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Ticket {
    id: String,
    fields: BTreeMap<String, String>,
    source_row: usize,
}
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Cite<'a> {
    ticket_id: &'a str,
    field: &'a str,
    quote: &'a str,
}
#[derive(Serialize)]
struct Claim<'a> {
    text: String,
    citations: Vec<Cite<'a>>,
}
#[derive(Serialize)]
struct Summary<'a> {
    title: String,
    claims: Vec<Claim<'a>>,
    limitations: Vec<String>,
}
pub(super) struct Plan {
    settings: Settings,
    role: &'static str,
    label: &'static str,
    tickets: Vec<Ticket>,
    scope: usize,
    limitations: Vec<String>,
    since: Instant,
}
impl Plan {
    pub(super) fn build(v: &View, s: &Settings, line: &str) -> Local<Self> {
        let (prompt, ids) = match line.split_once(';') {
            Some((a, b)) => (a, Some(b.split(',').map(str::trim).collect::<Vec<_>>())),
            None => (line, None),
        };
        Self::prepare(v, s, prompt, ids.as_deref())
    }
    fn prepare(v: &View, s: &Settings, prompt: &str, wanted: Option<&[&str]>) -> Local<Self> {
        s.validate()?;
        if s.provider != "local" {
            return Err(
                "Le fournisseur compatible est conservé sans activation. Choisissez local pour calculer sans envoi.",
            );
        }
        if len(prompt) > 2000 {
            return Err(FIELD);
        }
        let role = role_of(prompt)?;
        let map = mapping::resolve(&v.table.headers, &v.map);
        let field = |key: &str| {
            map.iter()
                .find(|f| f.key == key)
                .filter(|c| c.index.is_some())
                .ok_or(FIELD)
        };
        let id_col = field("id")?.index.ok_or(FIELD)?;
        let value_col = field(role)?.index.ok_or(FIELD)?;
        let label = field(role)?.label;
        let rows = v.table.rows();
        let mut counts = BTreeMap::<String, usize>::new();
        let mut ids = Vec::new();
        for row in rows {
            let id = normalize_id(row.get(id_col).ok_or(FIELD)?);
            if let Some(s) = &id {
                *counts.entry(s.clone()).or_default() += 1
            }
            ids.push(id)
        }
        let mut limitations =
            vec!["L’extraction est incomplète ou sa complétude n’est pas confirmée.".to_owned()];
        let target = if let Some(spec) = wanted {
            if spec.len() > 200 {
                return Err(BAD);
            }
            Some(
                spec.iter()
                    .map(|s| normalize_id(s).ok_or("Identifiant invalide."))
                    .collect::<Local<BTreeSet<_>>>()?,
            )
        } else {
            None
        };
        let mut usable = Vec::new();
        let mut unique = BTreeSet::new();
        let mut missing = 0;
        for &i in &v.indices {
            if !unique.insert(i) {
                continue;
            }
            let Some(id) = ids
                .get(i)
                .ok_or(FIELD)?
                .as_ref()
                .filter(|v| counts.get(*v) == Some(&1))
            else {
                missing += 1;
                continue;
            };
            if target.as_ref().is_none_or(|t| t.contains(id)) {
                usable.push((i, id))
            }
        }
        if missing > 0 {
            limitations.push(format!(
                "{missing} lignes exclues : identifiant absent, invalide ou répété dans le relevé."
            ))
        }
        if let Some(set) = target {
            let count = set.len() - usable.len();
            if count > 0 {
                limitations.push(format!("{count} identifiants demandés n’ont pas de ligne unique dans le périmètre sélectionné."))
            }
        }
        if usable.is_empty() {
            return Err(EMPTY);
        }
        if usable.len() > s.maximum_tickets {
            limitations.push(format!("Sélection bornée aux {} premières lignes admissibles sur {}. Ce sous-ensemble n’est pas un échantillon représentatif.",s.maximum_tickets,usable.len()))
        }
        let mut tickets = vec![];
        let mut shortened = 0;
        for (i, id) in usable.into_iter().take(s.maximum_tickets) {
            let mut fields = BTreeMap::new();
            for (key, col) in [("id", id_col), (role, value_col)] {
                let raw = rows[i].get(col).ok_or(FIELD)?;
                let val = clip(raw, 1000);
                if val != raw {
                    shortened += 1
                }
                fields.insert(key.into(), val.into());
            }
            tickets.push(Ticket {
                id: id.clone(),
                fields,
                source_row: i,
            });
        }
        if shortened > 0 {
            limitations.push(format!("{shortened} cellules limitées à 1 000 caractères ; seule la partie affichée dans la préparation est fournie."))
        }
        limitations.push("Les champs sont les valeurs brutes du relevé daté. Ils ne prouvent ni l’état actuel de GLPI, ni les événements entre deux observations.".into());
        let plan = Self {
            settings: s.clone(),
            role,
            label,
            tickets,
            scope: unique.len(),
            limitations,
            since: Instant::now(),
        };
        if plan.preview()?.len() > 256 * 1024 {
            return Err(SIZE);
        }
        Ok(plan)
    }
    pub(super) fn preview(&self) -> Local<String> {
        let data = serde_json::to_string_pretty(&self.tickets).map_err(|_| BAD)?;
        Ok(format!(
            "Synthèse locale • {} • tickets retenus {} • lignes du périmètre {}\r\n{}\r\n\r\nValeurs fournies au calcul • aucun envoi\r\n{data}",
            self.label,
            self.tickets.len(),
            self.scope,
            self.limitations.join("\r\n")
        ))
    }
    fn summary(&self) -> Summary<'_> {
        let mut groups = BTreeMap::<&str, Vec<Cite<'_>>>::new();
        for t in &self.tickets {
            let quote = &t.fields[self.role];
            groups.entry(quote).or_default().push(Cite {
                ticket_id: &t.id,
                field: self.role,
                quote,
            });
        }
        let mut groups = groups.into_iter().collect::<Vec<_>>();
        groups.sort_by(|(a, aa), (b, bb)| {
            bb.len()
                .cmp(&aa.len())
                .then_with(|| a.encode_utf16().cmp(b.encode_utf16()))
        });
        let mut limitations = self.limitations.clone();
        if groups.len() > 30 {
            limitations.push(format!(
                "Seuls les 30 groupes les plus nombreux sont présentés sur {} valeurs distinctes.",
                groups.len()
            ))
        }
        limitations.push(format!("Décompte des {} tickets explicitement fournis sur {} lignes du périmètre ; aucune extrapolation.",self.tickets.len(),self.scope));
        let claims = groups
            .into_iter()
            .take(30)
            .map(|(value, citations)| {
                let shown = if value.is_empty() {
                    "cellule vide".into()
                } else if len(value) > 700 {
                    format!("{}…", clip(value, 700))
                } else {
                    value.to_string()
                };
                Claim {
                    text: format!(
                        "{} ticket(s) fourni(s) présentent {} : « {shown} ».",
                        citations.len(),
                        self.label.to_lowercase()
                    ),
                    citations,
                }
            })
            .collect();
        Summary {
            title: format!("Répartition locale · {}", self.label),
            claims,
            limitations,
        }
    }
    pub(super) fn finish(self, settings: &Settings) -> Local<String> {
        if self.settings != *settings || self.since.elapsed() >= Duration::from_secs(300) {
            return Err(STALE);
        }
        let start = Instant::now();
        let report = self.summary();
        let mut out = report.title;
        for claim in report.claims {
            out += &format!("\r\n\r\n{}", claim.text);
            for c in claim.citations {
                out += &format!(
                    "\r\n  #{} • {} • {}",
                    c.ticket_id,
                    c.field,
                    serde_json::to_string(c.quote).map_err(|_| BAD)?
                )
            }
        }
        out += &format!("\r\n\r\n{}", report.limitations.join("\r\n"));
        if start.elapsed() >= Duration::from_secs(settings.timeout_seconds) {
            return Err("Calcul annulé après expiration du délai.");
        }
        Ok(out)
    }
}

#[cfg(test)]
mod tests {
    use super::super::List;
    use super::*;
    use serde_json::{Value, json};
    fn fixture() -> Value {
        serde_json::from_str(include_str!("../../../../parity/synthesis.json")).unwrap()
    }
    fn example(f: &Value) -> View {
        let headers = serde_json::from_value(f["headers"].clone()).unwrap();
        let rows = serde_json::from_value(f["rows"].clone()).unwrap();
        let table = List::from_snapshot(headers, rows).unwrap();
        let indices = (0..table.rows().len()).collect();
        View {
            table,
            name: "f.csv".into(),
            tasks: None,
            indices,
            only: false,
            layout: vec![],
            map: Default::default(),
            description: String::new(),
        }
    }
    fn options(v: &Value) -> Settings {
        Settings {
            provider: v["provider"].as_str().unwrap().into(),
            endpoint: v["endpoint"].as_str().unwrap().into(),
            model: v["model"].as_str().unwrap().into(),
            maximum_tickets: v["maximumTickets"].as_u64().unwrap() as usize,
            timeout_seconds: v["timeoutSeconds"].as_u64().unwrap(),
            ..Default::default()
        }
    }
    fn scratch() -> std::path::PathBuf {
        std::env::temp_dir().join(format!("glpi-language-{}", team::guid().unwrap()))
    }
    #[test]
    fn synthesis_settings_631_reload_validation_and_roles() {
        let f = fixture();
        let path = scratch();
        let cases = f["settings"].as_array().unwrap();
        assert_eq!(cases.len(), 15);
        assert!(Settings::load(&path, Role::User).is_err());
        for case in cases {
            let mut submitted = options(&case["input"]);
            submitted.revision = Settings::load(&path, Role::Tech).unwrap().revision;
            let result = Settings::save(&path, Role::Tech, &submitted.form().unwrap(), || true);
            assert_eq!(result.is_ok(), case["valid"], "{case}");
            let mut current = Settings::load(&path, Role::Tech).unwrap();
            current.revision = 0;
            assert_eq!(current, options(&case["current"]));
        }
        let c = Settings::load(&path, Role::Tech).unwrap();
        assert!(
            Settings::save(
                &path,
                Role::Tech,
                &Settings::default().form().unwrap(),
                || true
            )
            .is_err()
        );
        assert!(Settings::save(&path, Role::Tech, &c.form().unwrap(), || false).is_err());
        assert!(Settings::save(&path, Role::User, &c.form().unwrap(), || true).is_err());
        assert_eq!(c, Settings::load(&path, Role::Tech).unwrap());
        std::fs::remove_dir_all(path).unwrap()
    }
    #[test]
    fn synthesis_rows_citations_and_rejections_631() {
        let f = fixture();
        let mut v = example(&f);
        let cases = f["cases"].as_array().unwrap();
        assert_eq!(cases.len(), 12);
        let mut accepted = 0;
        for case in cases {
            let spec = &case["spec"];
            let cfg = Settings {
                maximum_tickets: spec["n"].as_u64().unwrap() as usize,
                ..Default::default()
            };
            v.indices = serde_json::from_value(spec["selected"].clone()).unwrap();
            let ids = spec["requested"]
                .as_array()
                .map(|a| a.iter().map(|v| v.as_str().unwrap()).collect::<Vec<_>>());
            let query = spec["prompt"].as_str().unwrap();
            let result = Plan::prepare(&v, &cfg, query, ids.as_deref());
            assert_eq!(result.is_ok(), case["ok"], "{spec}");
            if let Ok(p) = result {
                assert_eq!(json!(p.tickets), case["tickets"], "{spec}");
                assert_eq!(json!(p.summary()), case["outcome"], "{spec}");
                accepted += 1;
            }
        }
        assert_eq!(accepted, 7)
    }
    #[test]
    fn synthesis_stale_preview_and_top_thirty() {
        let s = Settings::default();
        let mut v = example(&fixture());
        let p = Plan::build(&v, &s, "résumé;1,5").unwrap();
        assert_eq!(p.tickets.len(), 2);
        let changed = Settings {
            revision: 1,
            ..Default::default()
        };
        assert!(p.finish(&changed).is_err());
        let mut p = Plan::build(&v, &s, "résumé").unwrap();
        p.since -= Duration::from_secs(300);
        assert!(p.finish(&s).is_err());
        let provider = Settings {
            provider: "compatible".into(),
            endpoint: "https://example.invalid/chat/completions".into(),
            model: "m".into(),
            ..Default::default()
        };
        assert!(Plan::build(&v, &provider, "résumé").is_err());
        v.table = List::from_snapshot(
            vec!["ID".into(), "Statut".into()],
            (1..=35)
                .map(|id| vec![id.to_string(), format!("Valeur {id}")])
                .collect(),
        )
        .unwrap();
        v.indices = (0..35).collect();
        let p = Plan::build(&v, &s, "synthèse").unwrap();
        assert_eq!(p.summary().claims.len(), 30);
        assert!(p.finish(&s).unwrap().contains("35 valeurs distinctes"));
    }
}
