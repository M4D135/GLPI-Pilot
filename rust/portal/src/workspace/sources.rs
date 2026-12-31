//! Explicit GLPI roots, never cookies, Browser state, login URLs or queries.
pub(crate) mod health;
pub mod transfer;
use super::*;
use crate::site::Site;
use std::fmt::Write as _;
const INVALID_SOURCE: &str =
    "Vérifiez le nom, l’adresse HTTPS du répertoire GLPI et les limites de collecte.";
const CHANGED: &str = "Sources modifiées ou révision périmée. Rechargez la liste.";
const MISSING: &str = "Identifiant de source absent de ce poste.";
const REFUSE: &str = "Le relevé ne respecte pas les limites ou le total prévu de la source. Aucune collecte partielle validée.";
pub const ACTIONS: &[&str] = &[
    "Lister les sources",
    "Enregistrer une source…",
    "Capturer le site courant…",
    "Sélectionner avant connexion…",
    "Retirer une source…",
    "Régler la collecte…",
    "Sélectionner les sources de campagne…",
    "Planification • consulter et préparer",
    "Planification • enregistrer…",
    "Planification • préparer un exemple local",
    "Réglages • consulter le poste",
    "Réglages • préparer une modification",
    "Réglages • versions précédentes",
    "Réglages • préparer une restauration",
    "Équipe • exporter les sources…",
    "Équipe • comparer et fusionner",
    "Équipe • comparer et remplacer",
    "Réglages • appliquer l’aperçu…",
    "Journal des collectes • consulter",
    "Journal des collectes • marquer comme lu",
];
pub fn help(op: usize) -> &'static str {
    match op {
        10 => {
            "Réglages des sources et de la planification. Leur version modifiable est copiée dans la saisie."
        }
        11 => {
            "Préparer les réglages JSON de ce poste en conservant la révision. Fermez la connexion puis vérifiez l’aperçu avant application."
        }
        12 => "Consulter les trente dernières versions locales chiffrées des sources et horaires.",
        13 => {
            "Numéro de révision à restaurer après vérification. La source active sera désélectionnée."
        }
        14 => {
            "Laissez vide pour choisir le nouveau fichier JSON ou indiquez son chemin complet. Seuls les noms, identifiants, adresses, sélections de campagne et plafonds sont portables."
        }
        15 => {
            "Choisissez le JSON 6.3.1 en laissant vide ou saisissez son chemin. En cas de conflit, conserver les sources locales."
        }
        16 => {
            "Choisissez le JSON 6.3.1 en laissant vide ou saisissez son chemin. Remplacer toutes les sources, y compris les sélections de campagne."
        }
        17 => "Confirmer la dernière comparaison. L’aperçu expire après cinq minutes.",
        7 => {
            "Consulter les réglages et copier leur version modifiable dans la saisie. Gardez le numéro de révision devant le JSON."
        }
        8 => {
            "Révision et réglages JSON. Utilisez d’abord Consulter ou Préparer un exemple. La sauvegarde seule ne lance aucune tâche."
        }
        9 => {
            "Préparer une recette de lecture, qualité et alertes sans horaires silencieux. Aucun enregistrement automatique."
        }
        6 => {
            "Révision ; identifiants séparés par des virgules. Une liste vide retire toutes les sélections. Aucune connexion ni collecte."
        }
        1 => {
            "Révision ; identifiant vide pour créer ; nom ; répertoire HTTPS ; pages ; tickets ; total attendu facultatif. Exemple • 0;;Support;https://exemple.invalid/glpi/;200;100000"
        }
        2 => {
            "Révision ; identifiant existant ou vide ; nom. Capture le répertoire du site et les limites de collecte, jamais les paramètres de connexion."
        }
        3 => {
            "Révision ; identifiant. La sélection remplit l’adresse avant la connexion. Fermez d’abord toute session ouverte."
        }
        4 => "Révision ; identifiant. Seul le raccourci de ce poste sera retiré.",
        5 => {
            "Révision ; identifiant ; maximum de pages ; maximum de tickets ; total attendu facultatif. Les nouvelles limites s’appliquent à la prochaine collecte."
        }
        _ => {
            "Les sources sont privées sur ce poste. Choisissez une source, puis connectez-vous explicitement. Les limites s’appliquent uniquement au répertoire sélectionné."
        }
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Limits {
    pages: usize,
    rows: usize,
    expected: Option<usize>,
}
impl Default for Limits {
    fn default() -> Self {
        Self {
            pages: 200,
            rows: 100_000,
            expected: None,
        }
    }
}
impl Limits {
    fn validate(self) -> Result<Self> {
        if !(1..=100_000).contains(&self.pages)
            || !(1..=100_000).contains(&self.rows)
            || self.expected.is_some_and(|n| n == 0 || n > self.rows)
        {
            return Err(INVALID_SOURCE);
        }
        Ok(self)
    }
    fn parse(s: &[&str]) -> Result<Self> {
        let [pages, rows, rest @ ..] = s else {
            return Err(INVALID_SOURCE);
        };
        let number = |v: &str| v.parse().map_err(|_| INVALID_SOURCE);
        Self {
            pages: number(pages)?,
            rows: number(rows)?,
            expected: match rest {
                [] | [""] => None,
                [n] => Some(number(n)?),
                _ => return Err(INVALID_SOURCE),
            },
        }
        .validate()
    }
    pub fn describe(self) -> String {
        let expected = self
            .expected
            .map_or_else(|| "non fixé".to_string(), |n| n.to_string());
        format!(
            "{} pages au plus par passage • {} tickets au plus • total attendu {expected}",
            self.pages, self.rows
        )
    }
    pub fn check(self, page: usize, end: usize, total: Option<usize>, more: bool) -> Result<()> {
        if page > self.pages
            || end > self.rows
            || more && (page == self.pages || end == self.rows)
            || total.is_some_and(|n| n > self.rows)
            || self
                .expected
                .is_some_and(|n| total.is_some_and(|v| v != n) || end > n || more != (end < n))
        {
            return Err(REFUSE);
        }
        Ok(())
    }
}
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Source {
    #[serde(default = "default_included")]
    included: bool,
    id: String,
    name: String,
    home: String,
    limits: Limits,
}
fn default_included() -> bool {
    true
}
fn home(url: &str) -> Result<String> {
    if url.encode_utf16().count() > 1024 {
        return Err(INVALID_SOURCE);
    }
    let site = Site::parse(url).ok_or(INVALID_SOURCE)?;
    let value = site.home();
    if value.len() > 1024
        || value.to_ascii_lowercase().split('/').any(|s| {
            matches!(
                s,
                "front"
                    | "ajax"
                    | "apirest.php"
                    | "index.php"
                    | "login"
                    | "auth"
                    | "oauth"
                    | "callback"
            ) || s.ends_with(".php")
        })
    {
        return Err(INVALID_SOURCE);
    }
    Ok(value.into())
}
fn label(raw: &str) -> Result<String> {
    let s = chat::clean(raw, 120)?;
    if s.is_empty() || s.contains(';') || s.chars().any(char::is_control) {
        return Err(INVALID_SOURCE);
    }
    Ok(s)
}
#[derive(Default, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Catalog {
    #[serde(default)]
    pub automation: automation::Policy,
    pub revision: u64,
    selected: String,
    items: Vec<Source>,
}
pub struct Change {
    next: Catalog,
    pub prompt: String,
    pub host: Option<String>,
}
impl Catalog {
    pub fn automation_form(&self) -> Result<String> {
        self.form(&self.automation)
    }
    pub fn form(&self, p: &automation::Policy) -> Result<String> {
        Ok(format!(
            "{};{}",
            self.revision,
            serde_json::to_string(p).map_err(|_| INVALID_SOURCE)?
        ))
    }
    fn source(&self, id: &str) -> Result<&Source> {
        self.items.iter().find(|row| row.id == id).ok_or(MISSING)
    }
    pub fn limits(&self, site: &str) -> Option<Limits> {
        self.source(&self.selected)
            .ok()
            .filter(|s| s.home == site)
            .map(|s| s.limits)
    }
    fn validate(&self) -> Result<()> {
        if self.automation.clone().normalize()? != self.automation {
            return Err(INVALID_SOURCE);
        }
        let mut ids = std::collections::BTreeSet::new();
        if self.items.len() > 100
            || !self.selected.is_empty() && self.source(&self.selected).is_err()
        {
            return Err(INVALID_SOURCE);
        }
        for s in &self.items {
            if !team::identifier(&s.id)
                || !ids.insert(&s.id)
                || home(&s.home)? != s.home
                || label(&s.name)? != s.name
            {
                return Err(INVALID_SOURCE);
            }
            s.limits.validate()?;
        }
        Ok(())
    }
    fn included(&self) -> impl Iterator<Item = &Source> {
        self.items.iter().filter(|v| v.included)
    }
    pub fn list(&self) -> String {
        let mut out = format!(
            "Sources • révision {} • {} sur 100",
            self.revision,
            self.items.len()
        );
        write!(
            out,
            "\r\nCampagne • {} source(s) sélectionnée(s) dans l’ordre du catalogue",
            self.included().count()
        )
        .unwrap();
        for s in &self.items {
            write!(
                out,
                "\r\n\r\n{}{} • {}\r\n{};{}\r\n{}",
                if self.selected == s.id {
                    "Active • "
                } else {
                    ""
                },
                s.name,
                s.home,
                self.revision,
                s.id,
                format_args!(
                    "{} • {}",
                    s.limits.describe(),
                    if s.included {
                        "retenue"
                    } else {
                        "hors campagne"
                    }
                )
            )
            .unwrap();
        }
        out
    }
    pub fn edit(&self, op: usize, input: &str, current: &str) -> Result<Change> {
        if op == 8 {
            let (version, raw) = input.split_once(';').ok_or(help(op))?;
            if version.trim().parse() != Ok(self.revision) {
                return Err(CHANGED);
            }
            if input.encode_utf16().count() > 8000 {
                return Err(help(op));
            }
            let p = serde_json::from_str::<automation::Policy>(raw)
                .map_err(|_| help(op))?
                .normalize()?;
            if self.form(&p)?.encode_utf16().count() > 7950 {
                return Err(help(op));
            }
            let prompt = format!(
                "Enregistrer ces réglages sur ce poste ?\n{}",
                p.summary(automation::now())?
            );
            let mut next = self.clone();
            next.automation = p;
            next.revision = next.revision.checked_add(1).ok_or(CHANGED)?;
            next.validate()?;
            return Ok(Change {
                next,
                prompt,
                host: None,
            });
        }
        if input.chars().any(char::is_control) {
            return Err(INVALID_SOURCE);
        }
        let parts = input.split(';').map(str::trim).collect::<Vec<_>>();
        let [rev, id, args @ ..] = parts.as_slice() else {
            return Err(help(op));
        };
        if rev.parse() != Ok(self.revision) {
            return Err(CHANGED);
        }
        let id = *id;
        let mut next = self.clone();
        let mut host = None;
        let prompt = match op {
            1 | 2 => {
                let prior = if id.is_empty() {
                    None
                } else {
                    Some(self.source(id)?)
                };
                let id = match prior {
                    Some(row) => row.id.clone(),
                    None => team::guid()?,
                };
                let included = prior.is_none_or(|v| v.included);
                let source = if op == 1 {
                    let [name, url, acq @ ..] = args else {
                        return Err(help(op));
                    };
                    Source {
                        included,
                        id,
                        name: label(name)?,
                        home: home(url)?,
                        limits: Limits::parse(acq)?,
                    }
                } else {
                    let [name] = args else { return Err(help(op)) };
                    let root = home(current)?;
                    let s = Source {
                        included,
                        id,
                        name: label(name)?,
                        limits: self.limits(&root).unwrap_or_default(),
                        home: root,
                    };
                    next.selected.clone_from(&s.id);
                    s
                };
                let mut message = format!(
                    "Enregistrer cette source sur le poste • {} • {}\n{}",
                    source.name,
                    source.home,
                    source.limits.describe()
                );
                if op == 1
                    && self.selected == source.id
                    && prior.is_some_and(|s| s.home != source.home)
                {
                    next.selected.clear();
                    message.push_str("\nL’adresse active change. La source sera désélectionnée.")
                }
                if let Some(slot) = next.items.iter_mut().find(|s| s.id == source.id) {
                    *slot = source
                } else {
                    if next.items.len() >= 100 {
                        return Err("Cent sources au maximum.");
                    }
                    next.items.push(source)
                }
                message
            }
            3 | 4 if args.is_empty() => {
                let s = self.source(id)?;
                let action = if op == 3 {
                    host = Some(s.home.clone());
                    next.selected = id.into();
                    "Utiliser cette adresse sans ouvrir de connexion"
                } else {
                    next.items.retain(|v| v.id != id);
                    if next.selected == id {
                        next.selected.clear()
                    }
                    "Retirer le raccourci local, sans supprimer les données du site"
                };
                format!(
                    "{action} ?\n{} • {}\n{}",
                    s.name,
                    s.home,
                    s.limits.describe()
                )
            }
            5 => {
                let s = next.items.iter_mut().find(|s| s.id == id).ok_or(MISSING)?;
                s.limits = Limits::parse(args)?;
                format!(
                    "Régler les prochaines collectes de {} • {} ?\n{}",
                    s.name,
                    s.home,
                    s.limits.describe()
                )
            }
            6 if args.is_empty() => {
                let mut ids = std::collections::BTreeSet::new();
                if !id.is_empty() {
                    for value in id.split(',').map(str::trim) {
                        if ids.len() >= 100 || !ids.insert(value) {
                            return Err(INVALID_SOURCE);
                        }
                        self.source(value)?;
                    }
                }
                for v in &mut next.items {
                    v.included = ids.contains(v.id.as_str());
                }
                format!(
                    "Retenir {} source(s) pour la campagne ? Les réglages de collecte et la source active restent inchangés. Aucun lancement.\n{}",
                    ids.len(),
                    next.included()
                        .map(|s| s.name.as_str())
                        .collect::<Vec<_>>()
                        .join(", ")
                )
            }
            _ => return Err(help(op)),
        };
        next.revision = self.revision.checked_add(1).ok_or(CHANGED)?;
        next.validate()?;
        Ok(Change { next, prompt, host })
    }
}

pub fn load(base: &Path, role: Role) -> Result<Catalog> {
    require(role, false)?;
    team::make_local(base)?;
    let path = base.join("sources.v1");
    if !path.try_exists().map_err(|_| IO)? {
        return Ok(Catalog::default());
    }
    let catalog: Catalog = decode(&path)?;
    catalog.validate()?;
    Ok(catalog)
}
pub fn save(
    base: &Path,
    role: Role,
    old: &Catalog,
    change: &Change,
    guard: impl Fn() -> bool,
) -> Result<()> {
    require(role, false)?;
    team::make_local(base)?;
    let _lock = team::exclusive(&base.join("sources.lock"))?;
    if &load(base, role)? != old || old.revision.checked_add(1) != Some(change.next.revision) {
        return Err(CHANGED);
    }
    change.next.validate()?;
    if !guard() {
        return Err(CHANGED);
    }
    transfer::preserve(base, old, &guard)?;
    team::write_checked(
        &base.join("sources.v1"),
        &sealed(&change.next)?,
        old.revision > 0,
        || if guard() { Ok(()) } else { Err(CHANGED) },
    )
}
impl Change {
    pub fn report(&self) -> String {
        self.next.list()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    const ROOT: &str = "https://first.example/glpi/";

    #[test]
    fn published_selection_persists_order_updates_no_recipe_and_rejects_stale_requests() {
        let fixture: Vec<serde_json::Value> =
            serde_json::from_str(include_str!("../../../parity/navigation.json")).unwrap();
        assert_eq!(fixture.len(), 4);
        let mut c = Catalog::default();
        for n in 1..=4 {
            c.items.push(Source {
                id: format!("{n:032x}"),
                name: format!("Site {n}"),
                home: format!("https://glpi{n}.example/"),
                limits: Limits::default(),
                included: true,
            })
        }
        let mut old = serde_json::to_value(&c).unwrap();
        old["items"][0].as_object_mut().unwrap().remove("included");
        assert!(serde_json::from_value::<Catalog>(old).unwrap().items[0].included);
        for case in fixture {
            let ids = case["pick"]
                .as_array()
                .unwrap()
                .iter()
                .map(|n| format!("{:032x}", n.as_u64().unwrap()))
                .collect::<Vec<_>>()
                .join(",");
            let next = c.edit(6, &format!("0;{ids}"), "").unwrap().next;
            let stored: Catalog =
                serde_json::from_slice(&serde_json::to_vec(&next).unwrap()).unwrap();
            let flags = stored
                .items
                .iter()
                .map(|item| item.included)
                .collect::<Vec<_>>();
            assert_eq!(serde_json::json!(flags), case["selected"]);
            let expected = case["alerts"]
                .as_array()
                .unwrap()
                .iter()
                .map(|s| s.as_str().unwrap().split(" : ").next().unwrap())
                .collect::<Vec<_>>();
            let names = stored
                .included()
                .map(|v| v.name.as_str())
                .collect::<Vec<_>>();
            assert_eq!(names, expected);
            assert!(stored.edit(6, "0;", "").is_err());
            let recaptured = stored
                .edit(2, &format!("1;{};Nom modifié", stored.items[0].id), ROOT)
                .unwrap();
            assert_eq!(recaptured.next.items[0].included, stored.items[0].included);
            assert_eq!(stored.items[0].home, c.items[0].home);
        }
        let id = &c.items[0].id;
        for bad in [
            format!("0;{id},{id}"),
            format!("0;{id},"),
            "0;absent".to_owned(),
            "0;invalide;autre".to_owned(),
        ] {
            assert!(c.edit(6, &bad, "").is_err())
        }
    }

    #[test]
    fn published_capture_normalize_apply_and_keep_limits() {
        let cases: Vec<serde_json::Value> =
            serde_json::from_str(include_str!("../../../parity/sources.json")).unwrap();
        assert_eq!(cases.len(), 5);
        for case in cases {
            let i = &case["input"];
            let name = i["name"].as_str().unwrap();
            let url = i["url"].as_str().unwrap();
            let id = case["Id"].as_str().unwrap();
            let limits = Limits {
                pages: i["pages"].as_u64().unwrap() as usize,
                rows: i["rows"].as_u64().unwrap() as usize,
                expected: i["expected"].as_u64().map(|n| n as usize),
            };
            if case["Name"] == "" {
                assert!(
                    Catalog::default()
                        .edit(2, &format!("0;;{name}"), url)
                        .is_err()
                );
                continue;
            }
            let mut catalog = Catalog::default();
            catalog.items.push(Source {
                included: false,
                id: id.to_owned(),
                name: "Antérieur".into(),
                home: home(url).unwrap(),
                limits,
            });
            catalog.selected = id.to_owned();
            let capture = catalog.edit(2, &format!("0;{id};{name}"), url).unwrap();
            let saved = capture.next.source(id).unwrap();
            assert_eq!(saved.name, case["Name"]);
            assert_eq!(saved.home, case["Url"]);
            let choice = capture.next.edit(3, &format!("1;{id}"), "").unwrap();
            let host = choice.host.unwrap();
            let actual = choice.next.limits(&host).unwrap();
            assert_eq!(
                serde_json::json!({"PortalUrl":host,"MaxPages":actual.pages,"MaxRows":actual.rows,"ExpectedTotal":actual.expected,"ActiveSourceId":choice.next.selected}),
                case["applied"]
            );
        }
    }
    #[test]
    fn revisions_catalog_ceiling_and_explicit_selection() {
        let mut c = Catalog::default();
        for rev in 0..100 {
            c = c
                .edit(1, &format!("{rev};;Bureau {rev};{ROOT};50;1000;900"), "")
                .unwrap()
                .next;
        }
        assert_eq!(c.items.len(), 100);
        assert!(c.limits(ROOT).is_none());
        assert!(c.edit(2, "100;;Annexe", ROOT).is_err());
        let id = c.items[0].id.clone();
        let change = c.edit(3, &format!("100;{id}"), "").unwrap();
        assert_eq!(change.host.as_deref(), Some(ROOT));
        let c = change.next;
        assert!(c.limits("https://else.example/").is_none());
        let current = c.limits(ROOT).unwrap();
        assert_eq!(current.expected, Some(900));
        assert!(c.edit(4, &format!("100;{id}"), "").is_err());
        assert!(c.edit(3, "101;inconnu", "").is_err());
        let c = c.edit(5, &format!("101;{id};5;91"), "").unwrap().next;
        assert_eq!(c.limits(ROOT).unwrap().expected, None);
        let c = c.edit(4, &format!("102;{id}"), "").unwrap().next;
        assert!(c.selected.is_empty() && c.items.len() == 99 && c.revision == 103);
    }
    #[test]
    fn constraints_never_mark_a_partial_page_complete() {
        let cap = Limits::parse(&["2", "200", "110"]).unwrap();
        assert!(cap.check(1, 100, Some(110), true).is_ok());
        assert!(cap.check(2, 110, None, false).is_ok());
        for (page, end, total, more) in [
            (1, 90, None, false),
            (1, 100, Some(112), true),
            (2, 109, Some(110), true),
            (3, 110, None, false),
            (1, 120, None, false),
        ] {
            assert_eq!(cap.check(page, end, total, more), Err(REFUSE));
        }
        let cap = Limits::parse(&["2", "100"]).unwrap();
        assert!(cap.check(1, 100, None, true).is_err());
        assert!(cap.check(1, 100, None, false).is_ok());
        assert!(cap.check(1, 50, Some(150), true).is_err());
        for raw in ["0;10", "1;0", "1;100001", "5;10;12", "10;11;2;3"] {
            assert!(Limits::parse(&raw.split(';').collect::<Vec<_>>()).is_err())
        }
    }
    #[test]
    fn automation_storage_is_local_versioned_and_never_arms_on_save() {
        let root = std::env::temp_dir().join(format!("glpi-plan-{}", team::guid().unwrap()));
        let mut c = load(&root, Role::Tech).unwrap();
        let mut old = serde_json::to_value(&c).unwrap();
        old.as_object_mut().unwrap().remove("automation");
        assert!(serde_json::from_value::<Catalog>(old).unwrap() == c);
        let mut p = serde_json::to_value(&c.automation).unwrap();
        p["fixedTimes"] = "10:00;14:00".into();
        p["intervalMinutes"] = 0.into();
        p["scheduledExtraction"] = true.into();
        let cmd = format!("0;{p}");
        let update = c.edit(8, &cmd, "").unwrap();
        assert!(save(&root, Role::User, &c, &update, || true).is_err());
        assert_eq!(save(&root, Role::Tech, &c, &update, || false), Err(CHANGED));
        save(&root, Role::Admin, &c, &update, || true).unwrap();
        assert_eq!(save(&root, Role::Tech, &c, &update, || true), Err(CHANGED));
        c = load(&root, Role::Tech).unwrap();
        assert!(c.automation.scheduled_extraction);
        assert!(c.automation_form().unwrap().starts_with("1;"));
        assert!(
            c.automation_form()
                .unwrap()
                .contains("\"intervalMinutes\":5")
        );
        assert!(c.edit(8, &cmd, "").is_err());
        assert!(c.edit(8, "1;{}", "").is_err());
        assert!(c.edit(8, &c.automation_form().unwrap(), "").is_ok());
        p["extra"] = "unknown".into();
        assert!(c.edit(8, &format!("1;{p}"), "").is_err());
        assert!(
            !std::fs::read(root.join("sources.v1"))
                .unwrap()
                .windows(10)
                .any(|s| s == b"fixedTimes")
        );
        std::fs::remove_dir_all(root).unwrap()
    }
    #[test]
    fn private_catalog_guard_and_reopen() {
        for value in [
            "http://host/",
            "https://guest@host/",
            "https://host/front/ticket.php",
            "https://host/glpi/?id=4",
            "https://host/#anchor",
            "https://host/oauth/",
            "https://host/glpi/../",
        ] {
            assert!(home(value).is_err(), "{value}")
        }
        let root = std::env::temp_dir().join(format!("glpi-sources-{}", team::guid().unwrap()));
        assert!(load(&root, Role::User).is_err());
        let c = load(&root, Role::Tech).unwrap();
        let capture = c.edit(2, "0;;Fictif", ROOT).unwrap();
        assert!(save(&root, Role::User, &c, &capture, || true).is_err());
        assert_eq!(
            save(&root, Role::Tech, &c, &capture, || false),
            Err(CHANGED)
        );
        assert!(load(&root, Role::Tech).unwrap().items.is_empty());
        save(&root, Role::Tech, &c, &capture, || true).unwrap();
        assert_eq!(save(&root, Role::Tech, &c, &capture, || true), Err(CHANGED));
        let data = std::fs::read(root.join("sources.v1")).unwrap();
        assert!(!data.windows(6).any(|p| p == b"Fictif"));
        let saved = load(&root, Role::Admin).unwrap();
        assert_eq!(saved.limits(ROOT), Some(Limits::default()));
        assert_eq!(saved.revision, 1);
        std::fs::remove_dir_all(root).unwrap()
    }
}
