//! The built-in training set is generated at the local calendar date.
//! Data from a file or portal never enters this constructor.
use super::{BAD, List, Result};
use chrono::{Days, NaiveDate};
use serde::Deserialize;

#[derive(Deserialize)]
struct Content {
    cases: [[String; 5]; 6],
    technicians: [String; 6],
    headers: [String; 23],
}
fn day(base: NaiveDate, offset: i32) -> Result<String> {
    let d = Days::new(u64::from(offset.unsigned_abs()));
    let value = if offset < 0 {
        base.checked_sub_days(d)
    } else {
        base.checked_add_days(d)
    };
    Ok(value.ok_or(BAD)?.format("%d/%m/%Y").to_string())
}

pub struct Exercise {
    pub table: List,
    pub tasks: [String; 6],
}
pub fn create(base: NaiveDate) -> Result<Exercise> {
    let source: Content = serde_json::from_str(include_str!("demo.json")).map_err(|_| BAD)?;
    let mut rows = Vec::with_capacity(60);
    for i in 1..=60usize {
        let case = (i - 1) % 6;
        let [title, category, description, _, solution] = &source.cases[case];
        let status = [
            "Nouveau",
            "En cours (attribué)",
            "En cours (planifié)",
            "En attente",
            "Résolu",
            "Clos",
        ][i % 6];
        let age = (i % 30 + 2) as i32;
        let site = format!("Site exemple {}", (b'A' + (i % 4) as u8) as char);
        let tech = if i % 8 == 0 {
            String::new()
        } else {
            source.technicians[case].clone()
        };
        let update = format!("{} 15:00", day(base, -((i % 2) as i32))?);
        let groups = match i {
            n if n % 7 == 0 => "Groupe Support exemple\nGroupe Expertise exemple",
            n if n % 4 == 0 => "",
            n if n % 2 == 0 => "Groupe Support exemple",
            _ => "Groupe Expertise exemple",
        };
        let done = matches!(status, "Résolu" | "Clos");
        rows.push(vec![
            i.to_string(),
            format!("{site} · {title} · cas fictif {i}"),
            status.into(),
            update.clone(),
            format!("{} 09:00", day(base, -age)?),
            ["Basse", "Moyenne", "Haute", "Très haute"][i % 4].into(),
            format!("Demandeur fictif {}", i % 10 + 1),
            tech.clone(),
            category.clone(),
            source.technicians[case].clone(),
            tech,
            format!("{i} %"),
            format!("{i} min"),
            if i % 3 == 0 { "Demande" } else { "Incident" }.into(),
            groups.into(),
            age.to_string(),
            groups.lines().count().to_string(),
            "2".into(),
            description.clone(),
            site,
            if done { update } else { String::new() },
            format!("{} 17:00", day(base, (i % 9) as i32 - 4)?),
            if done {
                solution.clone()
            } else {
                String::new()
            },
        ]);
    }
    Ok(Exercise {
        table: List::new(source.headers.into(), rows)?,
        tasks: source.cases.map(|[_, _, _, task, _]| task),
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    #[test]
    fn demo_matches_all_published_cells_including_leap_day_and_rollover() {
        let expected: Value =
            serde_json::from_str(include_str!("../../../parity/demo.json")).unwrap();
        let base = expected["day"].as_str().unwrap().parse().unwrap();
        let simulation = create(base).unwrap();
        assert_eq!(json!(simulation.table.headers), expected["Headers"]);
        assert_eq!(json!(simulation.tasks), expected["tasks"]);
        assert_eq!(simulation.table.rows().len(), 60);
        for (i, r) in simulation.table.rows().iter().enumerate() {
            assert_eq!(json!(r), expected["Rows"][i], "ligne {}", i + 1);
            assert_eq!(r[9], expected["authors"][i % 6]);
        }
        let other = create(NaiveDate::from_ymd_opt(2026, 1, 1).unwrap()).unwrap();
        assert_eq!(
            json!(other.table.rows().iter().step_by(10).collect::<Vec<_>>()),
            expected["rollover"]
        );
        assert!(create(NaiveDate::MAX).is_err());
        assert!(create(NaiveDate::MIN).is_err());
    }
}
