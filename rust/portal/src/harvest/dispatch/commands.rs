use super::*;
pub const CHOICES: &[&str] = &[
    "Charge des techniciens",
    "Mon identité locale",
    "Ouvrir une fiche",
    "Enregistrer la fiche",
    "Tickets d’un technicien",
    "Couverture par demi-journée",
    "Simuler une relève",
    "Exporter les charges CSV",
    "Scénario en cours",
    "Date et nom du scénario",
    "Proposer une affectation",
    "Retirer une proposition",
    "Recommander un technicien",
    "Préparer la relève",
    "Exporter le scénario CSV",
    "Périmètre et identité",
    "Ma journée sur le relevé",
    "Relève des tickets actifs",
    "Pannes possibles du jour",
];
pub fn help(op: usize) -> &'static str {
    match op {
        0 => {
            "Relevé complet avec la colonne Technicien. Les affectations partagées figurent sur plusieurs fiches. Le total est dédoublonné."
        }
        1 => {
            "Révision ; clé du technicien (ou - pour effacer le choix local). Ne change aucun droit."
        }
        2 => {
            "Clé du technicien. Le formulaire s’ouvre dans la saisie. Modifiez le JSON puis choisissez Enregistrer la fiche."
        }
        3 => {
            "Première ligne • révision ; clé. Deuxième ligne • fiche JSON. Jours de 0 (dimanche) à 6, heures en minutes depuis minuit. Dates AAAA-MM-JJ."
        }
        4 => {
            "Clé ; filtre facultatif (tous, actifs, inconnus, partagés) ; décalage facultatif. Pages de 100 tickets."
        }
        5 => "AAAA-MM-JJ ; jours (1 à 31) ; secteur ; compétence facultative",
        6 => {
            "Clé de la personne à remplacer ; compétences facultatives séparées par ; . Choisissez d’abord la date du scénario."
        }
        7 | 14 => "Chemin complet d’un nouveau fichier .csv en clair sur ce poste",
        8 => {
            "Les charges sont recalculées depuis les titres vérifiés. Si une proposition est périmée, retirez-la par numéro."
        }
        9 => {
            "Révision ; AAAA-MM-JJ ; nom du scénario. Retirez les propositions avant de changer de date."
        }
        10 => {
            "Révision ; ticket actif ; clé du technicien ; minutes ; note facultative. Remplace la proposition précédente."
        }
        11 => "Révision ; ticket de la proposition à retirer",
        12 => {
            "Ticket actif ; compétences facultatives séparées par ; . Définissez la date du scénario au préalable."
        }
        13 => {
            "Révision ; clé de la personne à remplacer ; compétences facultatives. Simulez d’abord la relève. Aucune écriture réseau."
        }
        15 => {
            "Identité locale et techniciens présents dans le relevé. Le choix de la personne ne change pas les droits."
        }
        16 => {
            "Vue ; recherche facultative ; page à partir de 1. Vues • jour, moi, file, épingles, rappels, dossiers. Exemple • jour;VPN;1"
        }
        17 => {
            "Horizon en heures (1 à 72, par défaut 12) ; page à partir de 1. Tickets actifs suivis ou affectés au technicien choisi."
        }
        18 => {
            "Sur la date du relevé, regrouper les signalements par service explicite, lieu et heure. Ajoutez les colonnes Service et Date d’ouverture. La description est facultative."
        }
        _ => LOCAL,
    }
}
pub struct Outcome {
    pub report: String,
    pub form: Option<String>,
    pub export: Option<(String, Vec<u8>)>,
}
const FORMAT: &str = "Vérifiez les champs séparés par des points-virgules dans l’aide de l’action.";
fn number(s: &str) -> Result<u64> {
    s.parse().map_err(|_| FORMAT)
}
fn brief(who: &str, t: &Tech) -> String {
    let ratio = t
        .percent()
        .map(|p| format!(" • {p:.1}% de l’objectif"))
        .unwrap_or_default();
    format!(
        "{}{} • {} actifs{} • {} inconnus • {} partagés • {} min",
        if t.pref.favorite { "★ " } else { "" },
        who,
        optional(t.count()),
        ratio,
        t.unknown,
        t.multiple,
        optional(t.before.middle)
    )
}
impl Team<'_> {
    fn export(&self, b: &Book, plan: bool) -> Result<Vec<u8>> {
        let mut csv = String::from("\u{feff}");
        if plan {
            day(&b.date)?;
            self.forecast(b, None)?;
            csv_row(
                &mut csv,
                &[
                    "Scénario local",
                    "Date",
                    "ID",
                    "Titre",
                    "Secteur",
                    "Catégorie",
                    "Actuels",
                    "Proposition",
                    "Minutes",
                    "Note",
                ],
            )?;
            for (&id, p) in &b.proposals {
                let i = self.ids[&id];
                csv_row(
                    &mut csv,
                    &[
                        &b.name,
                        &b.date,
                        &id.to_string(),
                        &self.run.entries()[i].title,
                        &self.run.locations[i],
                        &self.run.categories[i],
                        &self.owners[i].join(", "),
                        &p.tech,
                        &p.minutes.to_string(),
                        &p.note,
                    ],
                )?
            }
        } else {
            csv_row(
                &mut csv,
                &[
                    "Technicien",
                    "Tickets",
                    "Actifs",
                    "Inconnus",
                    "Partagés",
                    "Objectif",
                    "Charge en minutes",
                ],
            )?;
            for t in self.people.values() {
                csv_row(
                    &mut csv,
                    &[
                        &t.name,
                        &t.rows.len().to_string(),
                        &optional(t.count()),
                        &t.unknown.to_string(),
                        &t.multiple.to_string(),
                        &optional(t.pref.active_target),
                        &optional(t.before.middle),
                    ],
                )?
            }
        }
        Ok(csv.into_bytes())
    }
    fn plan(&self, b: &Book, out: &mut String) -> Result<()> {
        if b.date.is_empty() {
            out.push_str("Définissez la date du scénario.");
            return Ok(());
        }
        let d = day(&b.date)?;
        for (&id, p) in &b.proposals {
            let fresh = self
                .ids
                .get(&id)
                .is_some_and(|&i| self.evidence(i).ok().as_ref() == Some(&p.evidence))
                && self.people.contains_key(&p.tech);
            writeln!(
                out,
                "#{id} → {} • {} min {}",
                p.tech,
                p.minutes,
                if fresh { "" } else { "• périmé" }
            )
            .unwrap();
        }
        let Ok(loads) = self.forecast(b, None) else {
            out.push_str(MOVED);
            return Ok(());
        };
        for (k, t) in &self.people {
            let (after, n) = loads[k];
            writeln!(out,"{k} • {} → {} min • fourchette {} à {} • capacité {} • {n} propositions • {} statuts inconnus",optional(t.before.middle),optional(after.middle),optional(after.low),optional(after.high),optional(t.pref.capacity(d)[2]),t.unknown).unwrap()
        }
        Ok(())
    }
}
impl Book {
    pub fn command(&mut self, run: &Run, op: usize, input: &str) -> Result<Outcome> {
        let team = Team::new(run, self)?;
        if input.len() > 256 * 1024 {
            return Err(FORMAT);
        }
        let (header, body) = if op == 3 {
            input.split_once('\n').ok_or(FORMAT)?
        } else {
            (input, "")
        };
        let parts = header.split(';').map(str::trim).collect::<Vec<_>>();
        let mut a = parts.as_slice();
        if matches!(op, 1 | 3 | 9 | 10 | 11 | 13) {
            if number(a[0])? != self.revision {
                return Err(STALE);
            }
            a = &a[1..];
        }
        if a.len() > 51 {
            return Err(FORMAT);
        }
        let mut out = String::new();
        let mut form = None;
        let mut export = None;
        match (op, a) {
            (0, _) => {
                writeln!(out,"{} tickets distincts • {} techniciens • {} sans technicien. Ne pas additionner les lignes partagées.",team.ids.len(),team.people.len(),team.owners.iter().filter(|v|v.is_empty()).count()).unwrap();
                for (k, t) in &team.people {
                    writeln!(
                        out,
                        "{}{}",
                        if *k == self.me { "Moi • " } else { "" },
                        brief(k, t)
                    )
                    .unwrap()
                }
            }
            (1, [raw]) => {
                self.me = if *raw == "-" {
                    String::new()
                } else {
                    let k = key(raw);
                    team.tech(&k)?;
                    k
                };
                writeln!(out, "Mon choix local • {}", self.me).unwrap()
            }
            (2, [raw]) => {
                let k = key(raw);
                let t = team.tech(&k)?;
                let json = serde_json::to_string_pretty(&t.pref).map_err(|_| INVALID)?;
                form = Some(format!(
                    "{};{k}\r\n{}",
                    self.revision,
                    json.replace('\n', "\r\n")
                ));
                writeln!(out, "{}\n{}", brief(&k, t), help(3)).unwrap()
            }
            (3, [raw]) => {
                let k = key(raw);
                team.tech(&k)?;
                let mut pref: Preference = analytics::parse(body.trim().as_bytes(), 256 * 1024)?;
                pref.clean()?;
                writeln!(
                    out,
                    "Fiche de {k} • {} compétences • {} plages • {} exceptions • {} modèles",
                    pref.skills.len(),
                    pref.work_periods.len(),
                    pref.capacity_days.len(),
                    pref.category_estimates.len()
                )
                .unwrap();
                self.preferences.insert(k, pref);
            }
            (4, [raw, rest @ ..]) if rest.len() <= 2 => {
                let k = key(raw);
                let t = team.tech(&k)?;
                let filter = rest.first().copied().unwrap_or("tous");
                let offset = rest.get(1).map(|s| number(s)).transpose()?.unwrap_or(0);
                if offset > 100000 || !matches!(filter, "tous" | "actifs" | "inconnus" | "partagés")
                {
                    return Err(FORMAT);
                }
                writeln!(out, "{}", brief(&k, t)).unwrap();
                for &i in t
                    .rows
                    .iter()
                    .filter(|&&i| match filter {
                        "actifs" => (1..=4).contains(&status(&run.entries()[i].status)),
                        "inconnus" => status(&run.entries()[i].status) == 0,
                        "partagés" => team.owners[i].len() > 1,
                        _ => true,
                    })
                    .skip(offset as usize)
                    .take(100)
                {
                    let e = &run.entries()[i];
                    writeln!(
                        out,
                        "#{} • {} • {} • {} • {}",
                        e.id, e.title, e.status, run.locations[i], run.categories[i]
                    )
                    .unwrap()
                }
            }
            (5, [date, n, sector, rest @ ..]) if rest.len() <= 1 && valid_label(sector, 160) => {
                let first = day(date)?;
                let days = number(n)?;
                if !(1..=31).contains(&days) {
                    return Err(BAD);
                }
                out.push_str(
                    "Capacité déclarée et partagée entre secteurs. Présence non vérifiée.\n",
                );
                for j in 0..days {
                    let d = first + chrono::Duration::days(j as i64);
                    for (part, label) in ["Matin", "Après-midi"].iter().enumerate() {
                        let (names, n) =
                            team.coverage(d, part, sector, rest.first().unwrap_or(&""));
                        writeln!(out, "{d} • {label} • {} min • {names}", optional(n)).unwrap()
                    }
                }
            }
            (6 | 13, [raw, skills @ ..]) => {
                let k = key(raw);
                let mut simulated = self.clone();
                let result = team.handover(&mut simulated, &k, skills)?;
                let changes = simulated.proposals.len() - self.proposals.len();
                writeln!(
                    out,
                    "Relève de {k} • {changes} propositions nouvelles\n{result}"
                )
                .unwrap();
                if op == 13 {
                    self.proposals = simulated.proposals
                }
            }
            (7 | 14, _) => {
                export = Some((input.into(), team.export(self, op == 14)?));
                out.push_str("Fichier CSV en clair. Les notes de scénario figurent dans l’export du scénario.")
            }
            (8, _) => team.plan(self, &mut out)?,
            (9, [date, name]) => {
                day(date)?;
                if !self.proposals.is_empty() && self.date != *date {
                    return Err("Retirez les propositions avant de changer de date.");
                }
                self.date = date.to_string();
                self.name = name.to_string()
            }
            (10, [sid, raw, m, rest @ ..]) if rest.len() <= 1 => {
                let id = number(sid)?;
                let i = team.active(id)?;
                let k = key(raw);
                let t = team.tech(&k)?;
                let minutes = m.parse::<u32>().map_err(|_| BAD)?;
                let cap = t.pref.capacity(day(&self.date)?)[2];
                if cap == Some(0) || !(1..=10080).contains(&minutes) {
                    return Err(BAD);
                }
                let p = Proposal {
                    tech: k.clone(),
                    minutes,
                    note: rest.first().unwrap_or(&"").to_string(),
                    evidence: team.evidence(i)?,
                };
                let mut loads = team.forecast(self, Some(id))?;
                team.apply(&mut loads, id, &p)?;
                let after = loads[&k].0.middle;
                writeln!(
                    out,
                    "#{id} → {k} • {minutes} min • charge {} / capacité {} min",
                    optional(after),
                    optional(cap)
                )
                .unwrap();
                if !matches!((after,cap),(Some(x),Some(y)) if x<=y) || t.unknown > 0 {
                    out.push_str("Attention, capacité dépassée ou incertaine.")
                }
                self.proposals.insert(id, p);
            }
            (11, [sid]) => {
                let id = number(sid)?;
                self.proposals.remove(&id).ok_or(MOVED)?;
                writeln!(out, "Proposition #{id} retirée").unwrap()
            }
            (12, [sid, skills @ ..]) => {
                let id = number(sid)?;
                let i = team.active(id)?;
                let loads = team.forecast(self, Some(id))?;
                out.push_str("Selon les déclarations, sans garantie de présence ni de capacité suffisante.\n");
                for r in team.rank(i, day(&self.date)?, skills, &loads) {
                    let t = team.tech(r.who)?;
                    writeln!(out,"{} • {} • score {} • charge {} / capacité {} min • intervention {} min • {} statuts inconnus",r.who,if r.eligible{"candidat"}else{"écarté"},r.score,optional(r.load),optional(r.cap),optional(t.pref.estimate(&run.categories[i]).middle),t.unknown).unwrap()
                }
            }
            _ => return Err(FORMAT),
        }
        self.check(&self.key)?;
        if out.len() > 1_000_000 {
            return Err("Réduisez le relevé pour afficher ces résultats.");
        }
        let report = format!(
            "{LOCAL}\nRévision de départ {} • {} • {}\n{out}",
            self.revision, self.date, self.name
        )
        .replace('\n', "\r\n");
        Ok(Outcome {
            report,
            form,
            export,
        })
    }
}
