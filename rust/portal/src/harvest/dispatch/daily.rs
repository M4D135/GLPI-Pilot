//! Same-scope views over a verified collection. The personal join uses only
//! queue, pin and reminder metadata, never a saved title, draft or note.
use super::super::{DESCRIPTION, DUE, SERVICE, column, location};
use super::*;
use crate::{conversations::date, desk::DayItem};
use chrono::{DateTime, NaiveDateTime, Timelike};
use glpi_pilot::day::DayFacts;
const USAGE: &str = "Vérifiez la vue, la recherche, la page ou l’horizon de relève.";
type Personal = BTreeMap<u64, DayItem>;
fn normalized(s: &str) -> String {
    plain(s)
        .split(|c: char| !c.is_alphanumeric())
        .filter(|v| !v.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}
fn missing(s: &str) -> bool {
    matches!(
        normalized(s).as_str(),
        "" | "0"
            | "aucun"
            | "aucune"
            | "none"
            | "null"
            | "inconnu"
            | "non renseigne"
            | "n a"
            | "n d"
    )
}
fn when(raw: &str) -> Option<NaiveDateTime> {
    let s = raw.trim();
    if let Ok(d) = DateTime::parse_from_rfc3339(s) {
        return Some(d.naive_local());
    }
    for format in ["%Y-%m-%d", "%d/%m/%Y", "%d-%m-%Y", "%d.%m.%Y"] {
        for suffix in [" %H:%M", " %H:%M:%S%.f", "T%H:%M", "T%H:%M:%S%.f"] {
            if let Ok(d) = NaiveDateTime::parse_from_str(s, &format!("{format}{suffix}")) {
                return Some(d);
            }
        }
    }
    None
}
fn due(raw: &str) -> Option<i64> {
    if let Ok(d) = DateTime::parse_from_rfc3339(raw) {
        return Some(d.timestamp());
    }
    let d = when(raw)?;
    crate::schedule::parse(&d.format("%Y-%m-%dT%H:%M").to_string())
        .ok()?
        .checked_add(i64::from(d.second()))
}
fn clue(w: &str) -> Option<&'static str> {
    Some(match w {
        "lent" | "lente" | "lenteurs" | "lenteur" | "ralenti" | "ralentissement"
        | "ralentissements" | "rame" => "Lenteurs",
        "inaccessible" | "indisponible" | "panne" | "coupe" | "coupure" | "coupures"
        | "injoignable" | "indisponibilite" => "Indisponibilité",
        "deconnexion" | "deconnecte" | "deconnexions" | "instable" | "intermittent" => {
            "Déconnexions"
        }
        "authentification" | "login" | "identification" | "identifiants" | "password" => {
            "Authentification"
        }
        "impression" | "imprime" | "imprimer" => "Impression",
        "plantage" | "plante" | "crash" | "fige" | "freeze" => "Blocage de l’application",
        "403" => "Erreur 403",
        "404" => "Erreur 404",
        "500" => "Erreur 500",
        "502" => "Erreur 502",
        "503" => "Erreur 503",
        "504" => "Erreur 504",
        _ => return None,
    })
}
fn terms(t: &str) -> impl Iterator<Item = &str> {
    t.split_whitespace().filter(|w| {
        w.encode_utf16().count() >= 4
            && !matches!(
                *w,
                "avec" | "dans" | "pour" | "plus" | "depuis" | "probleme" | "demande" | "ticket"
            )
    })
}
fn evidence(
    run: &Run,
    group: &[(Option<NaiveDateTime>, usize)],
    report: &mut String,
) -> Result<()> {
    let mut hints = BTreeMap::<_, Vec<u64>>::new();
    let mut counts = BTreeMap::<String, usize>::new();
    for &(_, i) in group {
        let e = &run.entries()[i];
        let title = normalized(&e.title);
        let desc = normalized(&run.details[i][1].chars().take(2000).collect::<String>());
        for word in terms(&title).collect::<HashSet<_>>() {
            *counts.entry(word.to_owned()).or_default() += 1
        }
        for kind in title
            .split_whitespace()
            .chain(desc.split_whitespace())
            .filter_map(clue)
            .collect::<HashSet<_>>()
        {
            hints.entry(kind).or_default().push(e.id)
        }
        if counts.len() > 100000 {
            return Err("Réduisez le relevé pour analyser les termes de ce service.");
        }
    }
    let mut repeated = counts
        .into_iter()
        .filter(|(_, count)| *count >= 3)
        .collect::<Vec<_>>();
    repeated.sort_by_key(|(_, n)| std::cmp::Reverse(*n));
    if !repeated.is_empty() {
        writeln!(
            report,
            "Termes • {}",
            repeated
                .into_iter()
                .take(6)
                .map(|(s, _)| s)
                .collect::<Vec<_>>()
                .join(", ")
        )
        .unwrap()
    }
    for (name, ids) in hints.into_iter().filter(|(_, v)| v.len() >= 3) {
        writeln!(
            report,
            "{name} • {}",
            ids.iter()
                .map(|n| format!("#{n}"))
                .collect::<Vec<_>>()
                .join(", ")
        )
        .unwrap();
    }
    for &(at, i) in group {
        let e = &run.entries()[i];
        let time = at
            .map(|d| d.format("%H:%M").to_string())
            .unwrap_or_default();
        writeln!(
            report,
            "#{:<6} {time} • {}",
            e.id,
            e.title.chars().take(220).collect::<String>()
        )
        .unwrap();
        if report.len() > 1_000_000 {
            return Err("Trop de signalements. Réduisez le périmètre.");
        }
    }
    Ok(())
}
fn outages(run: &Run, d: NaiveDate) -> Result<String> {
    if column(&run.columns, SERVICE)?.is_none()
        || column(
            &run.columns,
            &[
                "date d'ouverture",
                "date d’ouverture",
                "date de création",
                "opening date",
                "created",
            ],
        )?
        .is_none()
    {
        return Err(
            "Indiquez un service explicite et une date d’ouverture. Les titres seuls ne suffisent pas.",
        );
    }
    column(&run.columns, DESCRIPTION)?;
    location(&run.columns)?;
    let mut clusters = BTreeMap::<_, Vec<_>>::new();
    let mut incomplete = 0;
    for (i, e) in run.entries().iter().enumerate() {
        if status(&e.status) > 4 {
            continue;
        }
        let service = &run.details[i][0];
        let site = &run.locations[i];
        let Some(opened) = date(&e.opened) else {
            incomplete += 1;
            continue;
        };
        if opened != d {
            continue;
        }
        if missing(service) {
            incomplete += 1;
            continue;
        }
        let stamp = when(&e.opened);
        let cluster = (
            normalized(service),
            if missing(site) {
                String::new()
            } else {
                normalized(site)
            },
            stamp.is_some(),
        );
        clusters.entry(cluster).or_default().push((stamp, i))
    }
    let mut report = format!(
        "Pannes possibles du {d} • indices à vérifier, sans diagnostic automatique.\n{incomplete} lignes écartées pour service ou date indisponible.\n"
    );
    let mut groups = 0;
    for ((_, site, _), mut rows) in clusters {
        rows.sort_by_key(|r| r.0);
        let mut start = 0;
        while start + 2 < rows.len() {
            let (first, i) = rows[start];
            let mut end = start + 1;
            while end < rows.len()
                && first
                    .zip(rows[end].0)
                    .is_none_or(|(a, b)| b - a <= chrono::Duration::minutes(60))
            {
                end += 1
            }
            if end - start < 3 {
                start += 1;
                continue;
            }
            groups += 1;
            let range = match (first, rows[end - 1].0) {
                (Some(a), Some(b)) => format!("{} – {}", a.format("%H:%M"), b.format("%H:%M")),
                _ => "Heure non renseignée, journée entière".into(),
            };
            let place = if site.is_empty() {
                "Lieu inconnu"
            } else {
                &run.locations[i]
            };
            writeln!(
                report,
                "\n{} • {place} • {range} • {} tickets",
                run.details[i][0],
                end - start
            )
            .unwrap();
            evidence(run, &rows[start..end], &mut report)?;
            start = end
        }
    }
    writeln!(report, "{groups} regroupement(s) à vérifier.").unwrap();
    Ok(report)
}
fn page(s: Option<&&str>) -> Result<usize> {
    s.copied()
        .unwrap_or("1")
        .parse::<usize>()
        .ok()
        .filter(|n| (1..=2000).contains(n))
        .ok_or(USAGE)
}
impl Team<'_> {
    fn personal(&self, b: &Book, saved: &Personal, input: &str, now: i64) -> Result<String> {
        let fields = input.split(';').map(str::trim).collect::<Vec<_>>();
        let scope = match fields[0] {
            "" | "jour" => 0,
            "moi" => 1,
            "file" => 2,
            "épingles" => 3,
            "rappels" => 4,
            "dossiers" => 6,
            _ => return Err(USAGE),
        };
        let term = fields.get(1).copied().unwrap_or_default();
        if fields.len() > 3 || term.encode_utf16().count() > 300 {
            return Err(USAGE);
        }
        let query = plain(term);
        let page = page(fields.get(2))?;
        let mut selected = Vec::new();
        for (i, e) in self.run.entries().iter().enumerate() {
            let c = saved.get(&e.id);
            let order = c.and_then(|c| c.order);
            let facts = DayFacts {
                mine: self.owners[i].contains(&b.me),
                saved: c.is_some(),
                pinned: c.is_some_and(|p| p.pinned),
                queued: order.is_some(),
                reminder: c.and_then(|p| p.reminder),
                active: match status(&e.status) {
                    0 => None,
                    1..=4 => Some(true),
                    _ => Some(false),
                },
                ..Default::default()
            };
            let decision = facts.decide(scope, now).ok_or(USAGE)?;
            if decision.visible
                && (query.is_empty()
                    || plain(&format!("{} {} {}", e.id, e.title, self.run.locations[i]))
                        .contains(&query))
            {
                selected.push((
                    order.unwrap_or(u64::MAX),
                    !decision.due,
                    !facts.pinned,
                    e.id.to_string(),
                    i,
                ));
            }
        }
        selected.sort();
        let mut out = format!(
            "Ma journée • {} ticket(s) dans le relevé • page {page}\n",
            selected.len()
        );
        if !self.people.contains_key(&b.me) {
            out.push_str("Identité absente. Seules les copies suivies peuvent apparaître.\n")
        }
        for (order, later, unpinned, _, i) in selected.into_iter().skip((page - 1) * 50).take(50) {
            let e = &self.run.entries()[i];
            writeln!(
                out,
                "#{} • {} • {} • {}{}{}{}",
                e.id,
                e.title,
                e.status,
                self.run.locations[i],
                if order == u64::MAX { "" } else { " • file" },
                if later { "" } else { " • rappel échu" },
                if unpinned { "" } else { " • épinglé" }
            )
            .unwrap()
        }
        Ok(out)
    }
    fn briefing(&self, b: &Book, saved: &Personal, input: &str, now: i64) -> Result<String> {
        column(&self.run.columns, DUE)?;
        let fields = input.split(';').map(str::trim).collect::<Vec<_>>();
        let hours = if fields[0].is_empty() {
            12
        } else {
            fields[0].parse::<i64>().map_err(|_| USAGE)?
        };
        if fields.len() > 2 || !(1..=72).contains(&hours) {
            return Err(USAGE);
        }
        let end = now.checked_add(hours * 3600).ok_or(USAGE)?;
        let page = page(fields.get(1))?;
        let mut rows = Vec::new();
        for (i, e) in self.run.entries().iter().enumerate() {
            if !(1..=4).contains(&status(&e.status))
                || !self.owners[i].contains(&b.me) && !saved.contains_key(&e.id)
            {
                continue;
            }
            let deadline = due(&self.run.details[i][2]).filter(|t| *t <= end);
            rows.push((deadline.unwrap_or(i64::MAX), i));
        }
        rows.sort();
        let mut out = format!(
            "Relève • {} actifs du relevé • échéances jusqu’à {hours} h • page {page}\nResponsable de l’attente non déduit. Les échéances sans heure ne sont pas classées.\n",
            rows.len()
        );
        for (time, i) in rows.into_iter().skip((page - 1) * 50).take(50) {
            let e = &self.run.entries()[i];
            let flag = if time == i64::MAX {
                String::new()
            } else {
                format!(" • échéance {}", crate::schedule::show(time))
            };
            let reminder = if saved
                .get(&e.id)
                .and_then(|c| c.reminder)
                .is_some_and(|v| v >= now)
            {
                " • rappel prévu"
            } else {
                " • prochain rappel non renseigné"
            };
            writeln!(
                out,
                "#{} • {} • {}{flag}{reminder}",
                e.id,
                e.title,
                if status(&e.status) == 4 {
                    "En attente"
                } else {
                    &e.status
                }
            )
            .unwrap()
        }
        Ok(out)
    }
}
impl Book {
    pub fn daily(
        &self,
        run: &Run,
        op: usize,
        input: &str,
        stamp: &str,
        saved: &Personal,
        now: i64,
    ) -> Result<Outcome> {
        let report = if op == 18 {
            run.sample(1, true)?.cohort("total")?;
            outages(run, day(stamp)?)?
        } else {
            let t = Team::new(run, self)?;
            match op {
                15 => {
                    let mut out = format!(
                        "Révision {} • identité {} • {} techniciens\n",
                        self.revision,
                        if self.me.is_empty() {
                            "non choisie"
                        } else {
                            &self.me
                        },
                        t.people.len()
                    );
                    for (k, person) in &t.people {
                        writeln!(out, "{k} • {}", person.name).unwrap()
                    }
                    out
                }
                16 => t.personal(self, saved, input, now)?,
                17 => t.briefing(self, saved, input, now)?,
                _ => return Err(USAGE),
            }
        };
        Ok(Outcome {
            report: report.replace('\n', "\r\n"),
            form: None,
            export: None,
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn source(headers: &[&str], rows: Vec<Vec<String>>) -> Run {
        let mut r = Run::default();
        r.titles_only();
        let h = headers.iter().map(|s| s.to_string()).collect::<Vec<_>>();
        for _ in 0..2 {
            r.page(&h, &rows, Some(rows.len()), false).unwrap()
        }
        r
    }
    #[test]
    fn day_only_joins_visible_ids_and_handles_unknown_status_and_deadlines() {
        let mut rows = Vec::new();
        for (id, s, tech, due) in [
            ("13", "En attente", "A;B", "2026-10-26T14:00:00+02:00"),
            ("14", "Nouveau", "B", "2026-10-26T09:00:00Z"),
            ("15", "Clos", "A", ""),
            ("16", "?", "A", ""),
            ("17", "Nouveau", "B", ""),
        ] {
            rows.push(vec![
                id.into(),
                "Réseau".into(),
                s.into(),
                tech.into(),
                due.into(),
            ]);
        }
        let r = source(&["ID", "Titre", "Statut", "Technicien", "Échéance"], rows);
        let now = due("2026-10-26T08:00:00Z").unwrap();
        let mut b = Book::new("x");
        b.command(&r, 1, "0;A").unwrap();
        let saved = Personal::from([
            (
                999,
                DayItem {
                    pinned: true,
                    ..Default::default()
                },
            ),
            (
                14,
                DayItem {
                    order: Some(1),
                    reminder: Some(now),
                    ..Default::default()
                },
            ),
        ]);
        let run = |op, input| {
            b.daily(&r, op, input, "2026-10-26", &saved, now)
                .map(|s| s.report)
        };
        let day = run(16, "jour;reseau").unwrap();
        assert!(
            day.contains("3 ticket(s)")
                && day.contains("#16")
                && !day.contains("#15")
                && !day.contains("999")
                && day.find("#14") < day.find("#13")
        );
        assert!(run(16, "rappels").unwrap().contains("#14"));
        assert!(run(16, "moi").unwrap().contains("#15"));
        assert!(run(16, "jour;;0").is_err());
        let handover = run(17, "4").unwrap();
        assert!(
            handover.contains("2 actifs")
                && handover.contains("En attente")
                && handover.find("#14") < handover.find("#13")
        );
        assert_eq!(handover.matches(" • échéance ").count(), 2);
        assert!(run(17, "73").is_err());
        assert!(run(15, "").unwrap().contains("A • A"))
    }
    #[test]
    fn outages_need_explicit_service_date_and_three_distinct_tickets() {
        let d = day("2026-10-26").unwrap();
        let h = [
            "ID",
            "Titre",
            "Statut",
            "Service",
            "Lieu",
            "Date de création",
            "Description",
        ];
        let mut rows = Vec::new();
        for (i, stamp) in [
            "08:00", "09:01", "09:31", "10:01", "10:02", "", "", "", "11:01", "11:02", "11:03",
            "11:04",
        ]
        .iter()
        .enumerate()
        {
            let date = format!("26/10/2026 {stamp}");
            rows.push(vec![
                (i + 1).to_string(),
                "Accès Réseau".into(),
                if i == 8 { "Résolu" } else { "Nouveau" }.into(),
                match i {
                    2 => "RÉSEAU",
                    9 => "Mail",
                    10 => "N/A",
                    _ => "Réseau",
                }
                .into(),
                if i == 11 { "Est" } else { "Nord" }.into(),
                date.trim().into(),
                "Indisponible 503 503".into(),
            ]);
        }
        let mut r = source(&h, rows);
        let out = outages(&r, d).unwrap();
        assert!(
            out.contains("09:01 – 10:01")
                && out.contains("journée entière")
                && out.contains("2 regroupement"),
            "{out}"
        );
        assert_eq!(out.matches("Erreur 503").count(), 2);
        assert!(out.contains("Indisponibilité • #2, #3, #4") && !out.contains("#5 "));
        r.columns[3] = "Objet".into();
        assert!(outages(&r, d).is_err());
        r.columns[3] = "Service".into();
        r.columns[6] = "Service".into();
        assert!(outages(&r, d).is_err())
    }
}
