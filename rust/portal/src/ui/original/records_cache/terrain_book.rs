//! The working reference is shared by the Windows profile. The editor owns
//! a draft and two independent previews. Only an explicit apply may replace
//! the encrypted reference. A historical observation keeps its own dictionary.
use super::*;
use demo::terrain::reference::{self, detect};
mod corrections;
#[cfg(test)]
mod decisions;
mod entries;
mod host;
mod listing;
mod overrides;
pub(in crate::ui::original) mod patches;
mod projection;
mod records;
mod services;
#[cfg(test)]
mod tests;
mod tours;
pub(in crate::ui::original) use tours::Scheduled;
mod transfers;

pub(in crate::ui::original) const OPS: &[&str] = &[
    "terrain.tours.projection",
    "terrain.tours.projectionMove",
    "terrain.tours.projectionSave",
    "terrain.tours.projectionExport",
    "terrain.tours.point",
    "terrain.tours.move",
    "terrain.tours.stopEdit",
    "terrain.tours.compare",
    "terrain.tours.proximity",
    "terrain.tours.rebuild",
    "terrain.tours.state",
    "terrain.tours.list",
    "terrain.tours.day",
    "terrain.tours.basket",
    "terrain.tours.select",
    "terrain.tours.create",
    "terrain.tours.createFromSearch",
    "terrain.tours.open",
    "terrain.tours.edit",
    "terrain.tours.stops",
    "terrain.tours.calculate",
    "terrain.tours.reconciliation",
    "terrain.tours.capacity",
    "terrain.tours.allocate",
    "terrain.tours.transition",
    "terrain.tours.route",
    "terrain.tours.weather",
    "terrain.tours.departure",
    "terrain.tours.export",
    "terrain.tours.save",
    "terrain.tours.duplicate",
    "terrain.tours.delete",
    "terrain.tours.delay",
    "terrain.services.get",
    "terrain.services.save",
    "terrain.reference.state",
    "terrain.reference.list",
    "terrain.reference.detail",
    "terrain.reference.lookup",
    "terrain.reference.upsert",
    "terrain.reference.delete",
    "terrain.reference.configure",
    "terrain.reference.reset",
    "terrain.reference.simulate",
    "terrain.reference.promote",
    "terrain.reference.preview",
    "terrain.reference.previewPage",
    "terrain.reference.apply",
    "terrain.reference.import",
    "terrain.reference.importPage",
    "terrain.reference.importApply",
    "terrain.reference.export",
    "terrain.review.list",
    "terrain.review.detail",
    "terrain.review.correct",
    "terrain.correction.prepare",
    "terrain.correction.sites",
    "terrain.correction.apply",
];
const KIND: &str = "Type de référence inconnu.";
const INVALID: &str = "La liste de villes est invalide : au maximum 1000 villes et 120 caractères pour le nom de colonne.";
const CHANGED: &str =
    "Le brouillon du référentiel a changé. Rechargez sa liste avant de poursuivre.";
const STALE: &str = "Cet aperçu est périmé. Relancez la simulation sur le relevé actuel.";
const NO_PREVIEW: &str = "Simulez le référentiel avant son application.";
const CONFLICT: &str = "Le référentiel enregistré a changé depuis l’ouverture du brouillon. Rechargez-le avant de préparer l’application.";

fn s<'a>(v: &'a Value, k: &str) -> &'a str {
    v[k].as_str().unwrap_or("")
}
fn rows<'a>(v: &'a Value, k: &str) -> Local<&'a [Value]> {
    v[k].as_array().map(Vec::as_slice).ok_or(INVALID)
}
fn native(file: &LocalFileState) -> Local<&[String]> {
    file.table
        .headers
        .get(..file.terrain_width.unwrap_or(file.table.headers.len()))
        .ok_or(STALE)
}
fn text<'a>(v: &'a Value, k: &str, max: usize) -> Local<&'a str> {
    if v[k].is_null() {
        return Ok("");
    }
    v[k].as_str()
        .filter(|s| s.encode_utf16().count() <= max)
        .ok_or(match k {
            "id" => "Champ texte invalide : id",
            "technician" => "Champ texte invalide : technician",
            "order" => "Champ texte invalide : order",
            "firstCity" => "Champ texte invalide : firstCity",
            "cityId" => "Champ texte invalide : cityId",
            "siteId" => "Champ texte invalide : siteId",
            "reason" => "Champ texte invalide : reason",
            "state" => "Champ texte invalide : state",
            "calendarConflictFingerprint" => "Champ texte invalide : calendarConflictFingerprint",
            "filter" => "Champ texte invalide : filter",
            "token" => "Champ texte invalide : token",
            "kind" => "Champ texte invalide : kind",
            "title" => "Champ texte invalide : title",
            "search" => "Champ texte invalide : search",
            "titleColumn" => "Champ texte invalide : titleColumn",
            "locationColumn" => "Champ texte invalide : locationColumn",
            "term" => "Champ texte invalide : term",
            "requiredContext" => "Champ texte invalide : requiredContext",
            "contextColumn" => "Champ texte invalide : contextColumn",
            "parent" => "Champ texte invalide : parent",
            "previewToken" => "Champ texte invalide : previewToken",
            "placeKey" => "Champ texte invalide : placeKey",
            "name" => "Champ texte invalide : name",
            "date" => "Champ texte invalide : date",
            "type" => "Champ texte invalide : type",
            "technicianKey" => "Champ texte invalide : technicianKey",
            "visitDate" => "Champ texte invalide : visitDate",
            _ => INVALID,
        })
}
fn flag(a: &Value, k: &str, default: bool) -> Local<bool> {
    a.get(k)
        .map_or(Some(default), Value::as_bool)
        .ok_or(match k {
            "saved" => "Choix invalide : saved",
            "confirmed" => "Choix invalide : confirmed",
            "enabled" => "Choix invalide : enabled",
            "referenceDraft" => "Choix invalide : referenceDraft",
            "clear" => "Choix invalide : clear",
            "selected" => "Choix invalide : selected",
            "all" => "Choix invalide : all",
            "mine" => "Choix invalide : mine",
            "includeEmptySites" => "Choix invalide : includeEmptySites",
            "discardDraft" => "Choix invalide : discardDraft",
            "allStatuses" => "Choix invalide : allStatuses",
            "allowCalendarConflicts" => "Choix invalide : allowCalendarConflicts",
            _ => INVALID,
        })
}
fn kind(a: &Value, default: bool) -> Local<&'static str> {
    if default && a["kind"].is_null() {
        return Ok("cities");
    }
    match text(a, "kind", 20)? {
        "city" => Ok("cities"),
        "site" => Ok("sites"),
        "building" => Ok("buildings"),
        _ => Err(KIND),
    }
}
fn page(a: &Value) -> Local<(usize, usize)> {
    let offset = a
        .get("offset")
        .map_or(Some(0), Value::as_u64)
        .filter(|n| *n <= 1_000_000)
        .ok_or("Valeur numérique hors limites : offset")?;
    let limit = a
        .get("limit")
        .map_or(Some(50), Value::as_u64)
        .filter(|n| (1..=200).contains(n))
        .ok_or("Valeur numérique hors limites : limit")?;
    Ok((offset as usize, limit as usize))
}
fn paged(list: &[Value], a: &Value) -> Local<Value> {
    let (offset, limit) = page(a)?;
    Ok(
        json!({"offset":offset,"limit":limit,"total":list.len(),"items":list.iter().skip(offset).take(limit).collect::<Vec<_>>()}),
    )
}
fn configuration(data: &Value) -> Value {
    json!({"enabled":data["enabled"],"titleColumn":data["titleColumn"],"locationColumn":data["locationColumn"],"sourcePriority":data["sourcePriority"]})
}
fn configured(data: &Value) -> Value {
    let mut result = data.clone();
    result["configuration"] = configuration(data);
    result
}

struct Context<'a> {
    role: Role,
    revision: u64,
    saved: &'a Value,
    effective: &'a Value,
    file: Option<&'a LocalFileState>,
    historical: bool,
}
impl Context<'_> {
    fn current(&self) -> bool {
        self.file.is_some() && !self.historical
    }
    fn annotate(&self, value: &mut Value) {
        let kind = if self.file.is_some_and(|f| f.cached && f.archive.is_none()) {
            "cache"
        } else if self.historical {
            "archive"
        } else if self.file.is_none() {
            "none"
        } else {
            "current"
        };
        value["preservedObservation"] = json!(self.historical);
        value["observationKind"] = json!(kind);
        value["target"] = json!(if self.current() {
            "working-reference-and-observation"
        } else {
            "working-reference"
        });
    }
    fn stamp(&self) -> Local<String> {
        let mut stamp = json!([self.revision, self.historical]);
        if let Some(file) = self.file {
            stamp = json!([
                stamp,
                file.loaded_at,
                file.fingerprint,
                file.cached,
                file.test_mode,
                native(file)?,
                file.table.rows().len(),
                file.mapping.interpretation()["columnMappings"]
            ]);
        }
        Ok(crate::hash(stamp.to_string()))
    }
}
struct Preview {
    token: String,
    revision: u64,
    version: u64,
    stamp: String,
    report: projection::Report,
}
#[derive(Default)]
pub(in crate::ui::original) struct Book {
    exercise: Option<(String, Box<Book>)>,
    tours: tours::Tours,
    corrections: corrections::Session,
    test_decisions: Option<Value>,
    exercise_providers: Option<crate::workspace::providers::Settings>,
    draft: Value,
    baseline: Value,
    version: u64,
    preview: Option<Preview>,
    import: Option<transfers::Import>,
}
trait LocalIo {
    fn token(&mut self) -> Local<String> {
        team::guid()
    }
    fn select(&mut self) -> Local<Option<(String, List)>>;
    fn export(&mut self, table: List) -> Local<Value>;
    fn commit(&mut self, cities: &Value) -> Local<()>;
}
struct Answer {
    value: Value,
    next: u64,
    projected: Option<List>,
    events: Vec<&'static str>,
}
impl Book {
    fn load(&mut self, saved: &Value) -> Local<()> {
        if self.draft.is_null() || self.baseline != *saved && self.draft == self.baseline {
            self.replace(saved.clone(), true)?;
        }
        Ok(())
    }
    fn replace(&mut self, data: Value, rebase: bool) -> Local<()> {
        entries::validate(&data)?;
        let version = self
            .version
            .checked_add(1)
            .filter(|n| *n <= i32::MAX as u64)
            .ok_or(CHANGED)?;
        if rebase {
            self.baseline = data.clone()
        }
        self.draft = data;
        self.version = version;
        self.preview = None;
        self.import = None;
        Ok(())
    }
    fn check(&self, a: &Value) -> Local<()> {
        let version = a
            .get("draftVersion")
            .map_or(Some(-1), Value::as_i64)
            .filter(|n| (-1..=i32::MAX as i64).contains(n))
            .ok_or("Valeur numérique hors limites : draftVersion")?;
        if version != self.version as i64 {
            return Err(CHANGED);
        }
        Ok(())
    }
    fn state(&self, ctx: &Context<'_>) -> Local<Value> {
        let d = &self.draft;
        let mut warnings = detect::inspect(d)?;
        warnings.truncate(100);
        let mut answer = json!({"revision":ctx.revision,"draftVersion":self.version,"dirty":self.draft!=self.baseline,
            "conflicted":self.baseline!=*ctx.saved,"cities":rows(d,"cities")?.len(),"sites":rows(d,"sites")?.len(),
            "buildings":rows(d,"buildings")?.len(),"sitesWithoutCity":rows(d,"sites")?.iter().filter(|r|r["cityId"]=="").count(),
            "configuration":configuration(d),"warnings":warnings,"sourceLoaded":ctx.file.is_some(),"historical":ctx.historical});
        ctx.annotate(&mut answer);
        Ok(answer)
    }
    fn require(&self, ctx: &Context<'_>, a: &Value) -> Local<&Preview> {
        let p = self.preview.as_ref().ok_or(NO_PREVIEW)?;
        if text(a, "token", 40)? != p.token
            || p.revision != ctx.revision
            || p.version != self.version
            || *ctx.saved != self.baseline
            || p.stamp != ctx.stamp()?
        {
            return Err(STALE);
        }
        Ok(p)
    }
    fn preview_page(&self, ctx: &Context<'_>, a: &Value) -> Local<Value> {
        let p = self.require(ctx, a)?;
        let mut page = paged(&p.report.changes, a)?;
        page["token"] = json!(p.token);
        page["revision"] = json!(p.revision);
        page["draftVersion"] = json!(p.version);
        page["totalRows"] = json!(p.report.total);
        page["changedRows"] = json!(p.report.changed);
        page["limited"] = json!(p.report.changed > p.report.changes.len());
        ctx.annotate(&mut page);
        Ok(page)
    }
    fn apply(&mut self, ctx: &Context<'_>, a: &Value, io: &mut impl LocalIo) -> Local<Answer> {
        let preview = self.require(ctx, a)?;
        if !flag(a, "confirmed", false)? {
            return Err("Confirmez l’enregistrement du référentiel de travail.");
        }
        let projected = ctx
            .file
            .filter(|_| ctx.current())
            .map(|file| preview.report.materialize(file))
            .transpose()?;
        let mut events = vec![];
        if self.draft != *ctx.saved {
            events.push("session.changed")
        }
        let increment = events.len() as u64 + u64::from(ctx.current());
        let next = ctx.revision.checked_add(increment).ok_or(STALE)?;
        events.push("settings.changed");
        events.push(if ctx.current() {
            "session.changed"
        } else {
            "terrain.reference.changed"
        });
        // Validate and build the complete result before committing. A cancelled
        // or stale disk write keeps the pending preview available for retry.
        let mut accepted = Self {
            version: self.version,
            ..Default::default()
        };
        accepted.replace(self.draft.clone(), true)?;
        let mut value = accepted.state(ctx)?;
        value["revision"] = json!(next);
        value["conflicted"] = json!(false);
        io.commit(&accepted.draft)?;
        *self = accepted;
        Ok(Answer {
            value,
            next,
            projected,
            events,
        })
    }
    fn request(
        &mut self,
        ctx: &Context<'_>,
        op: &str,
        a: &Value,
        io: &mut impl LocalIo,
    ) -> Local<Answer> {
        if ctx.role == Role::User {
            return Err(personal::DENIED);
        }
        let op = op.strip_prefix("terrain.reference.").ok_or(UNAVAILABLE)?;
        if !(matches!(op, "previewPage" | "apply" | "importPage" | "importApply")
            || op == "lookup" && flag(a, "saved", false)?)
        {
            self.load(ctx.saved)?;
        }
        let value = match op {
            "state" => self.state(ctx)?,
            "list" | "lookup" => listing::list(&self.draft, a, ctx, self.version, op == "lookup")?,
            "detail" => listing::detail(&self.draft, a, ctx.revision, self.version)?,
            "upsert" | "delete" | "configure" | "promote" => {
                self.check(a)?;
                self.replace(entries::edit(self.draft.clone(), op, a)?, false)?;
                self.state(ctx)?
            }
            "reset" => {
                self.check(a)?;
                self.replace(ctx.saved.clone(), true)?;
                self.state(ctx)?
            }
            "simulate" => {
                self.check(a)?;
                projection::simulate(&self.draft, a, self.version)?
            }
            "preview" => {
                self.check(a)?;
                if a["revision"] != ctx.revision {
                    return Err("Le relevé a changé. Actualisez cet écran avant de poursuivre.");
                }
                if self.baseline != *ctx.saved {
                    return Err(CONFLICT);
                }
                let report = projection::Report::preview(ctx, &self.draft)?;
                let token = io.token()?;
                self.preview = Some(Preview {
                    token: token.clone(),
                    revision: ctx.revision,
                    version: self.version,
                    stamp: ctx.stamp()?,
                    report,
                });
                self.preview_page(ctx, &json!({"token":token}))?
            }
            "previewPage" => self.preview_page(ctx, a)?,
            "apply" => return self.apply(ctx, a, io),
            "import" | "importPage" | "importApply" | "export" => self.transfer(ctx, op, a, io)?,
            _ => return Err(UNAVAILABLE),
        };
        Ok(Answer {
            value,
            next: ctx.revision,
            projected: None,
            events: vec![],
        })
    }
}

impl Book {
    fn decision(
        &mut self,
        ctx: &Context<'_>,
        op: &str,
        a: &Value,
        key: &str,
        path: Option<&std::path::Path>,
        callbacks: (impl FnOnce() -> Local<String>, impl Fn() -> Local<()>),
    ) -> Local<Answer> {
        if ctx.role == Role::User {
            return Err(personal::DENIED);
        }
        let (generate, guard) = callbacks;
        guard()?;
        let disk = path.map(overrides::Snapshot::open).transpose()?;
        let current = if let Some(store) = &disk {
            store.load()?
        } else {
            self.test_decisions.clone().unwrap_or_else(overrides::empty)
        };
        let mut pending = self.corrections.clone();
        let mut reply = pending.request(ctx, op, a, key, &current, generate)?;
        if let Some(after) = reply.preview.take() {
            let access = tours::Access {
                root: path,
                source: key,
                search: None,
                prefs: None,
            };
            reply.value["tours"] = self.tours.preview(
                ctx,
                access,
                &current,
                &after,
                rows(&reply.value, "tickets")?,
                &guard,
            )?;
        }
        let mut next = ctx.revision;
        guard()?;
        if let Some(saved) = reply.next {
            next = next.checked_add(1).ok_or(CHANGED)?;
            if reply.projected.is_none() || ctx.file.is_none() {
                return Err(INVALID);
            }
            if let Some(store) = disk {
                store.save(&saved, guard)?;
            } else {
                self.test_decisions = Some(saved);
            }
            self.preview = None;
            pending.acknowledge();
        }
        self.corrections = pending;
        Ok(Answer {
            value: reply.value,
            next,
            projected: reply.projected,
            events: vec![],
        })
    }
}
