//! Public envelopes and compare-and-save semantics for the local register.
use super::*;

pub(super) fn catalogue(db: &Register) -> Local<Value> {
    let id = catalogue_id();
    let item = db.items.get(&id);
    let value = item.map_or_else(records::defaults, |it| it.payload["catalogue"].clone());
    records::validate_catalogue(&value)?;
    Ok(
        json!({"catalogue":value,"revision":item.map_or(0,|x|x.revision),"pending":item.is_some_and(|x|x.pending),
        "conflicts":item.map_or(0,|x|x.conflicts),"readOnly":item.is_some_and(|x|x.conflicts!=0),"id":id}),
    )
}
pub(super) fn expected(a: &Value) -> Local<u64> {
    a["expectedRevision"]
        .as_i64()
        .filter(|x| *x >= 0)
        .map(|x| x as u64)
        .ok_or("Relisez la contribution avant de la modifier : sa version locale est nécessaire.")
}
pub(super) fn save_catalogue(db: &mut Register, a: &Value, author: &str) -> Local<Value> {
    let proposed = argument(a, "catalogue")?;
    let expected = expected(a)?;
    let proposed = &records::canonical_catalogue(proposed)?;
    let previous = catalogue(db)?;
    if previous["revision"] != expected {
        return Err(STALE);
    }
    records::validate_catalogue_change(&previous["catalogue"], proposed)?;
    let payload = json!({"schema":"glpi-pilot.field-catalogue","format":1,"resolvedConflictKeys":[],"catalogue":proposed});
    records::validate_catalogue_document(&payload)?;
    if team::wire(&payload, false)?.len() > 2 * 1024 * 1024 {
        return Err(records::ERR_PAYLOAD);
    }
    db.put(expected, CATALOGUE, payload, author)?;
    catalogue(db)
}
pub(super) fn versions(db: &Register, a: &Value) -> Local<Value> {
    let id = text(a, "id", 32)?;
    let v = db.items.get(id).ok_or(MISSING)?;
    let offset = number(a, "offset", 0, 0, 1000000)?;
    let current = json!({"id":id,"kind":v.kind,"revision":v.revision,"pending":v.pending,"conflicts":v.conflicts,
       "payload":v.payload,"createdAt":v.created_at,"updatedAt":v.updated_at,"author":v.author,
       "centralRevision":0,"deleted":false,"mutationId":v.mutation_id});
    Ok(
        json!({"items":[],"current":current,"expectedRevision":v.revision,"offset":offset,"total":v.conflicts,
        "message":"Les deux versions sont conservées. Aucun choix automatique ne remplace une préparation en conflit."}),
    )
}
pub(super) fn resolve(db: &Register, a: &Value) -> Local<Value> {
    if !flag(a, "confirmed", false)? {
        return Err("Confirmez le choix après avoir comparé les deux versions.");
    }
    let id = text(a, "id", 32)?;
    let revision = expected(a)?;
    text(a, "conflictId", 64)?;
    if !matches!(text(a, "choice", 20)?, "current" | "incoming") {
        return Err("Choisissez explicitement une des deux versions.");
    }
    let item = db.items.get(id).ok_or(MISSING)?;
    if item.revision != revision {
        return Err("La contribution a changé ; relisez les versions avant confirmation du choix.");
    }
    // This private register never admits a shared conflict.
    Err("Ce conflit a déjà été résolu ou n’existe plus.")
}
