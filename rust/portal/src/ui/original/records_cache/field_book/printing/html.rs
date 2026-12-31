use super::*;
use chrono_tz::Tz;
use schedule::exports::html as e;
use std::fmt::Write as _;

// Stable CSS and CSP of the original report. Static text remains UTF-8. All
// supplied values, including the header title and zone, use WebUtility encoding.
const STYLE: &str = "@page{size:A4;margin:14mm}*{box-sizing:border-box}body{font:12px system-ui,sans-serif;color:#17202a;background:#fff;margin:20px auto;max-width:1000px;padding:0 16px}h1{font-size:24px}h2{font-size:19px}h3{font-size:14px}h1,h2,h3{break-after:avoid}p{line-height:1.5}.muted{color:#4d5966}.badge{display:inline-block;padding:5px 9px;border:1px solid #637587;border-radius:5px}table{width:100%;border-collapse:collapse;margin:12px 0;table-layout:fixed}th,td{border:1px solid #c8d0d9;padding:8px;text-align:left;vertical-align:top;overflow-wrap:anywhere}thead{display:table-header-group}tr{break-inside:avoid}pre,.text{font:inherit;white-space:pre-wrap;overflow-wrap:anywhere}.sheet{break-before:page;padding-top:16px}.ticket{margin:14px 0;padding:10px;border:1px solid #c8d0d9}.meta{display:grid;grid-template-columns:1fr 1fr;gap:8px}.notes{min-height:70px;border-bottom:1px solid #b4bfcb;margin-top:14px}.check{font-size:16px}.num{width:13%}.check-col{width:8%}@media print{body{margin:0;padding:0;max-width:none}.sheet{padding-top:0}.meta{display:block}.meta>div{margin-bottom:6px}}";
const LIMIT: usize = 16 * 1024 * 1024;
const LONG: &str = "Le rapport dépasse 16 Mio. Réduisez la sélection avant d’imprimer.";
const BAD_DETAIL: &str = "Détail de ticket absent ou trop volumineux pour la fiche.";
const CONTEXT: &str = "Un détail ne correspond pas à la sélection à imprimer.";
pub(super) const ZONE: &str = "Ce fuseau horaire n’est pas disponible sur ce poste.";

fn label(plan: &Value) -> &'static str {
    match readiness(plan) {
        "none" => "Aucun matériel nécessaire",
        "unspecified" => "Matériel à préciser",
        "ready" => "Prêt à emporter",
        "partial" => "Préparation en cours",
        "done" => "Intervention terminée",
        "cancelled" => "Intervention annulée",
        _ => "À préparer",
    }
}
fn unit(row: &Value) -> String {
    e(match s(row, "unit") {
        "metre" => "m",
        "lot" => "lot(s)",
        _ => "pièce(s)",
    })
}
fn n(row: &Value, key: &str) -> Local<String> {
    let value = row[key]
        .as_f64()
        .filter(|v| v.is_finite() && *v >= 0.)
        .ok_or(INVALID)?;
    Ok(format!("{value:.3}")
        .trim_end_matches('0')
        .trim_end_matches('.')
        .replace('.', ","))
}
fn item<'a>(row: &'a Value, key: &str, default: &'a str) -> &'a str {
    let value = s(row, key);
    if value.is_empty() { default } else { value }
}
fn instant(value: &Value) -> Local<Option<DateTime<FixedOffset>>> {
    if value.is_null() {
        return Ok(None);
    }
    DateTime::parse_from_rfc3339(value.as_str().ok_or(INVALID)?)
        .map(Some)
        .map_err(|_| INVALID)
}
fn date(value: &Value, zone: Tz, default: &str) -> Local<String> {
    Ok(instant(value)?.map_or_else(
        || e(default),
        |d| d.with_timezone(&zone).format("%d/%m/%Y %H:%M").to_string(),
    ))
}
fn materials(out: &mut String, rows: &[Value]) -> Local<()> {
    if rows.is_empty() {
        out.push_str("<p>Aucune quantité de matériel renseignée dans les interventions prévues sélectionnées.</p>");
        return Ok(());
    }
    out.push_str(r#"<p>Le chargement mutualise le matériel réutilisable entre visites successives de la même tournée et de la même équipe. Les totaux des fiches restent distincts.</p><table><thead><tr><th class="check-col">Pris</th><th>Matériel / référence</th><th>À charger</th><th class="num">Prévu</th><th class="num">Prêt</th><th class="num">À préparer</th></tr></thead><tbody>"#);
    for row in rows {
        write!(out,r#"<tr><td class="check">☐</td><td>{}<br><span class="muted">{} · {} · {} intervention(s)</span></td><td>{} dont {} réutilisable(s)</td><td>{} {}</td><td>{}</td><td>{}</td></tr>"#,
           e(s(row,"label")),e(s(row,"code")),e(s(row,"category")),list(row,"planIds").len(),n(row,"loadQuantity")?,n(row,"reusableQuantity")?,
           n(row,"quantity")?,unit(row),n(row,"preparedQuantity")?,n(row,"remainingQuantity")?).map_err(|_|LONG)?;
        if out.len() > LIMIT {
            return Err(LONG);
        }
    }
    out.push_str("</tbody></table>");
    Ok(())
}
fn ticket(out: &mut String, t: &Value, zone: Tz) -> Local<()> {
    for (field, max) in [
        ("key", 300),
        ("id", 100),
        ("title", 2000),
        ("description", 200000),
        ("requester", 2000),
        ("status", 300),
        ("type", 300),
    ] {
        if !t[field].is_string() && matches!(field, "key" | "id" | "title" | "description")
            || s(t, field).encode_utf16().count() > max
        {
            return Err(BAD_DETAIL);
        }
    }
    let body = s(t, "description");
    write!(out,r#"<section class="ticket"><h3>Ticket {} · {}</h3><p>Type : {} · Statut observé : {}<br>Demandeur : {}<br>Observation : {}</p><div class="text">{}</div></section>"#,
       e(s(t,"id")),e(s(t,"title")),e(item(t,"type","Non connu")),e(item(t,"status","Non connu")),e(item(t,"requester","Non disponible")),
       date(&t["observedAt"],zone,"Date non fournie")?,
       e(if body.trim().is_empty(){"Description détaillée non disponible dans la source fournie."}else{body})).map_err(|_|LONG)?;
    if out.len() > LIMIT {
        return Err(LONG);
    }
    Ok(())
}
fn lines(out: &mut String, plan: &Value) -> Local<()> {
    out.push_str("<h3>Matériel lié à cette intervention</h3>");
    if plan["noMaterialsRequired"] == true {
        out.push_str("<p>Aucun matériel nécessaire, indiqué explicitement.</p>");
    } else if list(plan, "lines").is_empty() {
        out.push_str("<p>Matériel à préciser. L’absence de liste ne signifie pas que rien n’est nécessaire.</p>");
    } else {
        out.push_str(r#"<table><thead><tr><th class="check-col">Pris</th><th>Référence / matériel</th><th class="num">Prévu</th><th class="num">Prêt</th><th>Notes / préparé par</th></tr></thead><tbody>"#);
        for l in list(plan, "lines") {
            write!(out,r#"<tr><td class="check">☐</td><td>{}<br><span class="muted">{}</span></td><td>{} {}</td><td>{}</td><td><div class="text">{}</div>{}</td></tr>"#,
              e(s(l,"label")),e(s(l,"code")),n(l,"quantity")?,unit(l),n(l,"preparedQuantity")?,e(s(l,"note")),e(s(l,"preparedBy"))).map_err(|_|LONG)?;
            if out.len() > LIMIT {
                return Err(LONG);
            }
        }
        out.push_str("</tbody></table>");
    }
    let note = s(plan, "preparationNote");
    if !note.is_empty() {
        write!(
            out,
            r#"<h3>Consignes de préparation</h3><div class="text">{}</div>"#,
            e(note)
        )
        .map_err(|_| LONG)?
    }
    out.push_str(r#"<h3>Compte rendu terrain</h3><p>☐ Réalisée &nbsp; ☐ Partielle &nbsp; ☐ À replanifier</p><div class="notes"></div><p>Actions réalisées / suite à donner : __________________________________________</p><p>Technicien(s) : ________________________ &nbsp; Date : ______________</p></article>"#);
    Ok(())
}
fn article(out: &mut String, doc: &Value, page: usize, total: usize, zone: Tz) -> Local<()> {
    let plan = &doc["plan"];
    let work = plan["owner"]["kind"] == "ticket";
    let people = list(doc, "participantLabels");
    let tickets = list(doc, "tickets");
    if !doc["tickets"].is_array()
        || !doc["participantLabels"].is_array()
        || people.len() > 200
        || tickets.len() > 200
    {
        return Err(CONTEXT);
    }
    let labels = if !people.is_empty() {
        people
            .iter()
            .map(|n| n.as_str().ok_or(CONTEXT))
            .collect::<Local<Vec<_>>>()?
            .join(", ")
    } else if !list(plan, "participantKeys").is_empty() {
        "Libellés non disponibles".to_owned()
    } else {
        "Non affecté".to_owned()
    };
    write!(out,r#"<article class="sheet"><header><p class="muted">Fiche {page} / {total} · {}</p><h2>{}</h2><p class="badge">{}</p></header>"#,
           if work{"Ticket"}else{"Intervention manuelle"},e(s(plan,"title")),e(label(plan))).map_err(|_|LONG)?;
    write!(out,r#"<div class="meta"><div><strong>Site :</strong> {}<br><strong>Adresse :</strong> {}<br><strong>Contact :</strong> {}</div><div><strong>Début :</strong> {}<br><strong>Fin :</strong> {}<br><strong>Techniciens :</strong> {}</div></div>"#,
           e(item(plan,"siteName","À préciser")),e(item(plan,"address","À préciser")),e(item(plan,"contact","Non renseigné")),
           date(&plan["plannedStart"],zone,"Non planifié")?,date(&plan["plannedEnd"],zone,"Non planifié")?,e(&labels)).map_err(|_|LONG)?;
    if tickets.is_empty() {
        write!(
            out,
            r#"<p class="muted">{}</p>"#,
            if work {
                "Le détail du ticket n’a pas été fourni pour cette fiche."
            } else {
                "Intervention manuelle : aucun ticket lié fourni."
            }
        )
        .map_err(|_| LONG)?;
    } else {
        for row in tickets {
            ticket(out, row, zone)?;
        }
    }
    lines(out, plan)
}

pub(super) fn render(desk: &Desk<'_>, selection: &Selection, args: &Value) -> Local<String> {
    let title = argument_text(args, "title", 300, "Fiches de préparation terrain")?;
    let zone_id = argument_text(args, "timeZoneId", 150, desk.zone)?;
    if zone_id.is_empty() || zone_id.chars().any(char::is_control) {
        return Err("Choisissez un fuseau horaire.");
    }
    let zone = schedule::zone(zone_id).map_err(|_| ZONE)?;
    if title.trim().is_empty() {
        return Err("Titre des fiches invalide.");
    }
    let mut selected = Vec::new();
    let mut visits = BTreeSet::new();
    for doc in &selection.docs {
        let plan = &doc["plan"];
        if plan["owner"]["kind"] == "intervention" {
            visits.extend(list(doc, "tickets").iter().map(|t| s(t, "key")));
        }
        selected.push((instant(&plan["plannedStart"])?, s(plan, "id"), doc));
    }
    selected.sort_by(|x, y| x.0.cmp(&y.0).then(x.1.cmp(y.1)));
    let complementary = selected.iter().any(|(_, _, d)| {
        d["plan"]["owner"]["kind"] == "ticket" && visits.contains(s(&d["plan"]["owner"], "key"))
    });
    let active = selected
        .iter()
        .filter(|(_, id, d)| !selection.excluded.contains(*id) && d["plan"]["state"] == "planned")
        .map(|(_, _, d)| &d["plan"])
        .collect::<Vec<_>>();
    let summary = summarize(&active, "")?;
    let mut out = String::new();
    let count = selected.len();
    let title = e(title);
    let when = desk.now.with_timezone(&zone).format("%d/%m/%Y %H:%M");
    write!(out,r#"<!doctype html><html lang="fr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src 'none'; base-uri 'none'; form-action 'none'"><title>{title}</title><style>{STYLE}</style></head><body><header><h1>{title}</h1><p class="muted">GLPI Pilot · préparé le {when} · {}</p></header>"#,e(zone_id)).map_err(|_|LONG)?;
    out.push_str(r#"<p class="note">Contexte rapproché des données connues du poste au moment de l’impression. Ce contrôle ne constitue pas une collecte GLPI ni une synchronisation réseau forcée.</p>"#);
    if !selection.excluded.is_empty() {
        out.push_str(r#"<p class="note">ARCHIVES : des sources sont non vérifiées. Leurs quantités sont exclues de la liste de départ. L’état actuel de ces interventions reste inconnu.</p>"#);
    }
    if complementary {
        out.push_str(r#"<p class="note">Les préparations de tickets et les besoins complémentaires de visite sont cumulés, chaque fiche une seule fois. Vérifiez les éventuels doublons saisis sur deux fiches distinctes.</p>"#);
    }
    out.push_str("<p>Ces fiches décrivent les interventions sélectionnées et le matériel prévu. Elles ne certifient ni une disponibilité en stock ni la résolution des tickets GLPI.</p>");
    write!(out,"<h2>Liste de départ</h2><p>{count} fiche(s) · {} intervention(s) prévues à préparer. Les interventions terminées ou annulées restent imprimables mais sont exclues de cette liste de départ.</p>",summary["planCount"].as_u64().ok_or(INVALID)?).map_err(|_|LONG)?;
    if let Some(n) = summary["unspecifiedCount"].as_u64().filter(|n| *n > 0) {
        write!(
            out,
            r#"<p class="badge">{n} intervention(s) : matériel encore à préciser.</p>"#
        )
        .map_err(|_| LONG)?;
    }
    materials(&mut out, list(&summary, "materials"))?;
    for warning in list(&summary, "warnings") {
        write!(out, "<p>{}</p>", e(warning.as_str().ok_or(INVALID)?)).map_err(|_| LONG)?;
    }
    for (index, (_, _, doc)) in selected.into_iter().enumerate() {
        article(&mut out, doc, index + 1, count, zone)?;
        if out.len() > LIMIT {
            return Err(LONG);
        }
    }
    out.push_str("</body></html>");
    if out.len() > LIMIT {
        return Err(LONG);
    }
    Ok(out)
}
