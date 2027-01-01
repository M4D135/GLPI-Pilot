//! Group an existing comparison by ticket without a new GLPI read.
//! Absence from the second list is never presented as ticket closure.
use super::*;

const LIMIT: usize = 100;
fn observed_instant(value: &Value) -> Option<DateTime<FixedOffset>> {
    let source = value.as_str()?;
    // RFC 3339 permits -00:00 for an unknown local offset. Do not silently
    // normalize it to UTC when establishing a sequence of observations.
    let time = instant(value)?;
    if source.ends_with("-00:00") || time.offset().local_minus_utc().abs() > 14 * 3600 {
        return None;
    }
    Some(time)
}

pub(super) fn assessed(c: &Comparison, mut summary: Value) -> Value {
    if let Err(reason) = validated(c) {
        return json!({"verified":false,"reason":reason,"columnChanges":summary["columnChanges"]});
    }
    summary["verified"] = json!(true);
    summary
}

fn validated(c: &Comparison) -> Local<()> {
    let a = &c.before.meta;
    let b = &c.after.meta;
    match (
        observed_instant(&a["capturedAt"]),
        observed_instant(&b["capturedAt"]),
    ) {
        (Some(t), Some(u)) if t < u => {}
        _ => return Err("Les deux instants de collecte ne sont pas établis dans l’ordre."),
    }
    for g in [&c.before, &c.after] {
        let v = &g.meta;
        if v["truncated"] == true
            || g.data
                .rows
                .iter()
                .any(|row| row.len() != g.data.headers.len())
        {
            return Err("Une fiche est tronquée. Relisez le relevé avant de conclure.");
        }
        if v["complete"] != true
            || v["rows"] != g.data.rows.len()
            || (!v["expectedTotal"].is_null() && v["expectedTotal"] != v["rows"])
        {
            return Err("Un relevé est incomplet ou son volume ne correspond pas au reçu.");
        }
        if v["scopeVerified"] != true
            || v["searchVerified"] != true
            || v["identityReliable"] != true
        {
            return Err("Les filtres, le périmètre ou les identifiants doivent être revérifiés.");
        }
    }
    if c.truncated {
        return Err(
            "Le détail des différences est tronqué. Limitez le périmètre avant la comparaison.",
        );
    }
    if !c.compatible
        || c.before.data.headers != c.after.data.headers
        || ["sourceKey", "rulesFingerprint", "schemaFingerprint"]
            .iter()
            .any(|k| a[*k].as_str().is_none_or(str::is_empty) || a[*k] != b[*k])
    {
        return Err("La source, les colonnes ou les règles ont changé.");
    }
    Ok(())
}

fn observed<'a>(grid: &'a Grid, row: Option<usize>, key: &str) -> Option<&'a str> {
    let index = grid.cols.get(key)?;
    Some(grid.value(row?, *index).trim())
}
fn shown(s: Option<&str>) -> String {
    let Some(s) = s else { return String::new() };
    if s.chars().nth(128).is_some() {
        format!("{}…", s.chars().take(128).collect::<String>())
    } else {
        s.to_owned()
    }
}
struct Ticket<'a> {
    first: &'a Change,
    cells: usize,
    movement: &'static str,
}
// Follow the same GLPI status mapping as Comparison::compare. An absent
// ticket has no observed status. It is never a resolution.
fn movement(from: Option<u8>, to: Option<u8>) -> &'static str {
    match (from, to) {
        (Some(0), _) | (_, Some(0)) => "unknown",
        (None, Some(1..=4)) => "entered",
        (Some(1..=4), None) => "leftScope",
        (Some(1..=4), Some(5 | 6)) => "resolved",
        (Some(5 | 6), Some(1..=4)) => "reopened",
        _ => "other",
    }
}
const KINDS: [&str; 6] = [
    "entered",
    "reopened",
    "resolved",
    "leftScope",
    "unknown",
    "other",
];
pub(super) fn explain(c: &Comparison, a: &Value) -> Local<Value> {
    let offset = size(a, "offset", 0, 0, i32::MAX as u64)? as usize;
    let n = size(a, "limit", LIMIT as u64, 1, LIMIT as u64)? as usize;
    if let Err(reason) = validated(c) {
        return Ok(json!({"verified":false,"reason":reason,"rows":[],"total":null}));
    }
    let filter = field(a, "movement", 32, "Filtre de mouvement invalide.")?;
    if !filter.is_empty() && !KINDS.contains(&filter) {
        return Err("Filtre de mouvement invalide.");
    }
    let mut counts = BTreeMap::from(KINDS.map(|kind| (kind, 0usize)));
    let mut groups = Vec::<Ticket<'_>>::new();
    let mut index = HashMap::<&str, usize>::new();
    for change in &c.changes {
        if let Some(&j) = index.get(change.ticket.as_str()) {
            groups[j].cells += 1;
        } else {
            index.insert(&change.ticket, groups.len());
            let movement = movement(
                change.old.map(|i| c.before.status(i)),
                change.new.map(|j| c.after.status(j)),
            );
            *counts.entry(movement).or_default() += 1;
            groups.push(Ticket {
                movement,
                first: change,
                cells: usize::from(change.column.is_some()),
            });
        }
    }
    if !filter.is_empty() {
        groups.retain(|t| t.movement == filter)
    }
    let rows=groups.iter().skip(offset).take(n).map(|ticket|{
        let change=ticket.first;
        let mut transitions=vec![];
        let mut known=0;
        for (key,name) in [("status","Statut"),("assignee","Attribution")] {
            let from=observed(&c.before,change.old,key);
            let to=observed(&c.after,change.new,key);
            if from!=to {
                if change.old.is_some() && change.new.is_some(){ known+=1; }
                transitions.push(json!({"label":name,"before":shown(from),"after":shown(to)}));
            }
        }
        let current=observed(&c.after,change.new,"assignee");
        let previous=observed(&c.before,change.old,"assignee");
        let blank_at=if current!=Some("") {Value::Null}
            else if previous==Some("") {c.before.meta["capturedAt"].clone()}
            else {c.after.meta["capturedAt"].clone()};
        json!({"ticketId":change.ticket,"kind":change.kind,"movement":ticket.movement,"previousRow":change.old,"currentRow":change.new,
            "fields":transitions,"otherFields":ticket.cells.saturating_sub(known),"observedUnassignedAt":blank_at})
    }).collect::<Vec<_>>();
    Ok(
        json!({"verified":true,"movements":counts,"movement":filter,"total":groups.len(),"beforeRows":c.before.data.rows.len(),"afterRows":c.after.data.rows.len(),"offset":offset,"limit":n,"rows":rows,
        "from":c.before.meta["capturedAt"],"to":c.after.meta["capturedAt"]}),
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    fn snapshot(later: bool) -> Grid {
        let headers: Vec<String> = ["ID", "Statut", "Attribution", "Description"]
            .into_iter()
            .map(str::to_string)
            .collect();
        let mapping = json!({"columnMappings":{"id":"ID","status":"Statut","assignee":"Attribution","description":"Description"}});
        let map = Mapping::restored(&mapping).unwrap();
        let cols = BTreeMap::from([
            ("id", 0),
            ("status", 1),
            ("assignee", 2),
            ("description", 3),
        ]);
        let rows = (1..=10)
            .map(|id| {
                vec![
                    id.to_string(),
                    if later && id == 1 {
                        "Clos"
                    } else {
                        "En cours (attribué)"
                    }
                    .into(),
                    if later && id == 4 { "" } else { "Camille" }.into(),
                    if later && matches!(id, 1 | 6) {
                        "Privé à exclure"
                    } else {
                        "Ancien contenu"
                    }
                    .into(),
                ]
            })
            .collect();
        let data = Payload {
            headers,
            rows,
            mapping,
            dashboard: None,
            queries: None,
        };
        let when = if later {
            "2026-12-02T10:00:00+01:00"
        } else {
            "2026-12-01T10:00:00+01:00"
        };
        let meta = json!({"capturedAt":when,"sourceKey":"source","schemaFingerprint":"schema","rulesFingerprint":"regles","searchVerified":true,"scopeVerified":true,"complete":true,"identityReliable":true,"rows":10,"expectedTotal":10});
        Grid {
            data: data.into(),
            cols,
            map,
            meta,
        }
    }
    fn pair() -> Comparison {
        let mut c = Comparison {
            id: "fiction".into(),
            before: snapshot(false),
            after: snapshot(true),
            truncated: false,
            compatible: false,
            changes: vec![],
        };
        let summary = c.compare();
        assert_eq!(summary["changed"], 3);
        c
    }
    #[test]
    fn insights_three_tickets_group_four_cells_and_page_without_free_text() {
        let c = pair();
        let page = explain(&c, &json!({"limit":2})).unwrap();
        assert_eq!(page["total"], 3);
        assert_eq!(page["rows"][0]["ticketId"], "1");
        assert_eq!(page["rows"][0]["otherFields"], 1);
        assert_eq!(page["rows"][1]["ticketId"], "4");
        assert_eq!(page["rows"][1]["fields"][0]["before"], "Camille");
        assert_eq!(page["rows"][1]["observedUnassignedAt"], page["to"]);
        let next = explain(&c, &json!({"offset":2})).unwrap();
        assert_eq!(next["rows"][0]["ticketId"], "6");
        assert!(!next.to_string().contains("Privé"));
        assert!(!page.to_string().contains("Ancien contenu"));
    }
    #[test]
    fn insights_balance_excludes_absence_and_tracks_ambiguous_movements() {
        let mut c = pair();
        let data = std::sync::Arc::get_mut(&mut c.after.data).unwrap();
        data.rows[1][0] = "11".into();
        data.rows[2][1] = "Statut non reconnu".into();
        std::sync::Arc::get_mut(&mut c.before.data).unwrap().rows[6][1] = "Résolu".into();
        c.changes.clear();
        let stock = c.compare()["activeStock"].take();
        let movement_page = |kind: &str| explain(&c, &json!({"movement":kind})).unwrap();
        let page = movement_page("");
        assert_eq!(page["total"], 7);
        for k in ["entered", "leftScope", "resolved", "reopened", "unknown"] {
            assert_eq!(page["movements"][k], 1, "{k}");
            assert_eq!(page["movements"][k], stock[k], "{k}");
            assert_eq!(movement_page(k)["total"], 1);
        }
        assert_eq!(stock["unexplained"], -1);
        assert_eq!(movement_page("leftScope")["rows"][0]["ticketId"], "2");
        assert_eq!(movement_page("resolved")["rows"][0]["ticketId"], "1");
        assert_eq!(movement_page("reopened")["rows"][0]["ticketId"], "7");
        assert_eq!(movement_page("unknown")["rows"][0]["ticketId"], "3");
        assert_eq!(movement_page("other")["total"], 2);
        assert!(explain(&c, &json!({"movement":"closed"})).is_err());
    }
    #[test]
    fn atelier_rc05_summary_does_not_assert_a_change_or_zero_for_short_rows() {
        let mut c = pair();
        assert_eq!(assessed(&c, json!({"changed":3}))["verified"], true);
        std::sync::Arc::get_mut(&mut c.before.data).unwrap().rows[1].pop();
        let reply = assessed(&c, json!({"changed":3, "unchanged":7, "summary":"ancien"}));
        assert_eq!(reply["verified"], false);
        for key in [
            "summary",
            "changed",
            "unchanged",
            "comparisonId",
            "activeStock",
        ] {
            assert!(reply.get(key).is_none());
        }
        assert!(explain(&c, &json!({})).unwrap()["total"].is_null());
    }

    #[test]
    fn insights_ambiguous_source_time_partial_or_truncated_never_claims_zero() {
        let mut c = pair();
        let original = c.after.meta.clone();
        for (k, v) in [
            ("complete", json!(false)),
            ("rows", json!(9)),
            ("scopeVerified", Value::Null),
            ("identityReliable", json!(false)),
            ("truncated", json!(true)),
            ("capturedAt", json!("2026-12-02T10:00:00-00:00")),
            ("capturedAt", json!("2026-12-02T10:00:00+14:30")),
            ("capturedAt", json!("2026-12-02 10:00:00")),
            ("sourceKey", json!("other")),
        ] {
            c.after.meta[k] = v;
            let info = explain(&c, &json!({})).unwrap();
            let summary = assessed(&c, json!({"changed":0,"unchanged":10}));
            assert_eq!(summary["verified"], false);
            assert!(summary.get("changed").is_none() && summary.get("unchanged").is_none());
            assert_eq!(info["verified"], false);
            assert!(info["total"].is_null());
            assert_eq!(info["rows"], json!([]));
            c.after.meta = original.clone();
        }
        c.truncated = true;
        assert_eq!(explain(&c, &json!({})).unwrap()["verified"], false);
    }
}
