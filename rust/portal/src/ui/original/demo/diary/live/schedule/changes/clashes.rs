//! Reviews bind the complete stored group and every latest revision to the
//! active installation, profile and workspace. Never accept a replacement item
//! or a client-selected file path as input to a resolution.
use super::*;
use crate::team::clashes::Group;
mod host;
#[cfg(test)]
mod tests;
pub(super) mod versions;

pub(in crate::ui::original) const OPS: &[&str] = &[
    "calendar.conflicts.list",
    "calendar.conflicts.get",
    "calendar.conflicts.export",
    "calendar.conflicts.resolve",
];
const GONE: &str =
    "Cette comparaison a expiré ou le stockage a changé. Ouvrez à nouveau les versions à examiner.";
const NEWER: &str =
    "Le planning a changé depuis la comparaison. Rechargez les versions avant de choisir.";
const CANNOT_EXPORT: &str = "L’export des versions ne peut pas remplacer le stockage actif.";
const UNAVAILABLE: &str = "Cette modification partagée n’est plus disponible pour examen.";
struct Review {
    id: String,
    token: String,
    until: Clock,
    digest: String,
    expected: String,
}
#[derive(Default)]
pub(in crate::ui::original) struct Reviews {
    scope: String,
    active: VecDeque<Review>,
}
trait LocalIo {
    fn guard(&self) -> Local<()>;
    fn export(&mut self, doc: &Value) -> Local<Value>;
    fn now(&self) -> String {
        team::stamp()
    }
    fn token(&mut self) -> Local<String> {
        team::guid()
    }
}
fn text<'a>(a: &'a Value, k: &str, n: usize, error: &'static str) -> Local<&'a str> {
    match &a[k] {
        Value::Null => Ok(""),
        Value::String(s) if s.encode_utf16().count() <= n => Ok(s),
        _ => Err(error),
    }
}
fn digest<T: Serialize>(v: &T) -> Local<String> {
    serde_json::to_vec(v).map(crate::hash).map_err(|_| INVALID)
}
fn list(cache: &Cache, a: &Value) -> Local<Value> {
    let offset = a
        .get("offset")
        .map_or(Some(0), Value::as_u64)
        .filter(|n| *n <= 100_000)
        .ok_or("Valeur numérique hors limites : offset")? as usize;
    let limit = a
        .get("limit")
        .map_or(Some(20), Value::as_u64)
        .filter(|n| (1..=50).contains(n))
        .ok_or("Valeur numérique hors limites : limit")? as usize;
    let mut groups = Vec::new();
    for g in cache.clashes.groups.values().filter(|g| !g.resolved) {
        groups.push((g.recorded_at.parse::<Instant>().map_err(|_| INVALID)?, g))
    }
    groups.sort_by(|(x, a), (y, b)| y.cmp(x).then_with(|| a.id.cmp(&b.id)));
    let total = groups.len();
    let rows:Vec<_>=groups.into_iter().skip(offset).take(limit).map(|(_,g)|json!({
        "id":g.id,"title":format!("Modification de {} élément(s) du planning",g.members.len()),
        "recordedAt":g.recorded_at,"itemCount":g.members.len(),
        "reason":"Des modifications simultanées ont été conservées pour examen commun.","resolved":false
    })).collect();
    Ok(
        json!({"groups":rows,"total":total,"offset":offset,"limit":limit,"hasMore":rows.len()==limit}),
    )
}
impl Reviews {
    fn bind(&mut self, scope: String) {
        if self.scope != scope {
            self.active.clear();
            self.scope = scope;
        }
        let now = Clock::now();
        self.active.retain(|p| p.until > now)
    }
    fn open(&mut self, cache: &Cache, a: &Value, io: &mut impl LocalIo) -> Local<Value> {
        let id = text(a, "id", 80, "Champ texte invalide : id")?;
        if id.encode_utf16().count() != 32 {
            return Err("Identité du lot concurrent invalide.");
        }
        let g = cache.clashes.groups.get(id).ok_or(UNAVAILABLE)?;
        let latest = g.latest(cache)?;
        let mut items = Vec::new();
        for (m, current) in g.members.iter().zip(&latest) {
            items.push(json!({"id":m.item_id,"current":versions::version(current)?,
                "incoming":versions::version(&m.incoming)?,"suggestions":versions::suggest(current,&m.incoming)?,
                "reason":m.reason}));
        }
        let token = io.token()?;
        let review = Review {
            id: g.id.clone(),
            token: token.clone(),
            until: Clock::now() + Duration::from_secs(1200),
            digest: digest(&g.members)?,
            expected: digest(&latest)?,
        };
        io.guard()?;
        if self.active.len() >= 10 {
            self.active.pop_front();
        }
        self.active.push_back(review);
        Ok(json!({"id":g.id,"recordedAt":g.recorded_at,
            "reason":"Examinez l’ensemble de cette modification. Le choix s’applique à tous ses éléments dans une seule transaction.",
            "items":items,"token":token}))
    }
    fn request(
        &mut self,
        tx: &Transaction<'_>,
        op: &str,
        a: &Value,
        io: &mut impl LocalIo,
    ) -> Local<Value> {
        slots::access(tx.role)?;
        io.guard()?;
        if tx.view.simulated || !OPS.contains(&op) {
            return Err(PROFILE);
        }
        match op {
            "calendar.conflicts.list" => return list(tx.cache, a),
            "calendar.conflicts.get" => return self.open(tx.cache, a, io),
            _ => (),
        }
        let token = text(a, "token", 32, "Champ texte invalide : token")?;
        let review = self
            .active
            .iter()
            .find(|p| p.token == token && p.until > Clock::now())
            .ok_or(GONE)?;
        let group = tx.cache.clashes.groups.get(&review.id);
        if op == "calendar.conflicts.export" {
            let g = group.ok_or("Versions introuvables.")?;
            let mut view = serde_json::to_value(g).map_err(|_| INVALID)?;
            view["latest"] = json!(g.latest(tx.cache)?);
            return io.export(&json!({"schema":"glpi-pilot.calendar-conflicts","format":1,"exportedAt":io.now(),"group":view}));
        }
        let choice = text(a, "choice", 20, "Champ texte invalide : choice")?;
        if !matches!(choice, "current" | "incoming" | "merge") {
            return Err("Choisissez la version actuelle ou la proposition conservée.");
        }
        let group = group.ok_or("Cette modification n’est plus disponible.")?;
        if digest(&group.members)? != review.digest {
            return Err("Les versions conservées ont changé. Rechargez leur comparaison.");
        }
        if choice == "merge" && group.members.len() != 1 {
            return Err("Les modifications groupées restent indissociables.");
        }
        let latest = group.latest(tx.cache)?;
        if digest(&latest)? != review.expected {
            return Err(NEWER);
        }
        let when = io.now();
        let decision = versions::Decision {
            arguments: a,
            choice,
            author: tx.author,
            now: &when,
        };
        let mut checks = Vec::new();
        let mut changes = Vec::new();
        for (m, current) in group.members.iter().zip(latest) {
            changes.push(decision.item(&current, &m.incoming, &mut checks)?);
        }
        if !checks.is_empty()
            && let Some(answer) = confirm(tx, group, &checks, a, token)?
        {
            return Ok(answer);
        }
        if Clock::now() >= review.until {
            return Err(GONE);
        }
        tx.store
            .resolve_agenda_group(tx.role, &group.id, changes, || io.guard())?;
        self.active.retain(|p| p.token != token);
        Ok(json!({"resolved":true,"pending":true,
            "message":"Le choix est enregistré pour l’ensemble de la modification ; il sera synchronisé avec l’espace partagé."}))
    }
}
fn confirm(
    tx: &Transaction<'_>,
    group: &Group,
    checks: &[Edit],
    a: &Value,
    token: &str,
) -> Local<Option<Value>> {
    let removed = group
        .members
        .iter()
        .filter(|m| m.incoming.deleted)
        .map(|m| m.item_id.as_str())
        .collect();
    let outcome = tx.review_excluding(checks, &removed)?;
    if outcome["requiresCorrection"] == true {
        return Err(
            "La proposition conservée contient un horaire à corriger avant son application.",
        );
    }
    if outcome["requiresConfirmation"] == true {
        let accepted = a
            .get("allowConflicts")
            .map_or(Some(false), Value::as_bool)
            .ok_or("Choix invalide : allowConflicts")?;
        if !accepted
            || text(
                a,
                "conflictFingerprint",
                64,
                "Champ texte invalide : conflictFingerprint",
            )? != outcome["conflictFingerprint"]
        {
            return Ok(Some(json!({"resolved":false,"requiresConfirmation":true,
                "issues":outcome["issues"],"conflictFingerprint":outcome["conflictFingerprint"],"token":token})));
        }
    }
    Ok(None)
}
fn events() -> [(&'static str, Value); 2] {
    [
        ("calendar.changed", json!({"conflictsResolved":true})),
        ("library.changed", json!({"team":true})),
    ]
}
