//! The availability of each metric and the quality warnings belong to the
//! entire observation. Only its row list is intersected with the selected scope.
use super::*;

pub(super) struct Report {
    pub rows: [Vec<usize>; 7],
    pub metrics: Vec<Value>,
    pub warnings: Vec<String>,
    pub grain: &'static str,
}

const DATES: [(&str, usize); 5] = [
    ("created", 4),
    ("updated", 3),
    ("resolved", 20),
    ("closed", 15),
    ("due", 21),
];

fn warnings(file: &LocalFileState, session: &Value, complete: bool) -> Vec<String> {
    let mut list = Vec::new();
    for text in session["warnings"]
        .as_array()
        .into_iter()
        .flatten()
        .filter_map(Value::as_str)
    {
        if list.len() == 5 {
            return list;
        }
        if !list.iter().any(|s| s == text) {
            list.push(text.to_owned())
        }
    }
    let count = file.table.rows().len();
    let expected = session["expectedTotal"]
        .as_u64()
        .and_then(|n| usize::try_from(n).ok());
    if !complete || expected.is_some_and(|n| n != count) {
        let q = &session["quality"];
        let received = q["receptionComplete"] == true
            && q["sourceRows"] == count
            && q["expectedRows"] == session["expectedTotal"];
        let warning = if received {
            "Toutes les lignes annoncées sont chargées. Les réserves de contrôle restent à vérifier avant une comparaison historique."
        } else {
            "Périmètre incomplet ou non confirmé : les statistiques décrivent uniquement les lignes récupérées."
        };
        list.push(warning.to_owned());
    }
    if let Some(n) = expected.filter(|n| *n != count) {
        list.push(format!(
            "Total annoncé {} ; lignes récupérées {}.",
            grouped(n),
            grouped(count)
        ));
    }
    let bindings = file.mapping.bindings(&file.table.headers);
    for column in &bindings {
        let reason = match column.state {
            "ambiguous" => "plusieurs colonnes possibles",
            "missing-override" => "colonne configurée absente",
            _ => continue,
        };
        list.push(format!(
            "{} : {reason}. À régler dans les correspondances.",
            column.label
        ))
    }
    let settings = file.mapping.interpretation();
    for column in &bindings {
        if matches!(column.state, "configured-normalized" | "configured-alias")
            && let Some(previous) = settings["columnMappings"][column.key].as_str()
        {
            list.push(format!("{} : correspondance « {previous} » reprise sur le libellé équivalent « {} ». Le réglage enregistré est conservé.",column.label,column.header));
        }
    }
    list
}

#[derive(Default)]
struct DateIssues {
    invalid: [usize; 5],
    future: [usize; 5],
    seen_invalid: Vec<usize>,
    seen_future: Vec<usize>,
    inconsistent: usize,
}
impl DateIssues {
    fn parse(
        &mut self,
        file: &LocalFileState,
        d: &Source<'_>,
        row: usize,
        offset: FixedOffset,
    ) -> [Option<NaiveDateTime>; 5] {
        let dates = DATES.map(|(role, k)| {
            let col = d.mapped[k]?;
            let value = file
                .mapping
                .normalize(role, file.table.rows()[row][col].trim());
            if value.is_empty() {
                return None;
            }
            let i = match k {
                4 => 0,
                3 => 1,
                20 => 2,
                15 => 3,
                _ => 4,
            };
            let Some(at) = file.mapping.date_at(value, offset) else {
                if matches!(
                    mapping::norm(value).as_str(),
                    "" | "0"
                        | "aucun"
                        | "aucune"
                        | "none"
                        | "null"
                        | "non renseigne"
                        | "non renseignee"
                        | "non attribue"
                        | "non attribuee"
                        | "non affecte"
                        | "non affectee"
                        | "n a"
                        | "n d"
                ) {
                    return None;
                }
                if self.invalid[i] == 0 {
                    self.seen_invalid.push(i)
                }
                self.invalid[i] += 1;
                return None;
            };
            if k != 21 && at > d.opened {
                if self.future[i] == 0 {
                    self.seen_future.push(i)
                }
                self.future[i] += 1;
                return None;
            }
            Some(at)
        });
        let [created, updated, resolved, closed, _] = dates;
        let earlier = |x: Option<NaiveDateTime>, y| x.zip(y).is_some_and(|(x, y)| x < y);
        if earlier(updated, created)
            || earlier(resolved, created)
            || earlier(closed, created)
            || earlier(closed, resolved)
        {
            self.inconsistent += 1;
        }
        dates
    }
    fn append(&self, out: &mut Vec<String>) {
        let label = |i: usize| {
            mapping::ROLES
                .iter()
                .find(|r| r.key == DATES[i].0)
                .map_or(DATES[i].0, |r| r.label.as_str())
        };
        for &i in &self.seen_invalid {
            out.push(format!(
                "{} : {} valeurs non interprétables, exclues des calculs de date.",
                label(i),
                grouped(self.invalid[i])
            ))
        }
        for &i in &self.seen_future {
            out.push(format!(
                "{} : {} dates futures, exclues des calculs historiques.",
                label(i),
                grouped(self.future[i])
            ))
        }
    }
}

pub(super) fn read(
    file: &LocalFileState,
    d: &Source<'_>,
    activity: &Activity,
    session: &Value,
    offset: FixedOffset,
    allowed: &[bool],
) -> Report {
    let mut warnings = warnings(file, session, d.complete);
    let mut rows: [Vec<usize>; 7] = Default::default();
    let mut ids = BTreeMap::new();
    let mut missing = 0;
    let mut unknown = 0;
    let mut active = 0;
    let mut issues = DateIssues::default();
    let mut sample = [false; 7];
    for (i, &included) in allowed.iter().enumerate() {
        if d.mapped[0].is_some() {
            let id = file.mapping.normalize("id", d.cell(i, 0).trim());
            match glpi_pilot::ticket::normalize_id(id) {
                Some(id) if !d.cell(i, 0).contains('\u{2007}') => {
                    *ids.entry(id).or_insert(0usize) += 1
                }
                _ => missing += 1,
            }
        }
        let [created, updated, _, _, due] = issues.parse(file, d, i, offset);
        let status = crate::signals::status(d.cell(i, 2));
        if status == 0 {
            unknown += 1
        }
        if !matches!(status, 1..=4) {
            continue;
        }
        active += 1;
        let updated = updated.filter(|t| created.is_none_or(|opened| opened <= *t));
        let recognized = d.eligible(i, "high");
        sample[1] |= recognized;
        sample[2] |= due.is_some();
        sample[3] |= updated.is_some();
        sample[4] |= created.is_some();
        if !included {
            continue;
        }
        let flags = [
            true,
            recognized && d.local_metric(i, "high").unwrap_or(false),
            due.is_some_and(|v| status != 4 && v < d.opened),
            updated.is_some_and(|v| (d.opened - v).num_days() >= d.days(false)),
            created.is_some_and(|v| (d.opened - v).num_days() >= d.days(true)),
            status == 4,
            activity.unassigned.binary_search(&i).is_ok(),
        ];
        for (bucket, flag) in rows.iter_mut().zip(flags) {
            if flag {
                bucket.push(i)
            }
        }
    }

    issues.append(&mut warnings);
    if d.mapped[2].is_some() && unknown > 0 {
        warnings.push(format!("{} statuts absents ou non reconnus ; ces lignes ne sont classées ni actives ni terminées.",grouped(unknown)));
    }
    let duplicate = ids.values().filter(|n| **n > 1).sum::<usize>();
    if duplicate > 0 {
        warnings.push(format!("{} lignes partagent un identifiant avec une autre ligne. Aucun dédoublonnage implicite ; les totaux comptent des occurrences.",grouped(duplicate)));
    }
    if missing > 0 {
        warnings.push(format!(
            "{} identifiants absents ou non numériques ; le nombre de tickets uniques est partiel.",
            grouped(missing)
        ));
    }
    if issues.inconsistent > 0 {
        warnings.push(format!("{} lignes présentent une chronologie ouverture/modification/résolution/clôture incohérente ; les durées invalides sont exclues.",grouped(issues.inconsistent)));
    }
    warnings.truncate(5);
    let grain = if d.mapped[0].is_some() && duplicate == 0 && missing == 0 {
        "tickets"
    } else {
        "lignes"
    };
    let known = d.mapped[2].is_some() && (allowed.is_empty() || unknown < allowed.len());
    let titles = [
        "Actifs".to_owned(),
        "Priorités hautes actives".to_owned(),
        "Échéance dépassée".to_owned(),
        format!("Sans modification ≥ {} j", d.days(false)),
        format!("Ouverts depuis ≥ {} j", d.days(true)),
        "En attente".to_owned(),
        "Sans technicien".to_owned(),
    ];
    let metrics=METRICS.iter().enumerate().map(|(i,k)|{
        let available=match i{
            0|5=>known,
            6=>d.mapped[7].is_some(),
            _=>known && d.mapped[[2,5,21,3,4,2,7][i]].is_some() && (active==0||sample[i])
        };
        let explanation=if i==6{"Tickets actifs sans technicien renseigné dans la colonne d’affectation du relevé."}
            else{EXPLANATIONS[[1,3,4,6,5,2][i]]};
        json!({"key":k,"label":titles[i],"value":available.then_some(rows[i].len()),"unit":grain,"explanation":explanation})
    }).collect();
    Report {
        rows,
        metrics,
        warnings,
        grain,
    }
}
