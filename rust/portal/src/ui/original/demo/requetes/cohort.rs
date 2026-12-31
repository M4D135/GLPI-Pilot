//! Population of a 6.4 query. Keep source indices even when the ticket ID is
//! repeated. Never interpret a user-provided "Repérage ville" column as evidence.
use super::super::tableaux::participation::is_missing;
use super::*;
use crate::signals::status;
use glpi_pilot::copies::lists::mapping::norm;

const NO_PROBE: &str = "Les colonnes ou sondes nécessaires ne sont pas disponibles.";
const CITIES: &str = "Ville inférée uniquement à partir des noms et variantes configurés présents dans le titre, sans validation géographique. Les états sont exclusifs et portent sur les lignes de ce périmètre.";
fn location(s: &str) -> Option<&'static str> {
    match s {
        "Reconnue" => Some("city-matched"),
        "Non repérée" => Some("city-unmatched"),
        "Ambiguë" => Some("city-ambiguous"),
        "Titre indisponible" => Some("city-no-title"),
        "Commune non renseignée" => Some("site-without-city"),
        _ => None,
    }
}

impl QueryDef {
    pub(super) fn base_label(&self) -> &str {
        catalog()["bases"]
            .as_array()
            .and_then(|b| b.iter().find(|v| v["key"] == self.base_probe))
            .and_then(|v| v["label"].as_str())
            .unwrap_or(&self.base_probe)
    }
    pub(super) fn base_note(&self, instant: &str) -> String {
        let old = self.mapping.as_ref().map_or(30, |m| m.days(true));
        let stale = self.mapping.as_ref().map_or(7, |m| m.days(false));
        match self.base_probe.as_str(){
    "total"=>"Toutes les lignes récupérées ; aucun filtre de l’aperçu appliqué.".into(),
    "unassigned" if self.bindings.as_ref().is_some_and(|b| b.contains_key("assignee")&&b.contains_key("group"))=>"Actifs sans technicien et sans groupe renseignés.".into(),
    "unassigned"=>"Une seule dimension d’affectation est disponible ; l’autre reste inconnue.".into(),
    "city-matched"=>format!("{CITIES} Une seule ville correspond au titre."),
    "city-unmatched"=>format!("{CITIES} Le titre est présent, mais aucun nom ou alias configuré ne correspond."),
    "city-ambiguous"=>format!("{CITIES} Plusieurs villes correspondent : aucune n’est choisie arbitrairement."),
    "city-no-title"=>format!("{CITIES} La colonne de titre est absente ou ambiguë, ou sa valeur est vide sur cette ligne."),
    "active"=>"Nouveau, en cours attribué/planifié ou en attente. Les statuts inconnus sont exclus.".into(),
"new"=>"Statut Nouveau parmi les statuts reconnus.".into(),
"processing"=>"En cours attribué ou planifié parmi les statuts reconnus.".into(),
"pending"=>"Inclus dans les actifs reconnus. Comme dans GLPI, un ticket en attente n’est jamais compté en retard.".into(),
"resolved"=>"Statut Résolu parmi les statuts reconnus au moment du relevé.".into(),
"closed"=>"Statut Clos parmi les statuts reconnus au moment du relevé.".into(),
"unknown-status"=>"Statut vide ou non reconnu ; aucune hypothèse sur son état.".into(),
"high"=>"Haute, très haute ou majeure, parmi les actifs dont la priorité est reconnue.".into(),
"major"=>"Priorité majeure GLPI (niveau 6).".into(),
"high-urgency"|"high-impact"=>"Niveaux haut et très haut de ce champ, parmi les actifs. L’urgence et l’impact sont distincts de la priorité et ne la remplacent pas.".into(),
"without-technician"=>"Aucun technicien renseigné dans la colonne d’affectation ; un groupe peut être présent.".into(),
"without-group"=>"Aucun groupe renseigné dans la colonne d’affectation ; un technicien peut être présent.".into(),
"multi-technician"=>"Au moins deux identités distinctes dans une cellule d’affectation. Retours à la ligne, points-virgules et barres entourées d’espaces séparent les noms ; virgules et espaces ordinaires ne sont pas découpés.".into(),
"overdue"=>"Date d’échéance affichée antérieure à l’heure du calcul, hors tickets en attente, comme GLPI. Échéances absentes exclues. Indication calendaire, pas un verdict de conformité SLA.".into(),
"soon"=>"Actifs avec échéance comprise entre maintenant et la fin de la fenêtre configurée.".into(),
"stale"=>"Ancienneté de la dernière modification disponible ; cela ne prouve pas une absence de travail.".into(),
"old"=>"Âge calendaire des actifs dont la date d’ouverture est valide.".into(),
"active-no-due"=>"Cellule d’échéance vide ou explicitement non renseignée. Une date illisible n’est pas comptée comme absente ; consulter Qualité de l’échéance.".into(),
"due-today"=>format!("Calculé au {instant}. Actifs ayant une échéance pendant le jour civil du calcul, de 00:00 inclus au lendemain exclu. Inclut les échéances déjà passées aujourd’hui."),
"due-tomorrow"=>format!("Calculé au {instant}. Actifs ayant une échéance pendant le prochain jour civil, dans le fuseau de référence du calcul."),
"due-week"=>format!("Calculé au {instant}. Échéances à venir jusqu’au lundi suivant à 00:00 exclu. Les échéances déjà dépassées sont exclues. Semaine calendaire du lundi au dimanche."),
"new-unassigned"=>"Statut Nouveau, aucun technicien et aucun groupe renseignés. Les deux colonnes d’affectation sont requises.".into(),
"high-overdue"=>format!("Calculé au {instant}. Intersection priorité haute à majeure et échéance passée. Échantillon : actifs avec priorité reconnue et échéance lisible. Indication calendaire, pas un verdict SLA."),
"high-stale"=>format!("Calculé au {instant}. Intersection priorité haute à majeure et dernière modification depuis au moins {stale} jours. Échantillon : actifs avec priorité et modification exploitables ; ce n’est pas une preuve d’absence de travail."),
"pending-old"=>format!("Calculé au {instant}. Statut actuellement En attente, ouverture depuis au moins {old} jours. L’âge est celui du ticket ; la date de passage en attente n’est pas connue."),
"pending-stale"=>format!("Calculé au {instant}. Statut actuellement En attente, dernière modification exploitable depuis au moins {stale} jours. Ce n’est ni la durée en attente ni une preuve d’inactivité."),
"new-stale"=>format!("Calculé au {instant}. Statut Nouveau et dernière modification exploitable depuis au moins {stale} jours. Les dates futures ou antérieures à l’ouverture connue sont exclues."),
"high-without-technician"=>"Actifs en priorité haute, très haute ou majeure, sans technicien nommé. Un groupe peut être affecté. Échantillon : actifs dont la priorité est reconnue.".into(),
"overdue-without-technician"=>format!("Calculé au {instant}. Actifs à échéance calendaire dépassée sans technicien nommé. Un groupe peut être présent. Les pauses et calendriers SLA ne sont pas interprétés."),
"group-only"=>"Un groupe est renseigné mais aucun technicien n’est nommé. Cela ne signifie pas que le ticket n’est pas pris en charge par l’équipe.".into(),
"planned-overdue"=>format!("Calculé au {instant}. Statut En cours (planifié) et échéance affichée dépassée. L’échéance n’est pas la date prévue d’intervention ; aucune planification de tâche n’est déduite."),
"old-without-technician"=>format!("Calculé au {instant}. Actifs ouverts depuis au moins {old} jours, sans technicien nommé. Âge calendaire depuis une ouverture lisible ; un groupe peut être affecté."),
"active-no-category"=>"Actifs reconnus dont la catégorie est vide ou explicitement non renseignée.".into(),
"resolved-aging"=>format!("Calculé au {instant}. Statut actuellement Résolu et date de résolution depuis au moins {stale} jours. La règle de clôture automatique et l’état d’approbation ne sont pas connus."),
"resolved-no-date"=>"Statut actuellement Résolu avec une cellule de résolution vide ou explicitement non renseignée. Les valeurs illisibles sont suivies séparément, pas assimilées à des dates absentes.".into(),
"high-incidents"=>"Actifs de type Incident en priorité haute, très haute ou majeure. Les types et priorités non reconnus sont exclus.".into(),
"missing-category"=>"Toutes les lignes du périmètre dont la catégorie est vide ou explicitement non renseignée.".into(),
"missing-requester"=>"Toutes les lignes du périmètre dont le demandeur est vide ou explicitement non renseigné.".into(),
"duplicate"=>"Toutes les occurrences des identifiants présents plusieurs fois.".into(),
"missing-id"=>"Identifiant absent, non numérique ou nul.".into(),
"invalid-dates"=>"Au moins une date non vide ne respecte pas le format configuré. Une ligne compte une seule fois, même si plusieurs champs sont illisibles. Les cellules vides et les chronologies incohérentes sont suivies séparément.".into(),
"future-dates"=>format!("Calculé au {instant}. Au moins une date d’ouverture, modification, résolution ou clôture se trouve après l’heure du calcul et est exclue des calculs historiques. Une échéance future est normale et n’entre pas dans cette sonde."),
"inconsistent-dates"=>"Modification, résolution ou clôture antérieure à l’ouverture, ou clôture antérieure à la résolution. Échantillon : lignes avec au moins une paire de dates comparable. Chaque durée utilise seulement ses paires valides.".into(),
"active-incidents"=>"Actifs dont le type est Incident (ou code GLPI 1). Les types absents et personnalisés sont exclus.".into(),
"active-requests"=>"Actifs dont le type est Demande / Request (ou code GLPI 2). Les types absents et personnalisés sont exclus.".into(),
    _=>NO_PROBE.into()
    }
    }
}

fn id(value: &str) -> Option<String> {
    // Dashboard IDs admit only three grouping spaces, ticket::normalize_id
    // also tolerates U+2007 inside GLPI links.
    if value.trim().contains('\u{2007}') {
        return None;
    }
    glpi_pilot::ticket::normalize_id(value)
}
fn level(raw: &str, priority: bool) -> u8 {
    match norm(raw).as_str() {
        "1" | "tres basse" | "very low" => 1,
        "2" | "basse" | "low" => 2,
        "3" | "moyenne" | "medium" => 3,
        "4" | "haute" | "high" => 4,
        "5" | "tres haute" | "very high" => 5,
        "6" | "majeure" | "major" if priority => 6,
        "tres bas" if !priority => 1,
        "bas" if !priority => 2,
        "moyen" if !priority => 3,
        "haut" if !priority => 4,
        "tres haut" if !priority => 5,
        _ => 0,
    }
}
const DATES: [&str; 5] = ["created", "updated", "resolved", "closed", "due"];
fn can_measure(k: &str, has: impl Fn(&str) -> bool) -> bool {
    match k {
        "total" => true,
        "duplicate" | "missing-id" => has("id"),
        "missing-category" => has("category"),
        "missing-requester" => has("requester"),
        "invalid-dates" => DATES.into_iter().any(has),
        "future-dates" => DATES.into_iter().take(4).any(has),
        "inconsistent-dates" => {
            has("created") && (has("updated") || has("resolved") || has("closed"))
                || has("resolved") && has("closed")
        }
        _ if !has("status") => false,
        "active" | "new" | "processing" | "pending" | "resolved" | "closed" | "unknown-status" => {
            true
        }
        "high" | "major" => has("priority"),
        "high-urgency" => has("urgency"),
        "high-impact" => has("impact"),
        "unassigned" => has("assignee") || has("group"),
        "without-technician" | "multi-technician" => has("assignee"),
        "without-group" => has("group"),
        "new-unassigned" | "group-only" => has("assignee") && has("group"),
        "active-no-category" => has("category"),
        "active-incidents" | "active-requests" => has("type"),
        "high-incidents" => has("type") && has("priority"),
        "old" | "pending-old" => has("created"),
        "stale" | "new-stale" | "pending-stale" => has("updated"),
        "resolved-aging" | "resolved-no-date" => has("resolved"),
        "high-overdue" => has("priority") && has("due"),
        "high-stale" => has("priority") && has("updated"),
        "high-without-technician" => has("priority") && has("assignee"),
        "old-without-technician" => has("created") && has("assignee"),
        "overdue-without-technician" => has("due") && has("assignee"),
        "overdue" | "soon" | "due-today" | "due-tomorrow" | "due-week" | "active-no-due"
        | "planned-overdue" => has("due"),
        _ => false,
    }
}
impl View<'_> {
    pub(super) fn prepare(
        &self,
        def: &mut QueryDef,
        params: &BTreeMap<String, String>,
        at: NaiveDateTime,
        scope: Option<&[usize]>,
    ) -> Result<(), String> {
        let table = self.table.ok_or(EMPTY)?;
        let mapping = self.mapping.ok_or(EMPTY)?;
        def.mapping = Some(mapping.clone());
        def.literals = Some(mapping.quality_dates());
        def.bindings = Some(mapping.indices(&table.headers));
        def.overflow.set(false);
        let b = def.bindings.as_ref().ok_or(BAD)?;
        let rows = table.rows();
        let indices = scope.map_or_else(|| (0..rows.len()).collect::<Vec<_>>(), <[usize]>::to_vec);
        let k = def.base_probe.as_str();
        let cell = |i: usize, key: &str| -> &str {
            let raw = b
                .get(key)
                .and_then(|&j| rows.get(i)?.get(j))
                .map_or("", |s| s.trim());
            mapping.query_value(key, raw)
        };
        let mut seen = HashSet::new();
        def.grain = if b.contains_key("id")
            && indices
                .iter()
                .all(|&i| id(cell(i, "id")).is_some_and(|n| seen.insert(n)))
        {
            "tickets"
        } else {
            "lignes"
        };
        let instant = at
            .and_local_timezone(def.offset)
            .single()
            .ok_or(BAD)?
            .format("%d/%m/%Y %H:%M:%S %:z")
            .to_string();
        let unavailable = |detail: &str| {
            format!(
                "La base « {} » est indisponible. {detail}",
                def.base_label()
            )
        };
        let cohort = if k.starts_with("city-") {
            let j = self.session["queryTerrainWidth"]
                .as_u64()
                .and_then(|u| usize::try_from(u).ok())
                .and_then(|w| w.checked_add(1))
                .filter(|&j| j < table.headers.len())
                .ok_or_else(|| unavailable(NO_PROBE))?;
            let mut selected = vec![];
            for i in indices {
                let tag=rows[i].get(j).and_then(|s|location(s)).ok_or_else(||unavailable("Le repérage des villes ne couvre pas exactement les indices de ce tableau de bord."))?;
                if tag == k {
                    selected.push(i)
                }
            }
            selected
        } else {
            let error = || unavailable(&def.base_note(&instant));
            if !can_measure(k, |key| b.contains_key(key)) {
                return Err(error());
            }
            match k {
                "total" => indices,
                "duplicate" => {
                    let mut labels = HashMap::new();
                    let mut groups: Vec<Vec<usize>> = vec![];
                    for i in indices {
                        if let Some(key) = id(cell(i, "id")) {
                            let slot = *labels.entry(key).or_insert_with(|| {
                                groups.push(Vec::new());
                                groups.len() - 1
                            });
                            groups[slot].push(i)
                        }
                    }
                    groups
                        .into_iter()
                        .filter(|v| v.len() > 1)
                        .flatten()
                        .collect()
                }
                "missing-id" => indices
                    .into_iter()
                    .filter(|&i| id(cell(i, "id")).is_none())
                    .collect(),
                "missing-category" | "missing-requester" => indices
                    .into_iter()
                    .filter(|&i| is_missing(cell(i, &k[8..])))
                    .collect(),
                "invalid-dates" | "future-dates" | "inconsistent-dates" => {
                    let mut observed = indices.is_empty();
                    let mut selected = vec![];
                    for i in indices {
                        let mut invalid = false;
                        let mut future = false;
                        let mut present = false;
                        let mut history = false;
                        let [created, updated, resolved, closed, _] = DATES.map(|key| {
                            let raw = cell(i, key);
                            if is_missing(raw) {
                                return None;
                            }
                            present = true;
                            let Some(d) = def.source_date(raw) else {
                                invalid = true;
                                return None;
                            };
                            if key != "due" {
                                history = true;
                                if d > at {
                                    future = true;
                                    return None;
                                }
                            }
                            Some(d)
                        });
                        let pairs = [
                            (created, updated),
                            (created, resolved),
                            (created, closed),
                            (resolved, closed),
                        ];
                        let (sample, hit) = match k {
                            "invalid-dates" => (present, invalid),
                            "future-dates" => (history, future),
                            _ => (
                                pairs.iter().any(|(l, r)| l.is_some() && r.is_some()),
                                pairs
                                    .iter()
                                    .any(|&(l, r)| r.zip(l).is_some_and(|(x, y)| x < y)),
                            ),
                        };
                        observed |= sample;
                        if hit {
                            selected.push(i)
                        }
                    }
                    if !observed {
                        return Err(error());
                    }
                    selected
                }
                _ => {
                    let mut known = indices.is_empty() || k == "unknown-status";
                    let mut relevant = false;
                    let mut measured = false;
                    let mut selected = vec![];
                    let mut incident = false;
                    let mut incident_priority = false;
                    let old_days = mapping.days(true);
                    let stale_days = mapping.days(false);
                    let soon_hours = mapping.query_hours();
                    for i in indices {
                        let raw = |key| cell(i, key);
                        let s = status(raw("status"));
                        known |= s != 0;
                        let active = (1..=4).contains(&s);
                        let no_tech = || mapping.query_members(raw("assignee")).is_empty();
                        let unassigned = || no_tech() && is_missing(raw("group"));
                        let high = || level(raw("priority"), true);
                        let date = |key| def.source_date(raw(key)).filter(|&d| d <= at);
                        let mut sample = |ok: bool| {
                            relevant = true;
                            measured |= ok;
                            ok
                        };
                        let hit = match k {
                            "active" => active,
                            "new" => s == 1,
                            "processing" => s == 2 || s == 3,
                            "pending" => s == 4,
                            "resolved" => s == 5,
                            "closed" => s == 6,
                            "unknown-status" => s == 0,
                            "resolved-no-date" => s == 5 && is_missing(raw("resolved")),
                            "resolved-aging" if s == 5 => {
                                let d = date("resolved")
                                    .filter(|&d| date("created").is_none_or(|x| x <= d));
                                sample(d.is_some())
                                    && d.is_some_and(|x| (at - x).num_days() >= stale_days)
                            }
                            _ if !active => false,
                            "unassigned" => unassigned(),
                            "new-unassigned" => s == 1 && unassigned(),
                            "without-group" => mapping.query_members(raw("group")).is_empty(),
                            "without-technician" => no_tech(),
                            "multi-technician" => mapping.query_members(raw("assignee")).len() > 1,
                            "group-only" => no_tech() && !is_missing(raw("group")),
                            "active-no-category" => is_missing(raw("category")),
                            "active-incidents" | "active-requests" | "high-incidents" => {
                                let ty = norm(raw("type"));
                                let case = matches!(ty.as_str(), "1" | "incident");
                                let request = matches!(ty.as_str(), "2" | "demande" | "request");
                                incident |= case;
                                incident_priority |= case && high() != 0;
                                sample(case || request)
                                    && match k {
                                        "active-incidents" => case,
                                        "active-requests" => request,
                                        _ => case && high() >= 4,
                                    }
                            }
                            "high"
                            | "major"
                            | "high-without-technician"
                            | "high-urgency"
                            | "high-impact" => {
                                let n = match k {
                                    "high-urgency" => level(raw("urgency"), false),
                                    "high-impact" => level(raw("impact"), false),
                                    _ => high(),
                                };
                                sample(n != 0)
                                    && n >= 4
                                    && (k != "major" || n == 6)
                                    && (k != "high-without-technician" || no_tech())
                            }
                            "pending-old" | "old" | "old-without-technician"
                                if k != "pending-old" || s == 4 =>
                            {
                                let d = date("created");
                                sample(d.is_some())
                                    && d.is_some_and(|x| (at - x).num_days() >= old_days)
                                    && (k != "old-without-technician" || no_tech())
                            }
                            "pending-stale" if s != 4 => false,
                            "new-stale" if s != 1 => false,
                            "stale" | "pending-stale" | "new-stale" | "high-stale" => {
                                let d = date("updated")
                                    .filter(|&d| date("created").is_none_or(|x| x <= d));
                                sample(d.is_some() && (k != "high-stale" || high() != 0))
                                    && d.is_some_and(|x| (at - x).num_days() >= stale_days)
                                    && (k != "high-stale" || high() >= 4)
                            }
                            "active-no-due" => is_missing(raw("due")),
                            "planned-overdue" if s != 3 => false,
                            "overdue"
                            | "overdue-without-technician"
                            | "high-overdue"
                            | "planned-overdue"
                            | "soon"
                            | "due-today"
                            | "due-tomorrow"
                            | "due-week" => {
                                let d = def.source_date(raw("due"));
                                sample(d.is_some() && (k != "high-overdue" || high() != 0))
                                    && d.is_some_and(|dt| {
                                        let days = (dt.date() - at.date()).num_days();
                                        match k {
                                            "soon" => {
                                                dt >= at && dt - at <= Duration::hours(soon_hours)
                                            }
                                            "due-today" => days == 0,
                                            "due-tomorrow" => days == 1,
                                            "due-week" => {
                                                dt >= at
                                                    && days
                                                        < 7 - i64::from(
                                                            at.weekday().num_days_from_monday(),
                                                        )
                                            }
                                            _ => {
                                                dt < at
                                                    && s != 4
                                                    && (k != "overdue-without-technician"
                                                        || no_tech())
                                                    && (k != "high-overdue" || high() >= 4)
                                            }
                                        }
                                    })
                            }
                            _ => false,
                        };
                        if hit {
                            selected.push(i)
                        }
                    }
                    if !known
                        || relevant && !measured
                        || k == "high-incidents" && incident && !incident_priority
                    {
                        return Err(error());
                    }
                    selected
                }
            }
        };
        def.cohort = Some(cohort);
        def.check_inputs(&table.headers, params)
    }
}
