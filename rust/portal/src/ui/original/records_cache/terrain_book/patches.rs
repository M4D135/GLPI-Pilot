//! Shared sites of the original editor. The atlas and native map have their own
//! document. Never replace that document in place of the working reference.
use super::*;
use crate::{atlas::draft::patch::sites as files64, workspace};
use std::path::{Path, PathBuf};
use std::time::{Duration, Instant};
mod codec;
#[cfg(test)]
mod tests;

const EXPIRED: &str =
    "Le contexte du patch a changé ou son aperçu a expiré. Rechargez le comparatif.";
const HISTORY: &str = "Fermez l’archive avant d’appliquer un patch au référentiel de travail.";
const DIRTY: &str =
    "Enregistrez ou abandonnez le brouillon du référentiel avant de préparer le patch des sites.";
const CONFIRM: &str = "Confirmez les valeurs du comparatif avant d’appliquer le patch.";
// This exact refusal belongs to the frozen 6.4 protocol. Translate at the UI boundary.
const ADMIN: &str = "Cette commande nécessite le profil Administrateur de GLPI-AIPilot.";
pub(in crate::ui::original) fn displayed_error(reason: &str) -> Option<String> {
    (reason == ADMIN)
        .then(|| "Cette commande nécessite le profil Administrateur de GLPI Pilot.".into())
}
const DENIED: &str = "Cette opération nécessite le profil Technicien ou Administrateur.";
const SHARE: &str = "La consultation et le contrôle des mises à jour de ce poste nécessitent le profil Administrateur.";
const TTL: Duration = Duration::from_secs(30 * 60);

pub(in crate::ui::original) fn access(role: Role, op: &str) -> Local<()> {
    // The 6.4 operator may consume an approved sites update. Administration,
    // selecting the distribution and reading application packages stay separate.
    match role {
        Role::Admin => Ok(()),
        Role::User => Err(DENIED),
        Role::Tech if op == "admin.sites.export" => Err(ADMIN),
        Role::Tech
            if matches!(
                op,
                "update.sites.preview" | "update.sites.page" | "update.sites.apply"
            ) =>
        {
            Ok(())
        }
        Role::Tech => Err(SHARE),
    }
}

struct Review {
    token: String,
    expires: Instant,
    epoch: i64,
    revision: u64,
    source: String,
    folder: workspace::SitePatchSource,
    profile: Profile,
    hash: String,
    len: usize,
    baseline: String,
    merged: Value,
    changes: Vec<Value>,
}
#[derive(Default)]
pub(in crate::ui::original) struct State {
    review: Option<Review>,
}
struct Context64<'a> {
    root: &'a Path,
    source: &'a str,
    settings: &'a Value,
    editor: &'a Book,
    historical: bool,
    profile: Profile,
    epoch: i64,
    revision: u64,
}
impl Context64<'_> {
    fn folder(&self) -> Local<workspace::SitePatchSource> {
        let role = self.profile.active();
        let db = workspace::Store::open(self.root, self.source, role)?;
        db.site_patch_source(role)
    }
    fn check(&self, op: &str) -> Local<()> {
        access(self.profile.active(), op)?;
        if self.historical {
            return Err(HISTORY);
        }
        if !self.editor.draft.is_null() && self.editor.draft != self.editor.baseline {
            return Err(DIRTY);
        }
        Ok(())
    }
    fn baseline(&self) -> Local<String> {
        Ok(crate::hash(team::wire(&self.settings["cities"], false)?))
    }
}
trait Control {
    fn guard(&self) -> Local<()>;
    fn choose(&self) -> Local<Option<PathBuf>>;
    fn confirm(&self, question: &str) -> bool;
    fn save(&mut self, settings: &Value) -> Local<()>;
}

impl Review {
    fn open(ctx: &Context64<'_>) -> Local<Self> {
        let folder = ctx.folder()?;
        let (hash, bytes) = folder.read(None)?;
        let (merged, changes) = codec::compare(&ctx.settings["cities"], &bytes)?;
        Ok(Self {
            token: team::guid()?,
            expires: Instant::now() + TTL,
            epoch: ctx.epoch,
            profile: ctx.profile,
            revision: ctx.revision,
            source: ctx.source.to_owned(),
            folder,
            hash,
            len: bytes.len(),
            baseline: ctx.baseline()?,
            merged,
            changes,
        })
    }
    fn validate(&self, ctx: &Context64<'_>, a: &Value) -> Local<()> {
        if text(a, "token", 40)? != self.token
            || self.epoch != ctx.epoch
            || self.profile != ctx.profile
            || self.revision != ctx.revision
            || self.source != ctx.source
            || Instant::now() > self.expires
            || self.baseline != ctx.baseline()?
            || self.folder != ctx.folder()?
        {
            return Err(EXPIRED);
        }
        Ok(())
    }
    fn totals(&self) -> Value {
        let n = |kind: &str| self.changes.iter().filter(|v| v["kind"] == kind).count();
        json!({"added":n("Ajout"),"modified":n("Modification"),"unchanged":n("Identique"),"sha256":self.hash})
    }
    fn page(&self, a: &Value) -> Local<Value> {
        let mut result = paged(&self.changes, a)?;
        result["token"] = json!(self.token);
        for (k, v) in self.totals().as_object().ok_or(INVALID)? {
            result[k] = v.clone();
        }
        Ok(result)
    }
}
struct Outcome {
    reply: Value,
    settings: Option<Value>,
    revision: u64,
}

fn backup(root: &Path, old: &Value, check: impl Fn() -> Local<()>) -> Local<PathBuf> {
    check()?;
    let dir = root.join("Backups");
    team::make_local(&dir)?;
    let _pins = crate::transfer::pin(&dir)?;
    let name = format!(
        "sites-avant-patch-{}-{}.bin",
        chrono::DateTime::<chrono::Utc>::from(std::time::SystemTime::now()).format("%Y%m%d-%H%M%S"),
        team::guid()?
    );
    let path = dir.join(name);
    let snapshot = json!({"format":1,"cities":old});
    let protected = workspace::sealed(&snapshot)?;
    team::write_checked(&path, &protected, false, check)?;
    let read: Value = workspace::decode(&path)?;
    if read != snapshot {
        return Err("La sauvegarde du référentiel est illisible. Aucun changement appliqué.");
    }
    Ok(path)
}

impl State {
    fn request(
        &mut self,
        ctx: &Context64<'_>,
        op: &str,
        a: &Value,
        io: &mut impl Control,
    ) -> Local<Outcome> {
        ctx.check(op)?;
        io.guard()?;
        let reply = |value| {
            Ok(Outcome {
                reply: value,
                settings: None,
                revision: ctx.revision,
            })
        };
        match op {
            "admin.sites.export" => {
                let Some(dir) = io.choose()? else {
                    return reply(json!({"cancelled":true}));
                };
                io.guard()?;
                if !io.confirm(&format!("Exporter les sites enregistrés avec leurs contacts dans un nouveau sous-dossier de {} ?",dir.display())){
                    return reply(json!({"cancelled":true}));
                }
                io.guard()?;
                let (data, rows) = codec::export(&ctx.settings["cities"])?;
                let (folder, sha256) = files64::stage(&dir, &data, || io.guard())?;
                return reply(
                    json!({"cancelled":false,"folder":folder,"rows":rows,"sha256":sha256}),
                );
            }
            "update.sites.preview" => {
                self.review = None;
                let review = Review::open(ctx)?;
                let value = review.page(&Value::Null)?;
                io.guard()?;
                if ctx.folder()? != review.folder {
                    return Err(EXPIRED);
                }
                self.review = Some(review);
                return reply(value);
            }
            "update.sites.page" | "update.sites.apply" => {}
            _ => return Err(UNAVAILABLE),
        }
        let review = self.review.as_ref().ok_or(EXPIRED)?;
        review.validate(ctx, a)?;
        if op == "update.sites.page" {
            let value = review.page(a)?;
            io.guard()?;
            return reply(value);
        }
        if !flag(a, "confirmed", false)? {
            return Err(CONFIRM);
        }
        if !io.confirm(
            "Appliquer les modifications comparées après sauvegarde du référentiel local ?",
        ) {
            return Err("Choix annulé.");
        }
        io.guard()?;
        review.validate(ctx, a)?;
        // Read the same pinned name again. A CSV can change independently of
        // its manifest. Keep the token on refusal so the review is still readable.
        review.folder.read(Some((&review.hash, review.len)))?;
        let mut result = review.totals();
        let changed = review.changes.iter().any(|c| c["kind"] != "Identique");
        let revision = ctx
            .revision
            .checked_add(u64::from(review.merged != ctx.settings["cities"]))
            .ok_or(EXPIRED)?;
        let mut next = ctx.settings.clone();
        next["cities"] = review.merged.clone();
        next["sitePatchAppliedHash"] = json!(review.hash);
        team::make_local(ctx.root)?;
        let _lease = team::exclusive(&ctx.root.join("terrain-reference.lock"))?;
        io.guard()?;
        review.validate(ctx, a)?;
        result["backupPath"] = if changed {
            json!(backup(ctx.root, &ctx.settings["cities"], || io.guard())?)
        } else {
            json!("")
        };
        io.guard()?;
        review.validate(ctx, a)?;
        io.save(&next)?;
        self.review = None;
        Ok(Outcome {
            reply: result,
            settings: Some(next),
            revision,
        })
    }
}

struct Native<'a> {
    profile: Profile,
    win: &'a Window,
    web: &'a Original,
    id: &'a str,
    epoch: i64,
    pilot: &'a mut pilot::Pilot,
}
fn live(epoch: i64, profile: Profile, web: &Original) -> Local<()> {
    if profile.active() == Role::User
        || !policy::cap().choices().contains(&profile.active())
        || policy::blocked()
        || policy::generation() != epoch
        || policy::profile() != profile
        || web.local_source().is_none()
    {
        return Err(PROFILE);
    }
    Ok(())
}
impl Control for Native<'_> {
    fn guard(&self) -> Local<()> {
        live(self.epoch, self.profile, self.web)?;
        self.pilot.unchanged().map_err(|_| EXPIRED)
    }
    fn choose(&self) -> Local<Option<PathBuf>> {
        self.guard()?;
        if self.profile.active() != Role::Admin {
            return Err(ADMIN);
        }
        let mut selected = None;
        if !self.web.confirming(self.id, || {
            selected = Some(crate::ui::folders::pick(self.win, false, 33));
            true
        }) {
            return Ok(None);
        }
        self.guard()?;
        match selected.ok_or(PROFILE)? {
            Ok(path) => Ok(Some(path)),
            Err("Choix annulé.") => Ok(None),
            Err(error) => Err(error),
        }
    }
    fn confirm(&self, question: &str) -> bool {
        self.web.confirming(self.id, || self.win.confirm(question))
    }
    fn save(&mut self, settings: &Value) -> Local<()> {
        self.guard()?;
        let (epoch, profile, web) = (self.epoch, self.profile, self.web);
        self.pilot
            .guarded(settings, profile.active(), || live(epoch, profile, web))
    }
}

impl Host {
    pub(in crate::ui::original) fn site_patch_action(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        access(role, op)?;
        if self.check
            || self.demo.is_some()
            || self.records_cache.testing()
            || self.archives.busy()
            || self.journal.active()
            || self.relais_live.busy()
            || self.change
        {
            return Err(PROFILE);
        }
        if let Some(file) = &self.records_cache.file {
            return Err(if file.cached { HISTORY } else { PROFILE });
        }
        let epoch = policy::generation();
        live(epoch, self.profile, web)?;
        let site = Site::parse(&archives::site(&self.settings.value)?).ok_or(PROFILE)?;
        let base = work::local(false)?;
        let _source = team::exclusive(&base.join("source-bibliotheque.lock"))?;
        if self.archives.source.is_none() || archives::read(&base)? != self.archives.source {
            return Err(EXPIRED);
        }
        let mut io = Native {
            profile: self.profile,
            win,
            web,
            id,
            epoch,
            pilot: &mut self.pilot,
        };
        let ctx = Context64 {
            root: &base,
            source: site.home(),
            settings: &self.settings.value,
            editor: &self.terrain_book,
            historical: false,
            profile: self.profile,
            epoch,
            revision: self.revision,
        };
        let answer = self.weather_sites.request(&ctx, op, a, &mut io)?;
        if let Some(settings) = answer.settings {
            let changed = answer.revision != self.revision;
            self.settings.value = settings;
            self.revision = answer.revision;
            self.terrain_book.draft = Value::Null;
            self.terrain_book.baseline = Value::Null;
            self.terrain_book.preview = None;
            self.terrain_book.import = None;
            self.feedback = None;
            self.proposed = None;
            self.memory_review = None;
            if changed {
                event(web, "session.changed", self.current()).map_err(|_| FAILED)?;
            }
            event(
                web,
                "settings.changed",
                json!({"settings":self.settings.value,"revision":self.revision}),
            )
            .map_err(|_| FAILED)?;
            // The common dispatch emits terrain.reference.changed exactly once.
        }
        Ok(answer.reply)
    }
}
