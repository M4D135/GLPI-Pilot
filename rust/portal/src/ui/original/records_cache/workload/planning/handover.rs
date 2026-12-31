use super::*;

pub(super) fn prepare(
    activity: &Activity,
    book: &Book,
    state: &mut Value,
    tickets: &[Value],
    a: &Value,
) -> Local<Value> {
    let leaving = technician(a)?;
    let name = &activity
        .people
        .get(&leaving)
        .ok_or("Technicien absent de ce relevé.")?
        .name;
    let mut text = format!(
        "PASSATION PRÉPARÉE · {name}\nDate : {}\nPropositions locales à examiner ; aucun changement GLPI.\n\n",
        date(state)?.format("%d/%m/%Y")
    );
    let mut proposed = 0;
    for t in tickets
        .iter()
        .filter(|v| {
            v["currentTechnicians"]
                .as_array()
                .is_some_and(|ids| ids.iter().any(|id| id == &leaving))
        })
        .take(5000)
    {
        let id = t["id"].as_str().ok_or(INVALID)?;
        let report = ranking::recommend(activity, book, state, tickets, t, &skills(a)?)?;
        let Some(candidate) = report["recommendations"]
            .as_array()
            .ok_or(INVALID)?
            .iter()
            .find(|r| r["availableForScenario"] == true && r["technicianKey"] != leaving)
        else {
            write!(
                text,
                "{id} · aucun relais admissible dans les déclarations.\r\n"
            )
            .map_err(|_| BAD)?;
            continue;
        };
        let tech = candidate["technicianKey"].as_str().ok_or(INVALID)?;
        let label = candidate["name"].as_str().ok_or(INVALID)?;
        let Some(minutes) = report["estimates"]
            .as_array()
            .ok_or(INVALID)?
            .iter()
            .find(|e| e["technicianKey"] == tech)
            .and_then(|e| e["estimate"]["minutes"].as_u64())
        else {
            write!(
                text,
                "{id} · {label} possible, durée non déclarée ; proposition à compléter.\r\n"
            )
            .map_err(|_| BAD)?;
            continue;
        };
        add(
            state,
            t,
            tech,
            minutes as usize,
            &format!("Relais préparé pour {name}"),
        )?;
        proposed += 1;
        let evidence = candidate["evidence"].as_str().ok_or(INVALID)?;
        let title = t["title"].as_str().ok_or(INVALID)?;
        write!(
            text,
            "{id} · {title}\nRelais proposé : {label} · {minutes} min estimées\n{evidence}\n\r\n"
        )
        .map_err(|_| BAD)?;
    }
    Ok(json!({"text":text,"proposed":proposed,"saved":flag(a,"save")?}))
}
