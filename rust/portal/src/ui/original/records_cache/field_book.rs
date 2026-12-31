//! Private equipment plans for the original screens. All editable values
//! are reconciled with an owned snapshot and committed under the site lock.
use super::*;
use crate::workspace::{
    Store,
    preparations::{CATALOGUE, MISSING, PLAN, Register, Sheet, catalogue_id},
};
use std::{
    collections::BTreeSet,
    time::{Duration, Instant},
};
mod departure;
mod editor;
mod overview;
mod printing;
mod records;
mod source;
mod store;
#[cfg(test)]
mod tests;

use records::{readiness, summarize};
use source::Source;
use store::catalogue;
const STALE: &str =
    "Cette préparation ou ce catalogue a changé. Rechargez avant d’enregistrer ; saisie conservée.";
const INVALID: &str = "Données de calendrier absentes ou trop volumineuses.";
const OWNER: &str = "La saisie ne correspond pas à la préparation ouverte.";
fn s<'a>(v: &'a Value, k: &str) -> &'a str {
    v[k].as_str().unwrap_or("")
}
fn list<'a>(v: &'a Value, k: &str) -> &'a [Value] {
    v[k].as_array().map_or(&[], Vec::as_slice)
}
fn text<'a>(a: &'a Value, k: &str, max: usize) -> Local<&'a str> {
    if a[k].is_null() {
        return Ok("");
    }
    a[k].as_str()
        .filter(|x| x.encode_utf16().count() <= max)
        .ok_or(INVALID)
}
fn number(a: &Value, k: &str, d: u64, min: u64, max: u64) -> Local<u64> {
    if a[k].is_null() {
        return Ok(d);
    }
    a[k].as_u64()
        .filter(|n| (min..=max).contains(n))
        .ok_or(INVALID)
}
fn flag(a: &Value, k: &str, d: bool) -> Local<bool> {
    if a[k].is_null() {
        return Ok(d);
    }
    a[k].as_bool().ok_or(INVALID)
}
fn argument<'a>(a: &'a Value, k: &str) -> Local<&'a Value> {
    let value = &a[k];
    if !value.is_object() || team::wire(value, false)?.len() > 2 * 1024 * 1024 {
        return Err(INVALID);
    }
    Ok(value)
}
#[derive(Clone)]
struct Draft {
    document: Value,
    verified: bool,
    revision: u64,
    expected: u64,
    expires: Instant,
}
#[derive(Default, Clone)]
pub(in crate::ui::original) struct Book {
    scope: String,
    prints: printing::Prints,
    drafts: BTreeMap<String, Draft>,
}
struct Request<'a> {
    source: &'a Source,
    role: Role,
    author: &'a str,
    command: &'a str,
    args: &'a Value,
}
impl Book {
    fn execute(&mut self, db: &mut Register, r: &Request<'_>) -> Local<Value> {
        if r.role == Role::User {
            return Err(personal::DENIED);
        }
        let a = r.args;
        self.drafts.retain(|_, v| v.expires >= Instant::now());
        match r.command {
            "catalogue.get" => catalogue(db),
            "catalogue.save" => store::save_catalogue(db, a, r.author),
            "versions" => store::versions(db, a),
            "conflict.resolve" => store::resolve(db, a),
            "open" => self.open(db, r),
            "close" => {
                self.drafts.remove(text(a, "token", 64)?);
                Ok(json!({"closed":true}))
            }
            "save" => self.save(db, r),
            "kits" => self.kits(db, a),
            "options" => r.source.options(db),
            "get" => r.source.overview(db, a),
            _ => Err("Commande de préparation indisponible."),
        }
    }
    fn commit(
        &mut self,
        store: &Store,
        r: &Request<'_>,
        scope: &str,
        guard: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        if r.role == Role::User {
            return Err(personal::DENIED);
        }
        guard()?;
        if self.scope != scope {
            self.drafts.clear();
            self.prints = Default::default();
            self.scope = scope.to_owned()
        }
        let mut next = self.clone();
        let mut db = store.preparations(r.role)?;
        let before = db.number();
        let result = next.execute(&mut db, r)?;
        guard()?;
        if db.number() != before {
            store.save_preparations(r.role, before, &db, guard)?
        }
        *self = next;
        Ok(result)
    }
}
impl Host {
    pub(in crate::ui::original) fn field_request(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let profile = self.profile;
        let role = profile.active();
        if role == Role::User {
            return Err(personal::DENIED);
        }
        if self.demo.is_some()
            || self.change
            || self.archives.busy()
            || self.journal.active()
            || self.relais_live.busy()
            || self.power.sleeping()
            || self.records_cache.testing()
        {
            return Err(PROFILE);
        }
        self.check_live_grid(web)?;
        let guard = || {
            if !policy::blocked() && policy::profile() == profile && policy::generation() == epoch {
                Ok(())
            } else {
                Err(PROFILE)
            }
        };
        let search = if op == "field.get" {
            self.calendar_search_rows(a)?
        } else {
            None
        };
        let settings = &self.settings.value;
        let site = s(settings, "portalUrl");
        let file = self.records_cache.file.as_ref();
        let author = s(&settings["dashboard"], "personalTechnician");
        let scope = crate::hash(serde_json::to_vec(&(site, author, epoch)).map_err(|_| INVALID)?);
        let mut book = self.field_book.clone();
        let out=self.preparation_source(web,a,|store,index|{
            let mut source=Source::read(file,settings,self.revision,store,role,search)?;
            source.attach(index);
            if matches!(op,"field.report"|"field.printed"|"field.export"){
                if book.scope!=scope{book=Book{scope:scope.clone(),..Book::default()}}
                let register=store.preparations(role)?;
                let material=catalogue(&register)?;
                let (plans,routed)=if op=="field.printed"{(Vec::new(),None)}else{source.for_print(&register,a)?};
                let a=routed.as_ref().unwrap_or(a);
                let base=work::local(self.check)?;
                let now=chrono::DateTime::<chrono::Utc>::from(std::time::SystemTime::now()).with_timezone(&demo::diary::live::schedule::zone(&crate::library::local_zone_id())?).fixed_offset();
                let observed=file.map_or(Value::Null,|f|json!(f.loaded_at));
                let zone=crate::library::local_zone_id();
                let desk=printing::Desk{base:&base,site:if site.is_empty(){"original:private-local"}else{site},
                    role,epoch,source:&observed,last_sync:&Value::Null,now,zone:&zone,catalogue:&material,plans:&plans};
                return book.prints.request(&desk,op,a,||{
                    guard()?;
                    if self.check{return Ok(None)}
                    let name=format!("GLPI-Pilot-preparation-{}.html",now.format("%Y%m%d-%H%M%S"));
                    let path=match files::dialog(win,Some("html"),&name,"Fiches HTML\0*.html\0"){
                        Ok(p)=>p,Err("Choix annulé.")=>return Ok(None),Err(e)=>return Err(e)
                    };
                    guard()?;
                    let target=path.to_str().ok_or(team::IO)?;
                    metrics::file_path(target,"html")?;
                    if !web.confirming(id,||win.confirm(&format!("Enregistrer un nouveau fichier HTML en clair contenant les fiches et les détails des tickets ?\n{target}"))){return Ok(None)}
                    Ok(Some(path))
                },guard)
            }
            let r=Request{role,source:&source,author,command:op.strip_prefix("field.").ok_or(INVALID)?,args:a};
            book.commit(store,&r,&scope,guard)
        })?;
        self.field_book = book;
        if matches!(
            op,
            "field.save" | "field.catalogue.save" | "field.conflict.resolve"
        ) {
            let _ = event(
                web,
                "field.changed",
                if op == "field.catalogue.save" {
                    json!({"catalogue":true})
                } else {
                    json!({"id":out["id"]})
                },
            );
            let _ = event(web, "library.changed", json!({"team":true}));
        }
        Ok(out)
    }
}
