//! Manual, site-scoped definitions. Never import conversations from another
//! runtime, retain prompts automatically or infer consent from opening a view.
use super::*;
mod cited;
use crate::{document::hash, site::Site, vocabulary::Vocabulary, workspace};
pub(super) use cited::{Citations, Proposal, Query};
use std::collections::BTreeSet;
const STALE: &str = "La mémoire ou la source a changé. Relisez la liste.";
const UNSUPPORTED: &str = "Seules les définitions manuelles de ce site sont disponibles.";
pub(super) const OPS: &[&str] = &[
    "relais.kbza.operation",
    "relais.memory.save",
    "relais.memory.dismiss",
    "relais.memory.feedback",
    "relais.memory.correct",
    "relais.memory.forget.preview",
    "relais.memory.clear.preview",
    "relais.memory.forget",
    "relais.memory.export",
];
pub(super) struct Review {
    token: String,
    revision: u64,
    epoch: i64,
    owner: Role,
    at: Instant,
    digest: String,
    terms: Vec<String>,
}
fn revision(list: &Value) -> String {
    hash(list.to_string())
}
impl Review {
    fn new(
        list: &Value,
        choice: Option<&Value>,
        owner: Role,
        revision_number: u64,
    ) -> Local<(Self, Value)> {
        let mut ids = BTreeSet::new();
        if let Some(input) = choice {
            let items = input
                .as_array()
                .filter(|v| !v.is_empty() && v.len() <= 500)
                .ok_or(STALE)?;
            for item in items {
                if !ids.insert(item.as_str().ok_or(STALE)?) {
                    return Err(STALE);
                }
            }
        }
        let mut terms = Vec::new();
        let mut items = Vec::new();
        for row in list["items"].as_array().ok_or(STALE)? {
            if choice.is_none() || ids.remove(row["id"].as_str().ok_or(STALE)?) {
                terms.push(row["term"].as_str().ok_or(STALE)?.to_owned());
                items.push(row);
            }
        }
        if !ids.is_empty() || terms.is_empty() {
            return Err(STALE);
        }
        let token = team::guid()?;
        let view = json!({"all":choice.is_none(),"total":terms.len(),"token":token,"items":items,"unreadable":0});
        Ok((
            Self {
                token,
                owner,
                at: Instant::now(),
                epoch: policy::generation(),
                revision: revision_number,
                digest: revision(list),
                terms,
            },
            view,
        ))
    }
    fn apply(self, args: &Value, owner: Role, rev: u64, words: &mut Vocabulary) -> Local<usize> {
        if self.owner != owner
            || self.revision != rev
            || self.epoch != policy::generation()
            || self.at.elapsed() > Duration::from_secs(300)
            || args["token"] != self.token
            || args["confirmed"] != true
            || self.digest != revision(&words.original_list(owner)?)
        {
            return Err(STALE);
        }
        for term in &self.terms {
            words.edit(term, true)?;
        }
        Ok(self.terms.len())
    }
}
fn local_recall(list: &Value, a: &Value) -> Local<Value> {
    let p = &a["arguments"];
    let limit = p["limit"].as_u64().unwrap_or(50).clamp(1, 50) as usize;
    let action = a["action"].as_str().ok_or(UNSUPPORTED)?;
    match action {
        "import-sessions" => Ok(json!({"sessions":[]})),
        "glpi-learn-run" => Err("L’apprentissage automatique n’est pas activé."),
        "append" | "glpi-capture" | "propose" => {
            Err("Seule une conversation terminée peut être enregistrée comme échange GLPI.")
        }
        "learn-review" | "glpi-recall" => {
            let query = if action == "glpi-recall" {
                p["query"]
                    .as_str()
                    .map(str::trim)
                    .filter(|s| !s.is_empty() && s.len() <= 2048)
                    .ok_or(UNSUPPORTED)?
            } else {
                ""
            };
            let query = query.to_lowercase();
            let rows=list["items"].as_array().ok_or(STALE)?.iter().filter(|r| {
                let t=r["text"].as_str().unwrap_or_default().to_lowercase();
                query.split_whitespace().all(|w|t.contains(w))
            }).take(limit).map(|r|json!({"id":r["id"],"record_type":"learning","text":r["text"],"source":"Vocabulaire manuel du site","content_complete":true})).collect::<Vec<_>>();
            Ok(if action == "glpi-recall" {
                json!({"sources":rows,"withheld":false})
            } else {
                json!({"items":rows})
            })
        }
        _ => Err(UNSUPPORTED),
    }
}
fn change(words: &mut Vocabulary, list: &Value, a: &Value, save: bool) -> Local<String> {
    if a["confirmed"] != true || a.get("token").is_some() {
        return Err(UNSUPPORTED);
    }
    let term = a["term"].as_str().ok_or(UNSUPPORTED)?;
    let meaning = a["meaning"].as_str().ok_or(UNSUPPORTED)?;
    if term.contains(';') || meaning.contains(';') {
        return Err(UNSUPPORTED);
    }
    let line = format!("{term};{meaning}");
    if save {
        if a["kind"] != "vocabulaire" {
            return Err(UNSUPPORTED);
        }
        words.edit(&line, false)
    } else {
        if !list["items"]
            .as_array()
            .ok_or(STALE)?
            .iter()
            .any(|r| r["id"] == a["id"] && r["term"] == term)
        {
            return Err(STALE);
        }
        words.correct(&line)
    }
}
impl Host {
    pub(super) fn memory_action(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if policy::blocked() {
            return Err("La session est verrouillée.");
        }
        if op == "relais.memory.dismiss" {
            return self.dismiss(a);
        }
        if op == "relais.memory.feedback"
            || (op == "relais.memory.forget.preview"
                && a["ids"].as_array().is_some_and(|ids| {
                    ids.iter()
                        .any(|v| v.as_str().is_some_and(|s| s.starts_with("avis-")))
                }))
            || (op == "relais.memory.forget"
                && self.feedback.as_ref().is_some_and(|c| c.preview_token(a)))
        {
            if op == "relais.memory.forget.preview" {
                self.memory_review = None;
            }
            return self.rate_citation(win, web, id, op, a);
        }
        if self.check
            || self.demo.is_some()
            || role == Role::User
            || self.power.sleeping()
            || self.archives.source.is_none()
            || self.archives.busy()
            || a["source"] == "live"
        {
            return Err(PROFILE);
        }
        let site = Site::parse(&archives::site(&self.settings.value)?).ok_or(STALE)?;
        let name = site.home().trim_end_matches('/');
        if a.get("installation")
            .is_some_and(|s| s != "" && s != name && s != &hash(name)[..24])
        {
            return Err(STALE);
        }
        let base = work::local(false)?;
        let epoch = policy::generation();
        let guard = || {
            if policy::blocked()
                || policy::profile() != self.profile
                || policy::generation() != epoch
                || web.local_source().is_none()
                || archives::read(&base)? != self.archives.source
            {
                return Err(STALE);
            }
            Ok(())
        };
        guard()?;
        let store = workspace::Store::open(&base, site.home(), role)?;
        let mut words = store.vocabulary(role)?;
        let list = words.original_list(role)?;
        let mut edited;
        let has_proposal = op == "relais.memory.save" && a.get("token").is_some();
        let a = if has_proposal {
            if !self
                .proposed
                .as_ref()
                .is_some_and(|p| p.matches(a, role, self.revision, name))
            {
                return Err(STALE);
            }
            edited = a.clone();
            edited.as_object_mut().ok_or(STALE)?.remove("token");
            &edited
        } else {
            a
        };
        let (question, response) = match op {
            "relais.kbza.operation" => return local_recall(&list, a),
            "relais.memory.clear.preview" | "relais.memory.forget.preview" => {
                self.memory_review = None;
                let (r, view) = Review::new(
                    &list,
                    (op == "relais.memory.forget.preview").then_some(&a["ids"]),
                    role,
                    self.revision,
                )?;
                self.memory_review = Some(r);
                return Ok(view);
            }
            "relais.memory.forget" => {
                let n = self.memory_review.take().ok_or(STALE)?.apply(
                    a,
                    role,
                    self.revision,
                    &mut words,
                )?;
                (
                    format!(
                        "Oublier définitivement {n} définition(s) et leurs anciennes versions pour {name} ?"
                    ),
                    json!({"forgotten":n}),
                )
            }
            "relais.memory.save" | "relais.memory.correct" => (
                change(&mut words, &list, a, op == "relais.memory.save")?,
                json!({"saved":true}),
            ),
            "relais.memory.export" => {
                let bytes = words.export()?;
                let mut picked = None;
                if !web.confirming(id,||{
                    picked=Some(files::dialog(win,Some("txt"),"Vocabulaire-GLPI.txt","Fichier texte\0*.txt\0"));
                    picked.as_ref().is_some_and(|r|r.as_ref().is_ok_and(|p|win.confirm(&format!("Exporter les définitions de {name} en clair dans un nouveau fichier ?\n{}",p.display()))))
                }){return Ok(json!({"saved":false}))}
                let path = picked.ok_or(STALE)??;
                let file = path
                    .file_name()
                    .and_then(|s| s.to_str())
                    .filter(|s| !s.contains(':') && s.to_lowercase().ends_with(".txt"))
                    .ok_or(STALE)?;
                team::write_checked(&path, &bytes, false, guard)?;
                return Ok(json!({"saved":true,"name":file}));
            }
            _ => return Err(UNSUPPORTED),
        };
        if !web.confirming(id, || win.confirm(&question)) {
            return Err("Choix annulé.");
        }
        guard()?;
        store.keep_vocabulary(role, &words)?;
        if has_proposal {
            self.proposed = None;
        }
        self.memory_review = None;
        Ok(response)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn manual_recall_change_and_single_scope_forget() {
        let mut w = Vocabulary::new("one");
        let role = Role::Tech;
        let add =
            json!({"kind":"vocabulaire","term":"RPV","meaning":"réseau privé","confirmed":true});
        change(&mut w, &Value::Null, &add, true).unwrap();
        let list = w.original_list(role).unwrap();
        let id = &list["items"][0]["id"];
        let (old, preview) = Review::new(&list, Some(&json!([id])), role, 2).unwrap();
        let confirm = json!({"token":preview["token"],"confirmed":true});
        let query = json!({"action":"glpi-recall","arguments":{"query":"RÉSEAU RPV"}});
        assert_eq!(
            local_recall(&list, &query).unwrap()["sources"]
                .as_array()
                .unwrap()
                .len(),
            1
        );
        assert!(local_recall(&list, &json!({"action":"glpi-learn-run"})).is_err());
        let mut edit =
            json!({"id":id,"term":"RPV","meaning":"réseau privé virtuel","confirmed":false});
        assert!(change(&mut w, &list, &edit, false).is_err());
        edit["confirmed"] = json!(true);
        change(&mut w, &list, &edit, false).unwrap();
        assert!(old.apply(&confirm, role, 2, &mut w).is_err());
        let updated = w.original_list(role).unwrap();
        assert_eq!(
            updated["items"][0]["versions"][0]["text"],
            list["items"][0]["text"]
        );
        assert!(Review::new(&updated, Some(&json!([id])), role, 2).is_err());
        for (r, rev, ok) in [(Role::Admin, 2, false), (role, 3, false), (role, 2, true)] {
            let (plan, v) = Review::new(&updated, None, role, 2).unwrap();
            assert_eq!(
                plan.apply(
                    &json!({"confirmed":true,"token":v["token"]}),
                    r,
                    rev,
                    &mut w
                )
                .is_ok(),
                ok
            );
        }
        assert_eq!(w.original_list(role).unwrap()["total"], 0);
        assert!(w.original_list(Role::User).is_err())
    }
}
