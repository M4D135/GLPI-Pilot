use super::*;
use crate::history::csv_row;

pub const CHOICES: &[&str] = &[
    "État et brouillon",
    "Tournées enregistrées",
    "Panier • parcourir et chercher",
    "Panier • ajouter ou retirer",
    "Créer depuis le panier",
    "Créer depuis une recherche",
    "Ouvrir une tournée",
    "Journée et horaires",
    "Étapes • détail",
    "Étapes • durée et affectation",
    "Étapes • déplacer",
    "Étapes • ordre par proximité",
    "Calculer les horaires",
    "Simuler un retard",
    "Capacité par personne et par jour",
    "Répartir entre techniciens",
    "Vérifier les tickets et lieux",
    "Reconstruire les étapes",
    "Comparer deux scénarios",
    "Enregistrer la tournée",
    "Dupliquer",
    "Supprimer une tournée",
    "Changer d’état",
    "Visites du jour",
    "Coordonnées d’un lieu",
    "Exporter le planning CSV",
    "Projection • regrouper les lieux",
    "Projection • déplacer un lieu",
    "Projection • mémoriser l’ordre",
    "Projection • exporter en CSV",
    "Historique de la tournée",
    "Répartir sur plusieurs jours",
    "Fermer le brouillon",
    "Exporter le calendrier ICS",
    "Créer un briefing imprimable",
    "Vérifier le départ",
    "Comparer avec l’agenda d’équipe",
    "Partager une tournée enregistrée…",
];
pub fn help(op: usize) -> &'static str {
    match op {
        0 => {
            "Commencez par une collecte vérifiée. Le panier et le brouillon restent dans cette session. Enregistrez avant d’effacer le relevé ou de vous déconnecter."
        }
        1 | 8 => "Décalage facultatif. Pages de 50 éléments.",
        2 => "Recherche facultative ; décalage. Un signe + indique une sélection.",
        3 => {
            "Ajouter des numéros séparés par des virgules. Pour retirer, saisir retirer;101,102. Pour repartir de zéro, saisir vider."
        }
        4 => "Nom ; date AAAA-MM-JJ ; technicien. Les tickets d’un même lieu forment une étape.",
        5 => "Nom ; date AAAA-MM-JJ ; technicien ; recherche sur le relevé.",
        37 => {
            "Identifiant de tournée ; fuseau horaire (exemple • Europe/Paris). Prépare une contribution. Vérifiez le registre et publiez depuis Équipe."
        }
        6 | 21 => "Identifiant de la tournée enregistrée visible dans la liste.",
        7 => "Nom ; début ; fin ; minutes de retour. Exemple • Secteur sud;08:30;17:30;15",
        9 => {
            "Étape ; technicien ; date ; durée ; trajet ; au plus tôt ; au plus tard ; verrou oui ou non. Exemple • 1;Alice;2026-10-26;30;15;09:00;11:00;non"
        }
        10 | 27 => "Position à partir de 1 ; déplacement de -1 ou 1.",
        11 => {
            "La première étape est conservée. Ordre approché à vol d’oiseau. Aucune étape verrouillée ne peut être déplacée."
        }
        12 => {
            "Heures locales du planning, trajets saisis, aucune information de trafic. Les ouvertures des sites et l’agenda ne sont pas consultés."
        }
        13 => {
            "Numéro d’étape ; minutes de retard de 1 à 1 440. La simulation ne modifie pas le brouillon."
        }
        14 => {
            "Minutes disponibles après trajets, attentes et interventions. Aucun créneau d’agenda réservé."
        }
        15 => {
            "Techniciens séparés par des virgules. Équilibrage par durée de travail et trajet. Les étapes verrouillées restent en place."
        }
        16 => {
            "Vérifier les tickets de la tournée sur le relevé courant. Une absence ne prouve pas une suppression."
        }
        17 => {
            "actualiser, retirer-terminés ou retirer-absents. Les étapes verrouillées restent protégées."
        }
        18 => "Identifiant de la tournée enregistrée à comparer au brouillon.",
        19 => "Enregistrer le brouillon sur ce poste avec les numéros de tickets et les étapes.",
        20 => "Nom de la copie. Le nouvel exemplaire revient au brouillon.",
        22 => {
            "prête, effectuée ou brouillon ; motif. Enregistrer ensuite pour conserver le changement."
        }
        23 => "Date AAAA-MM-JJ ; technicien facultatif. Consulte les tournées enregistrées.",
        24 => "Nom exact et unique du lieu dans le référentiel local.",
        25 | 29 => "Chemin absolu vers un nouveau fichier .csv sur disque local. Export en clair.",
        26 => {
            "Par défaut, tickets actifs du relevé. Saisir tous pour inclure les tickets terminés. L’ordre mémorisé passe en premier."
        }
        28 => "Conserver l’ordre des lieux projetés sur ce poste.",
        30 => "Changements d’état du brouillon, limités aux 100 derniers.",
        31 => {
            "Première date ; nombre de jours consécutifs (1–31) ; techniciens séparés par des virgules. Contrôlez les dates, week-ends compris."
        }
        33 => {
            "Chemin absolu vers un nouveau fichier .ics ; fuseau horaire IANA obligatoire. Exemple • Europe/Paris. Export en clair."
        }
        34 => {
            "Chemin absolu vers un nouveau fichier .html local. Horaires, lieux, techniciens et numéros de tickets en clair."
        }
        36 => {
            "Indiquez le fuseau IANA de la tournée (exemple • Europe/Paris). Vérification indicative des horaires et des trajets sur le registre local."
        }
        35 => {
            "Comparer les visites et les tickets avec le dernier briefing exporté dans cette session."
        }
        _ => {
            "Abandonner le brouillon de la session. Les tournées enregistrées restent disponibles."
        }
    }
}
const PROJECTION: &str = "Recalculez la projection pour la carte actuelle.";
const DIRTY: &str = "Enregistrez ou fermez le brouillon modifié avant d’en ouvrir un autre.";
pub struct Outcome {
    pub report: String,
    pub export: Option<(String, Vec<u8>)>,
    pub confirm: bool,
}

fn number(s: &str) -> Result<usize> {
    s.parse().map_err(|_| BAD)
}
fn index(s: &str, len: usize) -> Result<usize> {
    number(s)?.checked_sub(1).filter(|n| *n < len).ok_or(BAD)
}
fn offset(s: &str) -> Result<usize> {
    if s.is_empty() { Ok(0) } else { number(s) }
}
fn opt(s: &str) -> Result<Option<u32>> {
    if s.is_empty() {
        Ok(None)
    } else {
        minutes(s).map(Some)
    }
}
fn label(t: &Tour) -> String {
    format!(
        "{} • {} • {} • {} • {} étapes • {} tickets",
        t.id,
        t.name,
        t.date,
        t.state.label(),
        t.stops.len(),
        t.baseline.len()
    )
}
fn summary(t: &Tour) -> String {
    let mut out = format!(
        "{}\r\n{} – {} • retour {} min",
        label(t),
        clock(t.begin),
        clock(t.end),
        t.back
    );
    for ((date, who), l) in t.schedule(None).loads {
        let _ = write!(
            out,
            "\r\n{date} • {who} • {} interventions • travail {} min • trajets {} min • attente {} min • fin {}{}",
            l.visits,
            l.work,
            l.travel,
            l.wait,
            clock(l.finish),
            if l.outside { " • HORS JOURNÉE" } else { "" }
        );
    }
    out
}
fn schedule_report(t: &Tour, src: &Source<'_>, delay: Option<(usize, u32)>) -> String {
    let mut out = label(t);
    let schedule = t.schedule(delay);
    let changes = src.changes(t);
    if !changes.is_empty() {
        let _ = write!(
            out,
            "\r\nAttention • {} tickets à rapprocher du relevé actuel.",
            changes.len()
        );
    }
    for (i, (s, v)) in t.stops.iter().zip(&schedule.visits).enumerate() {
        let _ = write!(
            out,
            "\r\n{} • {} • {} • {} • arrivée {} • {} – {} • attente {} min{}",
            i + 1,
            s.date,
            s.tech,
            src.name(&s.place),
            clock(v.arrival),
            clock(v.start),
            clock(v.finish),
            v.start - v.arrival,
            if v.late { " • RETARD" } else { "" }
        );
    }
    for ((date, who), l) in schedule.loads {
        let _ = write!(
            out,
            "\r\n{date} • {who} • fin avec retour {} • solde {} min",
            clock(l.finish),
            t.end as i64 - l.finish as i64
        );
    }
    out.push_str("\r\nTrajets saisis. Horaires locaux sans réservation ni consultation des indisponibilités.");
    out
}
impl Source<'_> {
    fn name(&self, key: &str) -> &str {
        self.sites
            .get(key)
            .map_or("Lieu absent", |p| p.name.as_str())
    }
    fn order(&self, t: &mut Tour) -> Result<()> {
        if t.stops.iter().any(|s| s.locked) {
            return Err(LOCK);
        }
        let coords = |s: &Stop| {
            self.sites
                .get(s.place.as_str())
                .filter(|p| p.lat.is_some() && p.lon.is_some())
                .copied()
                .ok_or(PLACE)
        };
        for s in &t.stops {
            coords(s)?;
        }
        for i in 1..t.stops.len() {
            let a = coords(&t.stops[i - 1])?;
            let mut nearest = i;
            let mut best = f64::INFINITY;
            for j in i..t.stops.len() {
                let km = atlas::distance(&[a.clone(), coords(&t.stops[j])?.clone()]);
                if km < best {
                    best = km;
                    nearest = j
                }
            }
            t.stops.swap(i, nearest);
        }
        t.edit();
        Ok(())
    }
    pub(super) fn csv(&self, t: &Tour) -> Result<Vec<u8>> {
        if !self.changes(t).is_empty() {
            return Err(SHIFT);
        }
        let mut out = String::from("\u{feff}");
        csv_row(
            &mut out,
            &[
                "Tournée",
                "État",
                "Date",
                "Étape",
                "Lieu",
                "Technicien",
                "Tickets",
                "Trajet (min)",
                "Début",
                "Fin",
                "Attente (min)",
                "Dépassement",
            ],
        )?;
        for (i, (s, v)) in t.stops.iter().zip(t.schedule(None).visits).enumerate() {
            csv_row(
                &mut out,
                &[
                    &t.name,
                    t.state.label(),
                    &s.date,
                    &(i + 1).to_string(),
                    self.name(&s.place),
                    &s.tech,
                    &s.ids
                        .iter()
                        .map(u64::to_string)
                        .collect::<Vec<_>>()
                        .join(", "),
                    &s.travel.to_string(),
                    &clock(v.start),
                    &clock(v.finish),
                    &(v.start - v.arrival).to_string(),
                    if v.late || v.finish > t.end {
                        "Oui"
                    } else {
                        "Non"
                    },
                ],
            )?;
        }
        Ok(out.into_bytes())
    }
}
impl Tour {
    // Bounded first-fit. Do not split a visit or move a protected visit.
    pub(super) fn spread(&self, date: &str, n: usize, technicians: &str) -> Result<Self> {
        day(date)?;
        if !(1..=31).contains(&n) {
            return Err(BAD);
        }
        let start = NaiveDate::parse_from_str(date, "%Y-%m-%d").map_err(|_| BAD)?;
        let people = technicians
            .split(',')
            .map(person)
            .collect::<Result<BTreeSet<_>>>()?;
        if people.is_empty() || people.len() > 32 {
            return Err(BAD);
        }
        let mut free = BTreeMap::new();
        for d in 0..n {
            let date = day(&(start + chrono::Duration::days(d as i64)).to_string())?;
            for who in &people {
                free.insert((date.clone(), who.clone()), self.begin);
            }
        }
        let mut result = self.clone();
        for s in &mut result.stops {
            let choice = free
                .iter()
                .filter_map(|((d, p), &cur)| {
                    if s.locked && (&s.date != d || &s.tech != p) {
                        return None;
                    }
                    let finish = (cur + s.travel).max(s.earliest.unwrap_or(0)) + s.work;
                    (finish + self.back <= self.end && finish <= s.latest.unwrap_or(1439))
                        .then_some((d.clone(), finish, p.clone()))
                })
                .min()
                .ok_or(CAP)?;
            (s.date, s.tech) = (choice.0, choice.2);
            free.insert((s.date.clone(), s.tech.clone()), choice.1);
        }
        result.date = date.into();
        result.edit();
        Ok(result)
    }
}
impl Desk {
    pub fn command(
        &mut self,
        run: &Run,
        atlas: &Atlas,
        book: &mut Book,
        op: usize,
        input: &str,
        today: &str,
    ) -> Result<Outcome> {
        let src = Source::new(run, atlas)?;
        let map = crate::document::hash(serde_json::to_vec(&atlas.places).map_err(|_| INVALID)?);
        let mut export = None;
        let mut confirm = false;
        let fields = input.split(';').map(str::trim).collect::<Vec<_>>();
        let part = |i| fields.get(i).copied().unwrap_or("");
        let a = part(0);
        let b = part(1);
        if matches!(op, 4..=6 | 20) && self.dirty {
            return Err(DIRTY);
        }
        let mut out = String::new();
        match op {
            0 => {
                out = format!(
                    "Tournées enregistrées • {} • R{} • panier • {} tickets",
                    book.saved.len(),
                    book.revision,
                    self.selected.len()
                );
                if let Some(t) = &self.draft {
                    let _ = write!(
                        out,
                        "\r\n{}\r\n{}",
                        if self.dirty {
                            "Modifications en attente"
                        } else {
                            "Version enregistrée"
                        },
                        summary(t)
                    );
                }
            }
            1 => {
                let start = offset(a)?;
                out = format!("{} tournées • décalage {start}", book.saved.len());
                for t in book.saved.iter().skip(start).take(50) {
                    let _ = write!(out, "\r\n{}", label(t));
                }
            }
            2 => {
                let hits = src.hits(a)?;
                let start = offset(b)?;
                out = format!(
                    "{} tickets • {} sélectionnés",
                    hits.len(),
                    self.selected.len()
                );
                for id in hits.into_iter().skip(start).take(50) {
                    let i = src.row(id)?;
                    let _ = write!(
                        out,
                        "\r\n{}#{id} • {} • {}",
                        if self.selected.contains(&id) { "+" } else { "" },
                        src.run.entries[i].title,
                        src.run.locations[i]
                    );
                }
            }
            3 => {
                if input == "vider" {
                    self.selected.clear()
                } else {
                    let remove = a == "retirer";
                    if !remove && fields.len() > 1 || fields.len() > 2 {
                        return Err(BAD);
                    }
                    let mut next = self.selected.clone();
                    for raw in if remove { b } else { a }.split(',') {
                        let id = glpi_pilot::connector::read_id(raw).map_err(|_| BAD)?;
                        src.row(id)?;
                        if remove {
                            next.remove(&id);
                        } else {
                            next.insert(id);
                        }
                        if next.len() > 2000 {
                            return Err(LIMIT);
                        }
                    }
                    self.selected = next;
                }
                out = format!(
                    "Panier de tournée • {} ticket{}",
                    self.selected.len(),
                    if self.selected.len() == 1 { "" } else { "s" }
                );
            }
            4 | 5 | 6 | 20 => {
                let t = match op {
                    4 => src.create(
                        &self.selected.iter().copied().collect::<Vec<_>>(),
                        a,
                        b,
                        part(2),
                    )?,
                    5 if !part(3).is_empty() => src.create(&src.hits(part(3))?, a, b, part(2))?,
                    6 => book.find(a)?.clone(),
                    20 => self.current()?.duplicate(a)?,
                    _ => return Err(BAD),
                };
                self.dirty = op != 6;
                self.baseline = Some(book.revision);
                out = summary(&t);
                self.draft = Some(t);
            }
            7 | 9..=11 | 15 | 17 | 22 | 31 => {
                let mut t = self.current()?.clone();
                match op {
                    7 => {
                        tag(a)?;
                        t.name = a.into();
                        t.begin = minutes(b)?;
                        t.end = minutes(part(2))?;
                        t.back = part(3).parse().map_err(|_| BAD)?;
                        t.edit();
                    }
                    9 => {
                        let i = index(a, t.stops.len())?;
                        let s = &mut t.stops[i];
                        let locked = match part(7) {
                            "oui" => true,
                            "non" => false,
                            _ => return Err(BAD),
                        };
                        let mut updated = s.clone();
                        updated.tech = person(b)?;
                        updated.date = day(part(2))?;
                        updated.work = part(3).parse().map_err(|_| BAD)?;
                        updated.travel = part(4).parse().map_err(|_| BAD)?;
                        updated.earliest = opt(part(5))?;
                        updated.latest = opt(part(6))?;
                        updated.locked = locked;
                        if s.locked {
                            let mut unlocked = s.clone();
                            unlocked.locked = false;
                            if updated != unlocked {
                                return Err(LOCK);
                            }
                        }
                        *s = updated;
                        t.edit();
                    }
                    10 => {
                        let i = index(a, t.stops.len())?;
                        t.shift(i, b.parse().map_err(|_| BAD)?)?;
                    }
                    11 => src.order(&mut t)?,
                    15 => t.allocate(a)?,
                    17 => {
                        if !matches!(a, "actualiser" | "retirer-terminés" | "retirer-absents") {
                            return Err(BAD);
                        }
                        t = src.rebuild(&t, a == "retirer-terminés", a == "retirer-absents")?;
                        confirm = true;
                    }
                    22 => {
                        let state = match plain(a).as_str() {
                            "prete" => State::Ready,
                            "effectuee" => State::Done,
                            "brouillon" => State::Draft,
                            _ => return Err(BAD),
                        };
                        t.transition(&src, state, b, today)?;
                        confirm = true;
                    }
                    31 => t = t.spread(a, number(b)?, part(2))?,
                    _ => unreachable!(),
                }
                t.validate()?;
                out = summary(&t);
                self.dirty |= self.draft.as_ref() != Some(&t);
                self.draft = Some(t);
            }
            8 => {
                let t = self.current()?;
                out = label(t);
                for (i, s) in t.stops.iter().enumerate().skip(offset(a)?).take(50) {
                    let _ = write!(
                        out,
                        "\r\n{} • {} • {} • {} • {} min + trajet {} min • {} – {} • {} • {:?}",
                        i + 1,
                        src.name(&s.place),
                        s.date,
                        s.tech,
                        s.work,
                        s.travel,
                        s.earliest.map(clock).unwrap_or_default(),
                        s.latest.map(clock).unwrap_or_default(),
                        if s.locked { "verrouillée" } else { "libre" },
                        s.ids
                    );
                }
            }
            12 | 13 => {
                let t = self.current()?;
                let delay = if op == 13 {
                    let n = b.parse::<u32>().map_err(|_| BAD)?;
                    if !(1..=1440).contains(&n) {
                        return Err(BAD);
                    }
                    Some((index(a, t.stops.len())?, n))
                } else {
                    None
                };
                out = schedule_report(t, &src, delay);
            }
            14 => {
                let t = self.current()?;
                for ((date, who), l) in t.schedule(None).loads {
                    let _ = write!(
                        out,
                        "{date} • {who} • {} min sur {} • solde {} min\r\n",
                        l.finish - t.begin,
                        t.end - t.begin,
                        t.end as i64 - l.finish as i64
                    );
                }
            }
            16 => {
                let changes = src.changes(self.current()?);
                out = format!(
                    "{} écarts. Une absence ne prouve pas une suppression.",
                    changes.len()
                );
                for (id, why) in changes {
                    let _ = write!(out, "\r\n#{id} • {why}");
                }
            }
            18 => {
                out = format!(
                    "Version enregistrée\r\n{}\r\n\r\nVersion de travail\r\n{}",
                    summary(book.find(a)?),
                    summary(self.current()?)
                )
            }
            19 => {
                if self.baseline != Some(book.revision) {
                    return Err(STALE);
                }
                let t = self.current()?;
                if !src.changes(t).is_empty() {
                    return Err(SHIFT);
                }
                book.keep(t)?;
                out = format!("Enregistrer sur ce poste • {}", label(t));
                self.dirty = false;
            }
            21 => {
                if self.dirty {
                    return Err(DIRTY);
                }
                out = format!("Retirer de ce poste • {}", label(book.find(a)?));
                book.saved.retain(|t| t.id != a);
                if self.draft.as_ref().is_some_and(|t| t.id == a) {
                    self.draft = None;
                    self.baseline = None
                }
            }
            23 => {
                let d = day(a)?;
                let who = if b.is_empty() { None } else { Some(person(b)?) };
                out = format!("Visites enregistrées du {d}");
                let mut items = book
                    .saved
                    .iter()
                    .filter(|t| t.stops.iter().any(|s| s.date == d))
                    .collect::<Vec<_>>();
                items.sort_by_key(|t| (t.begin, &t.name));
                for t in items {
                    for s in t
                        .stops
                        .iter()
                        .filter(|s| s.date == d && who.as_ref().is_none_or(|w| w == &s.tech))
                    {
                        let _ = write!(
                            out,
                            "\r\n{} • {} • {} • {} • {:?}",
                            t.name,
                            t.state.label(),
                            s.tech,
                            src.name(&s.place),
                            s.ids
                        );
                    }
                }
            }
            24 => {
                let p = src.names.get(&plain(a)).copied().flatten().ok_or(PLACE)?;
                out = match (p.lat, p.lon) {
                    (Some(x), Some(y)) => format!("{} • {x:.6} • {y:.6}", p.name),
                    _ => return Err("Coordonnées manquantes."),
                };
            }
            25 => {
                let t = self.current()?;
                export = Some((a.into(), src.csv(t)?));
                out = format!(
                    "{} • export des noms de lieux, techniciens, horaires et numéros de tickets",
                    label(t)
                );
            }
            26..=29 => {
                if op == 26 {
                    if !matches!(a, "" | "tous") {
                        return Err(BAD);
                    }
                    let mut counts = BTreeMap::new();
                    let mut unknown = 0;
                    let mut excluded = 0;
                    for (i, e) in run.entries.iter().enumerate() {
                        if a != "tous" && !matches!(status(&e.status), 1..=4) {
                            excluded += 1;
                            continue;
                        }
                        if let Ok(p) = src.site(i) {
                            *counts.entry(p.id.clone()).or_insert(0usize) += 1
                        } else {
                            unknown += 1
                        }
                    }
                    if counts.len() > 500 {
                        return Err(LIMIT);
                    }
                    self.projection = counts.into_iter().collect();
                    self.projection.sort_by_key(|(id, _)| {
                        (
                            book.order
                                .iter()
                                .position(|k| k == id)
                                .unwrap_or(usize::MAX),
                            plain(src.name(id)),
                        )
                    });
                    self.map = map.clone();
                    let _ = write!(
                        out,
                        "{unknown} lieux absents ou ambigus • {excluded} tickets écartés\r\n"
                    );
                }
                if self.map != map {
                    return Err(PROJECTION);
                }
                if self.projection.is_empty() && op != 26 {
                    return Err(PROJECTION);
                }
                if op == 27 {
                    let i = index(a, self.projection.len())?;
                    let d = match b {
                        "1" => 1,
                        "-1" => -1,
                        _ => return Err(BAD),
                    };
                    if let Some(j) = i
                        .checked_add_signed(d)
                        .filter(|&j| j < self.projection.len())
                    {
                        self.projection.swap(i, j)
                    }
                }
                if op == 28 {
                    book.order = self.projection.iter().map(|(id, _)| id.clone()).collect();
                }
                let mut csv = String::from("\u{feff}");
                csv_row(&mut csv, &["Étape", "Lieu", "Tickets"])?;
                for (i, (key, n)) in self.projection.iter().enumerate() {
                    let name = src.name(key);
                    let _ = write!(out, "{} • {name} • {n} tickets\r\n", i + 1);
                    if op == 29 {
                        csv_row(&mut csv, &[&(i + 1).to_string(), name, &n.to_string()])?;
                    }
                }
                if op == 29 {
                    export = Some((a.into(), csv.into_bytes()))
                }
            }
            30 => {
                out = format!(
                    "{}\r\n{}",
                    label(self.current()?),
                    self.current()?.history.join("\r\n")
                )
            }
            33 => {
                let t = self.current()?;
                export = Some((a.into(), t.calendar(&src, b)?));
                out = format!(
                    "{} • fuseau {b} • lieux, techniciens et numéros de tickets",
                    label(t)
                );
            }
            34 | 35 => {
                let t = self.current()?;
                let hash = crate::document::hash(serde_json::to_vec(t).map_err(|_| INVALID)?);
                if op == 35 {
                    let (_, saved) =
                        self.briefing.as_ref().filter(|(id, _)| id == &t.id).ok_or(
                            "Aucun briefing exporté dans cette session pour cette tournée.",
                        )?;
                    let changes = src.changes(t);
                    out = format!(
                        "Planning {} • {} écarts de tickets ou lieux sur le relevé courant. Vérifiez la date de collecte.",
                        if saved == &hash {
                            "identique"
                        } else {
                            "modifié"
                        },
                        changes.len()
                    );
                    for (id, state) in changes {
                        let _ = write!(out, "\r\n#{id} • {state}");
                    }
                } else {
                    if !src.changes(t).is_empty() {
                        return Err(SHIFT);
                    }
                    let mut body = schedule_report(t, &src, None);
                    for (n, s) in t.stops.iter().enumerate() {
                        let _ = write!(
                            body,
                            "\r\nÉtape {} • {} • tickets {:?}",
                            n + 1,
                            src.name(&s.place),
                            s.ids
                        );
                    }
                    export = Some((a.into(), crate::ical::printable(&t.name, &body)?));
                    out = format!(
                        "{} • briefing avec noms, lieux, horaires et numéros de tickets",
                        label(t)
                    );
                    self.briefing = Some((t.id.clone(), hash));
                }
            }
            32 => {
                confirm = self.dirty;
                self.draft = None;
                self.dirty = false;
                self.baseline = None;
                out = "Fermer le brouillon de la session".into()
            }
            _ => return Err(BAD),
        }
        if out.len() > 512 * 1024 {
            return Err("Résultat trop volumineux. Réduisez la sélection.");
        }
        Ok(Outcome {
            report: out,
            export,
            confirm,
        })
    }
    pub fn advance(&mut self, old: u64) -> Result<()> {
        if self.baseline == Some(old) {
            self.baseline = Some(old.checked_add(1).ok_or(BAD)?)
        }
        Ok(())
    }
}
