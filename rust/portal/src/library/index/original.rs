//! Adapter for the original ticket index. Each invocation commits at most
//! one lexical page so the foreground window can pause and inspect a run.
use super::*;
use serde_json::{Value, json};
const REPLACE: &str = "Confirmez le nouveau passage avec les filtres choisis. Le point de reprise précédent sera remplacé.";
const SCHEDULE: &str = "La réplique locale accepte un délai entre pages. L’actualisation automatique GLPI nécessite une collecte en direct.";
fn input(f: &Value) -> Result<String> {
    if !f.is_object()
        || !f["priority"].is_null()
        || ["technician", "group", "entity"]
            .iter()
            .any(|k| !f[k].is_null() && f[k] != "")
    {
        return Err(
            "Les filtres d’affectation, de priorité et d’entité nécessitent une collecte en direct.",
        );
    }
    let raw = ["status", "text", "dateFrom", "dateTo", "category"]
        .map(|k| match f.get(k) {
            Some(Value::String(s)) if !s.contains(';') => Ok(s.trim()),
            None => Ok(""),
            _ => Err(FILTER),
        })
        .into_iter()
        .collect::<Result<Vec<_>>>()?
        .join(";");
    Filter::parse(&raw)?;
    Ok(raw)
}
fn state(site: &str, h: &Head, embedded: usize) -> Value {
    let f = &h.filter;
    let complete = h.total == h.seen;
    json!({"runId":h.run,"installation":site,"complete":complete,
        "state":if complete{"completed"}else{"paused"},"nextStart":h.seen,
        "indexed":h.included,"expected":if complete{h.included}else{h.total},
        "pages":h.pages(),"embedded":embedded,
        "message":format!("Réplique locale • {} fiches examinées sur {}. Aucune collecte distante.",h.seen,h.total),
        "filter":{"status":f.status,"text":f.text,"dateFrom":f.date_from,"dateTo":f.date_to,"category":f.category}})
}
impl Library {
    fn original_search(&self, a: &Value, role: impl Fn() -> Role) -> Result<Value> {
        let text = a["text"].as_str().ok_or(FILTER)?.trim();
        if text.encode_utf16().count() > 2000 {
            return Err(FILTER);
        }
        let limit = a["limit"].as_u64().unwrap_or(30).clamp(1, 100);
        let offset = a["offset"].as_u64().unwrap_or(0);
        let exact = connector::read_id(text.trim_start_matches('#')).ok();
        let wanted = Search::new(text);
        let mut items = Vec::new();
        let mut total = 0;
        let h = self.visit_index(&role, |hit| {
            if exact.is_some_and(|id| id != hit.id) {
                return Ok(());
            }
            let d = self.latest(&hit.id.to_string())?;
            if hit.revision != d.central_revision {
                return Err(STALE);
            }
            let seed = &d.seed;
            if exact.is_none() && !wanted.matches([&*seed.title, &*seed.category]) {
                return Ok(());
            }
            if total >= offset && items.len() < limit as usize {
                // The original table only needs the public list columns.
                let mut row = json!(seed);
                row.as_object_mut().ok_or(IO)?.remove("fields");
                items.push(json!({"seed":row}));
            }
            total += 1u64;
            Ok(())
        })?;
        Ok(
            json!({"total":total,"items":items,"state":state(&self.state.site,&h,self.embedding_count(&h)?)}),
        )
    }
    fn embedding_count(&self, h: &Head) -> Result<usize> {
        let k = format!("{}/vectors", h.scope);
        let c = get::<(String, usize)>(&self.db, &k)?;
        match c {
            None => Ok(0),
            Some((run, n)) if run == h.run && n <= h.included => Ok(n),
            _ => Err(IO),
        }
    }
    pub(crate) fn original_index(
        &self,
        op: &str,
        a: &Value,
        role: impl Fn() -> Role,
    ) -> Result<Value> {
        let active = role();
        check(active, &role)?;
        let key = self.index_prefix(active)?;
        let from = &self.state.site;
        let result = match op {
            "library.index.get" | "library.index.pause" => {
                let delay = self.pacing()?;
                let summary = match self.checkpoint(active) {
                    Ok(h) => state(from, &h, self.embedding_count(&h)?),
                    Err(EMPTY) => {
                        json!({"state":"idle","message":"Index des fiches reçues sur ce poste."})
                    }
                    Err(STALE) => {
                        json!({"runId":get::<Head>(&self.db,&key)?.ok_or(IO)?.run,"state":"attention","message":STALE})
                    }
                    Err(e) => return Err(e),
                };
                json!({"available":true,"paused":op=="library.index.pause","state":summary,"activity":{"running":false},"applicationMustRemainOpen":true,
                "schedule":{"automatic":false,"held":true,"intervalMinutes":120,"delayMilliseconds":if delay==0{3000}else{delay}}})
            }
            "library.index.settings" => {
                let s = &a["schedule"];
                if s["automatic"] != false {
                    return Err(SCHEDULE);
                }
                let ms = s["delayMilliseconds"].as_u64().ok_or(RATE)?;
                let minutes = s["intervalMinutes"].as_u64().ok_or(RATE)?;
                if !(5..=10080).contains(&minutes) || !ms.is_multiple_of(1000) {
                    return Err(RATE);
                }
                self.configure_index(&ms.to_string(), &role)?;
                json!({"schedule":{"automatic":false,"delayMilliseconds":ms,"intervalMinutes":120}})
            }
            "library.index.search" => self.original_search(a, &role)?,
            "library.index.open" => {
                json!({"number":self.reference(a["id"].as_str().ok_or(FILTER)?,true,&role)?})
            }
            "library.index.start" | "library.index.resume" | "advance_index" => {
                let keys = self.keys("ticket/")?;
                if keys.len() as u64 != self.state.count {
                    return Err(IO);
                }
                let mut h = if op == "library.index.start" {
                    if get::<Head>(&self.db, &key)?.is_some() && a["replace"] != true {
                        return Err(REPLACE);
                    }
                    self.start_index(&input(&a["filter"])?, active, &role)?
                } else {
                    self.checkpoint(active)?
                };
                if op == "advance_index" && a["runId"] != h.run {
                    return Err(STALE);
                }
                if h.seen == h.total {
                    return Err(
                        "Le tableau de cet index est déjà complet. Lancez une actualisation ou reprenez seulement BGE.",
                    );
                }
                let page = &keys[h.seen..(h.seen + PAGE).min(h.total)];
                self.save_page(&mut h, page, active, &role)?;
                let delay = self.pacing()?;
                json!({"started":true,"state":state(from,&h,self.embedding_count(&h)?),"delay":if delay==0{3000}else{delay}})
            }
            _ => return Err(IO),
        };
        check(active, &role)?;
        Ok(result)
    }
}
