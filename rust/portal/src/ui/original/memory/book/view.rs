use super::*;
use chrono::Datelike;
use std::fmt::Write as _;

pub(super) fn day(stamp: &str) -> Local<String> {
    let utc = DateTime::parse_from_rfc3339(stamp).map_err(|_| DAMAGED)?;
    let d = crate::schedule::local_time(utc.timestamp()).ok_or(DAMAGED)?;
    let months = [
        "janvier",
        "février",
        "mars",
        "avril",
        "mai",
        "juin",
        "juillet",
        "août",
        "septembre",
        "octobre",
        "novembre",
        "décembre",
    ];
    Ok(format!(
        "{} {} {}",
        d.day(),
        months[d.month0() as usize],
        d.year()
    ))
}
impl Item {
    pub(super) fn label(&self) -> &'static str {
        match self.kind.as_str() {
            "vocabulaire" => "Vocabulaire",
            "solution" if self.works => "Solution qui a marché",
            "solution" => "Solution qui n’a pas marché",
            "correction" => "Correction",
            _ => "Consigne",
        }
    }
    fn source(&self) -> String {
        if !self.ticket.is_empty() && self.target == self.ticket {
            if self.owner.is_empty() {
                format!("Ticket #{}", self.number())
            } else {
                "Solution publiée".into()
            }
        } else if let Some(s) = sheet(&self.target) {
            format!("Fiche intégrée « {} »", s.title)
        } else if !self.target.is_empty() {
            "Fiche intégrée".into()
        } else if !self.ticket.is_empty() && self.owner.is_empty() {
            format!("Retenu sous le ticket #{}", self.number())
        } else {
            String::new()
        }
    }
    fn number(&self) -> &str {
        self.ticket.rsplit(':').next().unwrap_or("")
    }
    pub(super) fn view(&self, versions: &[&Item]) -> Value {
        let public = !self.owner.is_empty();
        let hide = |s: &str| if public { String::new() } else { s.into() };
        let versions = versions
            .iter()
            .map(|x| json!({"id":x.id,"text":x.text,"date":x.date}))
            .collect::<Vec<_>>();
        json!({"id":self.id,"kind":self.kind,"label":self.label(),"text":self.text,"context":self.context,"term":self.term,"meaning":self.meaning,
     "works":self.works,"date":self.date,"uses":0,"usedAt":null,"source":self.source(),"author":hide(&self.author),
     "site":hide(&self.site),"published":public,"ticket":hide(self.number()),"versions":versions})
    }
    fn preview(&self, pending: bool) -> Value {
        let date = if pending {
            now().to_rfc3339()
        } else {
            self.date.clone()
        };
        json!({"id":self.id,"label":self.label(),"text":self.text,"date":date,"current":pending||self.active,"pending":pending})
    }
}
fn legacy_rows<'a>(scope: &Scope<'_>, legacy: Option<&'a Value>) -> &'a [Value] {
    legacy
        .filter(|_| scope.role != Role::User)
        .and_then(|v| v["items"].as_array())
        .map_or(&[], Vec::as_slice)
}
impl Book {
    pub(super) fn list(
        &self,
        queue: &Pending,
        scope: &Scope<'_>,
        legacy: Option<&Value>,
    ) -> Local<Value> {
        let mut items = self
            .current(scope)
            .map(|x| x.view(&self.versions(x)))
            .collect::<Vec<_>>();
        for old in legacy_rows(scope, legacy) {
            let mut item = old.clone();
            item["label"] = json!("Vocabulaire");
            item["site"] = json!(scope.site);
            items.push(item);
        }
        let stamp = scope.stamp();
        let pending = queue
            .offers
            .iter()
            .filter(|x| x.scope == stamp)
            .map(Offer::view)
            .collect::<Local<Vec<_>>>()?;
        Ok(
            json!({"available":true,"reason":"","damaged":false,"locked":"","items":items,"pending":pending,"total":items.len(),"unreadable":0,"limit":LIMIT}),
        )
    }
    pub(super) fn preview(
        &self,
        queue: &mut Pending,
        scope: &Scope<'_>,
        a: &Value,
        all: bool,
    ) -> Local<Value> {
        let mut ids = BTreeSet::new();
        if all {
            ids.extend(
                self.items
                    .iter()
                    .filter(|x| scope.owns(x))
                    .map(|x| x.id.clone()),
            );
        } else {
            for id in a["ids"]
                .as_array()
                .into_iter()
                .flatten()
                .take(LIMIT)
                .filter_map(Value::as_str)
            {
                let found = self
                    .items
                    .iter()
                    .find(|x| x.id == id && scope.owns(x))
                    .ok_or(GONE)?;
                if ids.insert(found.id.clone()) && found.active {
                    ids.extend(self.versions(found).iter().map(|x| x.id.clone()));
                }
            }
            if ids.is_empty() {
                return Err(if self.revision == 0 {
                    GONE
                } else {
                    "Choisissez ce qu’il faut oublier."
                });
            }
        }
        let selected = self.items.iter().rev().filter(|x| ids.contains(&x.id));
        let identities = selected.clone().map(Item::identity).collect::<HashSet<_>>();
        let mut items = selected
            .take(30)
            .map(|x| x.preview(false))
            .collect::<Vec<_>>();
        let stamp = scope.stamp();
        let mut pending = BTreeSet::new();
        for offer in queue.offers.iter().filter(|p| p.scope == stamp) {
            let x = offer.item()?;
            if all || identities.contains(&x.identity()) {
                pending.insert(offer.token.clone());
                if items.len() < 30 {
                    items.push(x.preview(true));
                }
            }
        }
        let reset = all
            && scope.role != Role::User
            && ids.len() == self.items.len()
            && (!ids.is_empty() || !self.forgotten.is_empty());
        let total = ids.len() + pending.len();
        let token = if total > 0 || reset {
            team::guid()?
        } else {
            String::new()
        };
        if !token.is_empty() {
            if queue.plans.len() >= 20 {
                queue.plans.clear();
            }
            queue.plans.insert(
                token.clone(),
                Plan {
                    scope: stamp,
                    revision: self.stamp(),
                    at: Instant::now(),
                    ids,
                    pending,
                    reset,
                },
            );
        }
        Ok(
            json!({"token":token,"total":total,"unreadable":0,"all":all,"expiresAt":expires(PREVIEW_SECONDS),"items":items}),
        )
    }
    pub(super) fn forget(
        &mut self,
        plan: &Plan,
        scope: &Scope<'_>,
        session: &Pending,
        hooks: &Hooks<'_>,
    ) -> Local<usize> {
        if self.stamp() != plan.revision
            || plan
                .ids
                .iter()
                .any(|id| !self.items.iter().any(|i| &i.id == id && scope.owns(i)))
            || plan.pending.iter().any(|id| {
                !session
                    .offers
                    .iter()
                    .any(|p| p.token == *id && p.scope == plan.scope)
            })
        {
            return Err(CHANGED);
        }
        let count = plan.ids.len() + plan.pending.len();
        if !(hooks.confirm)(&format!(
            "Oublier définitivement {count} élément(s) de la mémoire privée de ce poste ?"
        )) {
            return Err("Choix annulé.");
        }
        if plan.at.elapsed() > Duration::from_secs(PREVIEW_SECONDS) {
            return Err(PREVIEW_EXPIRED);
        }
        (hooks.guard)()?;
        if plan.reset {
            if scope.role == Role::User || self.items.len() != plan.ids.len() {
                return Err(CHANGED);
            }
            self.forgotten.clear();
        } else {
            for x in self.items.iter().filter(|x| plan.ids.contains(&x.id)) {
                self.forgotten
                    .insert(hash(format!("{}\n{}", self.generation, x.identity())));
            }
        }
        self.items.retain(|x| !plan.ids.contains(&x.id));
        Ok(count)
    }
    pub(super) fn export(&self, scope: &Scope<'_>, legacy: Option<&Value>) -> Local<Vec<u8>> {
        if scope.role == Role::User {
            return Err(DENIED);
        }
        let mut rows = self.current(scope).collect::<Vec<_>>();
        let words = legacy_rows(scope, legacy);
        if rows.is_empty() && words.is_empty() {
            return Err("Aucun souvenir à exporter.");
        }
        rows.sort_by(|x, y| x.label().cmp(y.label()).then_with(|| x.date.cmp(&y.date)));
        let today = day(&now().to_rfc3339())?;
        let mut body = format!(
            "\u{feff}Mémoire de l’assistant GLPI-AIPilot, exportée le {today}.\r\nCe fichier n’est pas chiffré.\r\n"
        );
        for x in rows {
            let author = if x.author.is_empty() {
                String::new()
            } else {
                format!(" par {}", x.author)
            };
            let source = x.source();
            let from = if source.is_empty() {
                String::new()
            } else {
                format!(" · {source}")
            };
            write!(
                body,
                "\r\n[{}] {}\r\n  Retenu le {}{} · {}{} · servi 0 fois\r\n",
                x.label(),
                x.text,
                day(&x.date)?,
                author,
                x.site,
                from
            )
            .map_err(|_| DAMAGED)?;
            for v in self.versions(x) {
                write!(body, "  Remplace, le {} : {}\r\n", day(&v.date)?, v.text)
                    .map_err(|_| DAMAGED)?;
            }
        }
        for x in words.iter().rev() {
            write!(
                body,
                "\r\n[Vocabulaire] {}\r\n",
                x["text"].as_str().ok_or(DAMAGED)?
            )
            .map_err(|_| DAMAGED)?;
            for v in x["versions"].as_array().into_iter().flatten() {
                write!(
                    body,
                    "  Remplace, le {} : {}\r\n",
                    day(v["date"].as_str().ok_or(DAMAGED)?)?,
                    v["text"].as_str().ok_or(DAMAGED)?
                )
                .map_err(|_| DAMAGED)?;
            }
        }
        Ok(body.into_bytes())
    }
}
