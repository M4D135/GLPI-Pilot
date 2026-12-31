//! Original WebView handlers for the 12 guide management & PDF OCR commands
//! (`relais.documents.{import,commit,priority,describe,versions,process,cancel,remove,query}`
//! and `relais.documents.ocr.{select,preview,import}`).
//! Delegates storage and cryptographic integrity to `crate::guides::{Hub, Selection, scan::Scan,original::queue::Job}`.
use super::*;
use crate::{
    guides::{
        Hub, Selection,
        original::{self as guides_api, queue::Job},
        scan::Scan,
    },
    site::Site,
};

pub(super) const OPS: &[&str] = &[
    "relais.documents.import",
    "relais.documents.commit",
    "relais.documents.priority",
    "relais.documents.describe",
    "relais.documents.versions",
    "relais.documents.process",
    "relais.documents.cancel",
    "relais.documents.remove",
    "relais.documents.query",
    "relais.documents.ocr.select",
    "relais.documents.ocr.preview",
    "relais.documents.ocr.import",
];

const ERR_UNAVAILABLE: &str =
    "Fermez la simulation et déverrouillez le poste pour gérer les guides locaux.";
const ERR_EXPIRED_SELECTION: &str = guides_api::EXPIRED;
const ERR_EXPIRED_SCAN: &str = guides_api::EXPIRED_SCAN;
const ERR_REVIEW_FIRST: &str = "Relisez cette page avant de l’importer.";

#[derive(Default)]
pub(super) struct State {
    selection: guides_api::Slot,
    scan: Option<(u64, String, Scan, String)>,
    job: Option<Job>,
    owner: Option<(u64, i64, Role)>,
    progress: Value,
}

impl State {
    pub(super) fn clear(&mut self) {
        self.selection = Default::default();
        self.scan = None;
        self.job = None;
        self.progress = Value::Null;
        self.owner = None;
    }
}

pub(super) fn mask_unverified_numbers(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    let mut chars = text.chars().peekable();
    while let Some(c) = chars.next() {
        if c.is_ascii_digit() {
            while let Some(&next) = chars.peek() {
                if next.is_ascii_digit() || matches!(next, '.' | ',' | ':' | '/' | '-') {
                    chars.next();
                } else {
                    break;
                }
            }
            out.push_str("[nombre incertain]");
        } else {
            out.push(c);
        }
    }
    out
}

const BUSY: &str = "Une préparation de documents est déjà en cours. Attendez sa fin ou arrêtez-la.";
impl State {
    pub(super) fn working(&self) -> bool {
        self.job.is_some()
    }
    pub(super) fn status(&self, v: &mut Value) {
        if v.get("documents").is_some() && v.get("job").is_some() && !self.progress.is_null() {
            v["job"] = self.progress.clone();
        }
    }
}
impl Host {
    fn guide_owner(&self) -> (u64, i64, Role) {
        (self.revision, policy::generation(), self.profile.active())
    }
    pub(super) fn guide_tick(&mut self, web: &Original) -> Result<()> {
        if self.guides_state.owner.is_none() {
            return Ok(());
        }
        if self.guides_state.owner != Some(self.guide_owner())
            || self.change
            || policy::blocked()
            || policy::profile() != self.profile
            || self.demo.is_some()
            || web.local_source().is_none()
        {
            self.guides_state.clear();
            return Ok(());
        }
        let Some(job) = self.guides_state.job.as_mut() else {
            return Ok(());
        };
        let done = !job.busy();
        if done {
            job.stop();
        }
        let v = job.view();
        if !done && v["state"] != "working" {
            return Ok(());
        }
        if v != self.guides_state.progress
            && !work::local(false)
                .and_then(|base| archives::read(&base))
                .is_ok_and(|source| source.is_some() && self.archives.source == source)
        {
            self.guides_state.clear();
            return Ok(());
        }
        if done {
            self.guides_state.job = None;
        }
        if v != self.guides_state.progress {
            self.guides_state.progress = v.clone();
            event(web, "relais.documents.progress", v)?;
        }
        Ok(())
    }
    fn start_guides(
        &mut self,
        hub: Hub,
        ids: &[String],
        selection: Option<Selection>,
    ) -> Local<()> {
        if self.guides_state.working() {
            return Err(BUSY);
        }
        let source = self.archives.source.clone().ok_or(ERR_UNAVAILABLE)?;
        let base = work::local(false)?;
        let role = self.profile.active();
        let current = move || {
            if policy::cap().choices().contains(&role)
                && archives::read(&base).is_ok_and(|value| value.as_ref() == Some(&source))
            {
                role
            } else {
                Role::User
            }
        };
        let job = match selection {
            Some(s) => Job::import(hub, s, current)?,
            None => Job::start(hub, ids, current)?,
        };
        self.guides_state.owner = Some(self.guide_owner());
        self.guides_state.progress = Value::Null;
        self.guides_state.job = Some(job);
        Ok(())
    }
    pub(super) fn guide_request(
        &mut self,
        web: &Original,
        op: &str,
        args: &Value,
    ) -> Local<Option<Value>> {
        let valid = self.guides_state.owner == Some(self.guide_owner())
            && !self.change
            && !policy::blocked()
            && policy::profile() == self.profile
            && self.demo.is_none()
            && !self.check
            && web.local_source().is_some()
            && self.archives.source.is_some()
            && archives::read(&work::local(false)?)? == self.archives.source;
        if !valid {
            self.guides_state.clear();
            return Err(PROFILE);
        }
        let Some(job) = self.guides_state.job.as_mut() else {
            return Ok(None);
        };
        match op {
            "relais.documents.status" => {
                let mut v = job.snapshot.clone();
                v["job"] = job.view();
                Ok(Some(v))
            }
            "relais.documents.priority" => job
                .priority(args["id"].as_str().unwrap_or_default())
                .map(Some),
            "relais.documents.cancel" | "relais.documents.remove" | "relais.documents.enable"
                if op != "relais.documents.enable" || args["enabled"] == false =>
            {
                let cancelled = job.cancel();
                self.guides_state.progress = job.view();
                self.guides_state.job = None;
                event(
                    web,
                    "relais.documents.progress",
                    self.guides_state.progress.clone(),
                )
                .map_err(|_| FAILED)?;
                Ok((op == "relais.documents.cancel").then_some(cancelled))
            }
            _ => Err(BUSY),
        }
    }
    fn open_guides_hub(&self) -> Local<Hub> {
        let role = self.profile.active();
        if role == Role::User || policy::blocked() || self.demo.is_some() {
            return Err(ERR_UNAVAILABLE);
        }
        let site = Site::parse(&archives::site(&self.settings.value)?).ok_or(ERR_UNAVAILABLE)?;
        let base = work::local(false)?;
        Hub::open(&base, site.home(), role).map(Hub::desktop)
    }

    pub(super) fn documents_action(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User {
            return Err(PROFILE);
        }
        if policy::blocked() || self.demo.is_some() {
            return Err(ERR_UNAVAILABLE);
        }
        if self
            .guides_state
            .owner
            .is_some_and(|o| o != self.guide_owner())
        {
            self.guides_state.clear();
        }
        if let Some(value) = guides_api::idle(op, a, self.guides_state.scan.is_some())? {
            return Ok(value);
        }
        if self.check {
            return match op {
                "relais.documents.import" => Ok(json!({ "started": false, "cancelled": true })),
                "relais.documents.ocr.select" => Ok(json!({ "cancelled": true })),
                "relais.documents.commit" => Err(ERR_EXPIRED_SELECTION),
                "relais.documents.ocr.preview" | "relais.documents.ocr.import" => {
                    Err(ERR_EXPIRED_SCAN)
                }
                _ => Err("Guides locaux indisponibles pendant la vérification automatique."),
            };
        }

        let source = self.archives.source.as_ref().ok_or(ERR_UNAVAILABLE)?;
        let base = work::local(false)?;
        if archives::read(&base)?.as_ref() != Some(source) {
            return Err(PROFILE);
        }
        let epoch = policy::generation();
        let mut hub = self.open_guides_hub()?;
        let current_role = || {
            if policy::blocked()
                || policy::profile() != self.profile
                || policy::generation() != epoch
                || !archives::read(&base).is_ok_and(|v| v.as_ref() == Some(source))
            {
                Role::User
            } else {
                self.profile.active()
            }
        };

        match op {
            "relais.documents.import" => {
                let paths = match files::documents(
                    win,
                    "Documents (*.docx;*.md;*.txt;*.xlsx)\0*.docx;*.md;*.markdown;*.txt;*.xlsx\0",
                ) {
                    Ok(p) => p,
                    Err("Choix annulé.") => {
                        return Ok(guides_api::cancelled(false));
                    }
                    Err(e) => return Err(e),
                };
                if current_role() != role {
                    return Err(PROFILE);
                }
                let owner = self.guide_owner();
                let answer =
                    self.guides_state
                        .selection
                        .preview(&hub, owner, &paths, current_role)?;
                self.guides_state.owner = Some(owner);
                Ok(answer)
            }
            "relais.documents.commit" => {
                let owner = self.guide_owner();
                if current_role() != role {
                    return Err(PROFILE);
                }
                let batch = self.guides_state.selection.take(&hub, owner, a)?;
                let started = batch.is_some();
                if let Some(batch) = batch
                    && batch.count() > 0
                {
                    self.start_guides(hub, &[], Some(batch))?;
                }
                Ok(json!({"started":started}))
            }
            "relais.documents.describe"
            | "relais.documents.versions"
            | "relais.documents.query" => hub.original_ext(op, a, current_role),
            "relais.documents.process" => {
                let ids = guides_api::process_ids(a)?;
                self.start_guides(hub, &ids, None)?;
                Ok(json!({"started":true}))
            }
            "relais.documents.remove" => {
                let doc_id = guides_api::document_id(a)?;
                if hub.guide(doc_id).is_err() {
                    return Ok(json!({"removed":false}));
                }
                let label = hub.guide(doc_id)?.name.clone();
                let epoch = policy::generation();
                if !web.confirming(id, || {
                    win.confirm(&format!(
                        "Retirer définitivement le guide « {label} » de la bibliothèque locale ?"
                    ))
                }) {
                    return Err("Choix annulé.");
                }
                if policy::blocked()
                    || policy::profile() != self.profile
                    || policy::generation() != epoch
                {
                    return Err(PROFILE);
                }
                hub.original_ext(op, a, current_role)
            }
            "relais.documents.ocr.select" => {
                let path = match files::dialog(win, None, "", "Document PDF (*.pdf)\0*.pdf\0") {
                    Ok(p) => p,
                    Err("Choix annulé.") => return Ok(guides_api::cancelled(true)),
                    Err(e) => return Err(e),
                };
                if current_role() != role {
                    return Err(PROFILE);
                }
                let name = path
                    .file_name()
                    .and_then(|n| n.to_str())
                    .unwrap_or("document.pdf")
                    .to_owned();
                let (scan, info) = Scan::select(hub.bound(), path)?;
                let sel_id = team::guid()?;
                if current_role() != role {
                    return Err(PROFILE);
                }
                self.guides_state.owner = Some(self.guide_owner());
                self.guides_state.scan = Some((self.revision, sel_id.clone(), scan, String::new()));
                Ok(json!({
                    "cancelled": false,
                    "name": name,
                    "selection": sel_id,
                    "info": info
                }))
            }
            "relais.documents.ocr.preview" => {
                let sel_id = a["selection"].as_str().unwrap_or("").trim();
                let page = a["page"]
                    .as_u64()
                    .and_then(|n| u32::try_from(n).ok())
                    .filter(|p| (1..=1000).contains(p))
                    .ok_or("Page hors du PDF.")?;
                let (rev, saved_id, scan, _) =
                    self.guides_state.scan.take().ok_or(ERR_EXPIRED_SCAN)?;
                if rev != self.revision || saved_id != sel_id {
                    return Err(ERR_EXPIRED_SCAN);
                }
                scan.check(&hub)?;
                let (next_scan, text) = scan.preview(page)?;
                let review = team::guid()?;
                if current_role() != role {
                    return Err(PROFILE);
                }
                self.guides_state.scan = Some((rev, saved_id, next_scan, review.clone()));
                Ok(json!({
                    "page": page,
                    "review": review,
                    "text": text
                }))
            }
            "relais.documents.ocr.import" => {
                let sel_id = a["selection"].as_str().unwrap_or("").trim();
                let review = a["review"].as_str().unwrap_or("").trim();
                if a["confirmed"] != true || review.is_empty() {
                    return Err(ERR_REVIEW_FIRST);
                }
                let (rev, saved_id, scan, saved_review) =
                    self.guides_state.scan.take().ok_or(ERR_EXPIRED_SCAN)?;
                if rev != self.revision
                    || saved_id != sel_id
                    || saved_review.is_empty()
                    || saved_review != review
                    || scan.page() == 0
                {
                    return Err(ERR_REVIEW_FIRST);
                }
                let raw_body = a["text"].as_str().unwrap_or("").trim();
                if raw_body.is_empty() || raw_body.contains('\0') {
                    return Err("Texte de la page manquant ou illisible.");
                }
                let numbers_verified = a["numbersVerified"] == true;
                let body = if numbers_verified {
                    raw_body.to_owned()
                } else {
                    mask_unverified_numbers(raw_body)
                };
                let (next, imported) =
                    scan.import(&mut hub, &body, numbers_verified, current_role)?;
                self.revision += 1;
                self.guides_state.owner = Some(self.guide_owner());
                self.guides_state.scan = Some((self.revision, saved_id, next, String::new()));
                Ok(json!({
                    "imported": true,
                    "summary": imported
                }))
            }
            _ => Err(UNAVAILABLE),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn unverified_ocr_numbers_are_masked_consistently() {
        let input = "Serveur 10.20.30.40 port 8443 et ticket 12345";
        let masked = mask_unverified_numbers(input);
        assert!(!masked.contains("10.20.30.40"));
        assert!(!masked.contains("8443"));
        assert!(!masked.contains("12345"));
        assert_eq!(masked.matches("[nombre incertain]").count(), 3);
    }

    #[test]
    fn concurrent_guide_job_uses_the_reference_diagnostic() {
        let expected: Value =
            serde_json::from_str(include_str!("../../../../parity/guides-queue.json")).unwrap();
        assert_eq!(BUSY, expected["busy"]);
    }
    #[test]
    fn state_clear_drops_pending_selection_and_scan() {
        let mut s = State::default();
        s.clear();
        assert!(s.selection.is_none());
        assert!(s.scan.is_none());
    }
}
