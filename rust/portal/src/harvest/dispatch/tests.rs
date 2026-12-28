use super::*;
use serde_json::{Value, json};
fn reference() -> Value {
    serde_json::from_str(include_str!("../../../../parity/dispatch.json")).unwrap()
}
fn read(j: &Value) -> Run {
    let mut r = Run::default();
    let h: Vec<String> = serde_json::from_value(j["Headers"].clone()).unwrap();
    let rows: Vec<Vec<String>> = serde_json::from_value(j["Rows"].clone()).unwrap();
    r.titles_only();
    for _ in 0..2 {
        r.page(&h, &rows, Some(rows.len()), false).unwrap()
    }
    r
}
fn preference(j: Value) -> Preference {
    let mut p: Preference = serde_json::from_value(j).unwrap();
    p.clean().unwrap();
    p
}
fn setup() -> (Run, Book) {
    let r = read(&reference());
    let mut b = Book::new("scope");
    b.command(&r, 9, "0;2026-10-26;Essai").unwrap();
    for (who, v) in [
        (
            "ALICE",
            json!({"favorite":true,"activeTarget":4,"dailyCapacityMinutes":450,"estimatedTicketMinutes":60,"skills":["Réseau","Postes"],"primaryTerritories":["Nord"],
        "workPeriods":[{"day":1,"startMinute":600,"endMinute":840,"capacityMinutes":181}],
        "capacityDays":[{"date":"2026-10-27","morningMinutes":80}],
        "categoryEstimates":[{"category":"VPN","minimumMinutes":10,"minutes":20,"maximumMinutes":40}]}),
        ),
        (
            "BRUNO",
            json!({"estimatedTicketMinutes":40,"dailyCapacityMinutes":320,"skills":["Réseau"],"backupTerritories":["Nord"],"unavailableFrom":"2026-10-27","unavailableUntil":"2026-10-28"}),
        ),
        (
            "CHLOÉ",
            json!({"dailyCapacityMinutes":0,"estimatedTicketMinutes":50,"skills":["Postes"],"primaryTerritories":["Sud"]}),
        ),
    ] {
        b.command(&r, 3, &format!("0;{who}\n{v}")).unwrap();
    }
    (r, b)
}
#[test]
fn reference_631_identities_loads_and_shared_tickets() {
    let j = reference();
    let (r, b) = setup();
    for test in j["split"].as_array().unwrap() {
        assert_eq!(json!(labels(test["raw"].as_str().unwrap())), test["names"]);
    }
    let team = Team::new(&r, &b).unwrap();
    assert_eq!(team.ids.len(), 6);
    assert_eq!(team.people.len(), j["people"].as_array().unwrap().len());
    for row in j["people"].as_array().unwrap() {
        let t = team.tech(row["Key"].as_str().unwrap()).unwrap();
        assert_eq!(json!(t.name), row["Name"]);
        assert_eq!(json!(t.rows), row["Rows"]);
        assert_eq!(json!(t.count()), row["ActiveCount"]);
        assert_eq!(json!(t.unknown), row["UnknownStatusCount"]);
        assert_eq!(json!(t.multiple), row["MultipleAssignmentCount"]);
        assert_eq!(t.percent(), row["ratio"].as_f64());
    }
}
#[test]
fn reference_631_exceptions_and_coverage() {
    let j = reference();
    let (r, b) = setup();
    let team = Team::new(&r, &b).unwrap();
    let date = day(&b.date).unwrap();
    let mut prefs = team
        .people
        .values()
        .map(|t| t.pref.clone())
        .collect::<Vec<_>>();
    prefs.extend([Preference::default(),preference(json!({"dailyCapacityMinutes":80,"capacityDays":[{"date":"2026-10-26","morningMinutes":20}]}))]);
    for (i, p) in prefs.iter().enumerate() {
        for n in 0..4 {
            let [am, pm, total] = p.capacity(date + chrono::Duration::days(n));
            assert_eq!(
                json!({"am":am,"pm":pm,"total":total,"absent":total==Some(0)}),
                j["capacity"][i][n as usize]
            )
        }
    }
    for row in j["coverage"].as_array().unwrap() {
        let s = |k: &str| row[k].as_str().unwrap();
        let (names, n) = team.coverage(
            day(s("date")).unwrap(),
            usize::from(s("Period") == "Après-midi"),
            s("Territory"),
            s("Skill"),
        );
        assert_eq!(json!(names), row["Technicians"], "{row}");
        assert_eq!(json!(n), row["CapacityMinutes"]);
    }
}
#[test]
fn reference_631_scenarios_and_recommendations() {
    let j = reference();
    let (r, mut b) = setup();
    let d = day(&b.date).unwrap();
    for (index, step) in j["comparisons"].as_array().unwrap().iter().enumerate() {
        if index > 0 {
            b.command(&r, 10, ["", "0;41;Bruno;90", "0;45;Alice;30"][index])
                .unwrap();
        }
        let team = Team::new(&r, &b).unwrap();
        let loads = team.forecast(&b, None).unwrap();
        let values=team.people.iter().map(|(k,t)|{
            let (after,n)=loads[k];
            json!({"Technician":t.name,"BeforeMinutes":t.before.middle,"AfterMinutes":after.middle,
                "CapacityMinutes":t.pref.capacity(d)[2],"ProposedTickets":n,"BeforeMinimumMinutes":t.before.low,
                "BeforeMaximumMinutes":t.before.high,"AfterMinimumMinutes":after.low,"AfterMaximumMinutes":after.high})
        }).collect::<Vec<_>>();
        assert_eq!(json!(values), step["loads"]);
        for request in step["list"].as_array().unwrap() {
            let i = request["i"].as_u64().unwrap() as usize;
            let load = team.forecast(&b, Some(r.entries()[i].id)).unwrap();
            let rows=team.rank(i,d,&[request["skill"].as_str().unwrap()],&load).iter().map(|c|json!({
                "TechnicianKey":c.who,"AvailableForScenario":c.eligible,"Score":c.score,"EstimatedLoadMinutes":c.load,"CapacityMinutes":c.cap
            })).collect::<Vec<_>>();
            assert_eq!(json!(rows), request["rows"])
        }
    }
}
#[test]
fn scopes_revision_drift_and_csv_are_guarded() {
    let (r, mut b) = setup();
    assert!(b.check("other").is_err());
    let old = b.clone();
    for (op, input) in [
        (1, "1;Alice"),
        (10, "0;41;Chloé;20"),
        (10, "0;43;Alice;5"),
        (10, "0;44;Alice;30"),
        (10, "0;46;Alice;4"),
        (11, "0;123"),
        (9, "0;2026-02-29;Z"),
    ] {
        assert!(b.command(&r, op, input).is_err());
        assert_eq!(b, old)
    }
    b.command(&r, 10, "0;41;Alice;35;=PI()").unwrap();
    let (_, bytes) = b.command(&r, 14, "test.csv").unwrap().export.unwrap();
    assert!(String::from_utf8(bytes).unwrap().contains("\"'=PI()\""));
    let mut j = reference();
    j["Rows"][0][5] = json!("autre");
    let new = read(&j);
    assert!(b.command(&new, 8, "").unwrap().report.contains("périmé"));
    assert!(b.command(&new, 14, "test.csv").is_err());
    b.command(&new, 11, "0;41").unwrap();
    assert!(b.proposals.is_empty());
    let mut missing = Run::default();
    missing.titles_only();
    assert!(b.command(&missing, 0, "").is_err())
}
#[test]
fn relief_is_cumulative_and_excludes_coowners() {
    let mut j = reference();
    j["Rows"][1][4] = json!("Nord");
    j["Rows"]
        .as_array_mut()
        .unwrap()
        .push(json!(["47", "Test", "Nouveau", "Alice", "Nord", "VPN"]));
    let r = read(&j);
    let (_, mut b) = setup();
    b.preferences
        .get_mut("BRUNO")
        .unwrap()
        .daily_capacity_minutes = Some(80);
    let old = b.clone();
    let s = b.command(&r, 6, "Alice;Réseau").unwrap().report;
    assert!(
        s.contains("#41 • sans") && s.contains("#42 → BRUNO") && s.contains("#47 • sans"),
        "{s}"
    );
    assert_eq!(old, b);
    b.command(&r, 13, "0;Alice;Réseau").unwrap();
    assert_eq!(b.proposals.len(), 1);
    assert_eq!(b.proposals[&42].tech, "BRUNO");
    let count = b.clone();
    b.command(&r, 13, "0;Alice;Réseau").unwrap();
    assert_eq!(b, count)
}
#[test]
fn preference_roundtrip_overlaps_and_boundaries() {
    let (r, mut b) = setup();
    let raw = b.command(&r, 2, "Alice").unwrap().form.unwrap();
    let old = b.clone();
    b.command(&r, 3, &raw).unwrap();
    assert_eq!(b, old);
    let period = json!({"day":1,"startMinute":500,"endMinute":800,"capacityMinutes":60});
    let change = json!({"date":"2026-10-26","morningMinutes":5});
    for p in [
        json!({"workPeriods":[period,period]}),
        json!({"capacityDays":[change,change]}),
        json!({"unavailableFrom":"2026-10-26"}),
        json!({"activeTarget":0}),
        json!({"dailyCapacityMinutes":1441}),
    ] {
        assert!(b.command(&r, 3, &format!("0;Alice\n{p}")).is_err());
        assert_eq!(b, old)
    }
    let mut j = reference();
    j["Headers"][5] = json!("Technicien");
    assert!(b.command(&read(&j), 0, "").is_err());
}
