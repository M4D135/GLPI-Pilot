//! Authoritative context, one-use drafts and catalogue-aware local kits.
use super::*;
const EXPIRED: &str =
    "Cette préparation doit être rouverte avant enregistrement. Saisie non envoyée.";
const RECHECK: &str = "Le relevé ou le contexte a changé. Rouvrez la préparation avant d’enregistrer ; saisie conservée.";
const REMOVED: &str = "Cette préparation n’existe plus. Actualisez la liste.";
const REOPEN: &str = "La visite n’est plus vérifiable dans le planning. Sa préparation reste conservée sans pouvoir être modifiée.";
impl Book {
    pub(super) fn open(&mut self, db: &Register, r: &Request<'_>) -> Local<Value> {
        let a = r.args;
        let src = r.source;
        let id = text(a, "id", 32)?;
        let (doc, verified, message) = if !id.is_empty() {
            let row = db.items.get(id).filter(|v| v.kind == PLAN).ok_or(REMOVED)?;
            let info = src.observe(row)?;
            (info.doc, info.verified, info.message)
        } else {
            if a["revision"] != src.revision {
                return Err("Le relevé a changé. Actualisez cet écran avant de poursuivre.");
            }
            demo::diary::live::schedule::preparation_window(a)?;
            let ticket = text(a, "ticketKey", 300)?;
            let visit = text(a, "occurrenceKey", 300)?;
            let mut doc = match (ticket.is_empty(), visit.is_empty()) {
                (false, true) => src.document("ticket", ticket)?,
                (true, false) => src.document("intervention", visit)?,
                _ => return Err("Choisissez exactement un ticket ou une visite."),
            };
            if let Some(old) = db.items.get(s(&doc["plan"], "id")) {
                records::validate_document(&old.payload)?;
                source::restore(&mut doc, &old.payload);
            }
            (
                doc,
                true,
                "Le contexte affiché sera conservé à l’enregistrement. Aucune modification du ticket GLPI ni du stock.",
            )
        };
        let row = db.items.get(s(&doc["plan"], "id"));
        let material = catalogue(db)?;
        if self.drafts.len() >= 32 {
            return Err(
                "Trop de préparations sont ouvertes. Fermez un éditeur avant de continuer.",
            );
        }
        let expected = row.map_or(0, |x| x.revision);
        let conflicts = row.map_or(0, |x| x.conflicts);
        let token = team::guid()?;
        let read_only = (!verified && doc["plan"]["owner"]["kind"] == "intervention")
            || conflicts > 0
            || material["readOnly"] == true
            || doc["plan"]["state"] != "planned";
        let result = json!({"token":token,"document":doc,"expectedRevision":expected,"sourceRevision":src.revision,
            "catalogue":material["catalogue"],"catalogueRevision":material["revision"],"pending":row.is_some_and(|x|x.pending),
            "conflicts":conflicts,"readOnly":read_only,"snapshotOnly":!verified,"message":message});
        self.drafts.insert(
            token,
            Draft {
                document: doc,
                verified,
                revision: src.revision,
                expected,
                expires: Instant::now() + Duration::from_secs(1800),
            },
        );
        Ok(result)
    }
    pub(super) fn save(&mut self, db: &mut Register, r: &Request<'_>) -> Local<Value> {
        let token = text(r.args, "token", 64)?;
        let draft = self.drafts.get(token).ok_or(EXPIRED)?;
        if draft.revision != r.source.revision {
            return Err(RECHECK);
        }
        let owned = &draft.document["plan"];
        let owner = &owned["owner"];
        if !draft.verified && owner["kind"] == "intervention" {
            return Err(REOPEN);
        }
        if owned["state"] != "planned" {
            return Err(
                "Rouvrez d’abord l’intervention dans le planning avant de modifier son matériel.",
            );
        }
        if draft.verified {
            let now = r.source.document(s(owner, "kind"), s(owner, "key"))?;
            if now["plan"]["id"] != owned["id"]
                || now["sourceStamp"] != draft.document["sourceStamp"]
            {
                return Err(
                    "L’intervention ou ses participants ont changé. Rouvrez la visite avant d’enregistrer ; saisie conservée.",
                );
            }
        }
        let edit = argument(r.args, "plan")?;
        let edit = records::canonical_plan(edit)?;
        if edit["id"] != owned["id"] || edit["owner"] != *owner {
            return Err(OWNER);
        }
        let mut next = draft.document.clone();
        for k in ["lines", "noMaterialsRequired", "preparationNote"] {
            next["plan"][k] = edit[k].clone()
        }
        records::validate_document(&next)?;
        if team::wire(&next, false)?.len() > 2 * 1024 * 1024 {
            return Err(records::ERR_PAYLOAD);
        }
        let old = db.items.get(s(owned, "id"));
        if old.map_or(0, |x| x.revision) != draft.expected {
            return Err(STALE);
        }
        records::validate_material_change(
            old.map(|x| &x.payload["plan"]),
            &next["plan"],
            &catalogue(db)?["catalogue"],
        )?;
        let saved = db.put(draft.expected, PLAN, next, r.author)?;
        self.drafts.remove(token);
        Ok(json!({"saved":true,"id":saved.id,"revision":saved.revision,"pending":saved.pending}))
    }
    pub(super) fn kits(&self, db: &Register, a: &Value) -> Local<Value> {
        let draft = self
            .drafts
            .get(text(a, "token", 64)?)
            .ok_or("Rouvrez la préparation pour obtenir des suggestions.")?;
        let reply = catalogue(db)?;
        let v = &reply["catalogue"];
        let categories = list(v, "categories")
            .iter()
            .filter(|c| c["archived"] != true)
            .map(|c| (s(c, "id"), s(c, "name")))
            .collect::<BTreeMap<_, _>>();
        let refs = list(v, "references")
            .iter()
            .filter(|x| x["archived"] != true && categories.contains_key(s(x, "categoryId")))
            .map(|x| (s(x, "id"), x))
            .collect::<BTreeMap<_, _>>();
        let mut samples = db
            .items
            .values()
            .filter(|x| {
                x.kind == PLAN
                    && x.conflicts == 0
                    && draft.document["plan"]["id"] != x.id
                    && !list(&x.payload["plan"], "lines").is_empty()
            })
            .collect::<Vec<_>>();
        samples.sort_by(|x, y| y.updated_at.cmp(&x.updated_at));
        let mut groups = Vec::<(Vec<(String, String)>, usize, &Value)>::new();
        for item in samples.into_iter().take(100) {
            let plan = &item.payload["plan"];
            let lines = list(plan, "lines");
            if !lines.iter().all(|l| {
                refs.get(s(l, "referenceId"))
                    .is_some_and(|r| r["unit"] == l["unit"])
            }) {
                continue;
            }
            let mut key = lines
                .iter()
                .map(|l| (s(l, "referenceId").to_string(), l["quantity"].to_string()))
                .collect::<Vec<_>>();
            key.sort_by(|a, b| a.0.cmp(&b.0));
            if let Some(g) = groups.iter_mut().find(|g| g.0 == key) {
                g.1 += 1
            } else {
                groups.push((key, 1, plan))
            }
        }
        groups.sort_by_key(|x| std::cmp::Reverse(x.1));
        let mut suggestions = Vec::new();
        for (_, n, plan) in groups.into_iter().take(6) {
            let mut lines = Vec::new();
            for l in list(plan, "lines") {
                let reference = refs.get(s(l, "referenceId")).ok_or(INVALID)?;
                lines.push(json!({"id":team::guid()?,"referenceId":reference["id"],"code":reference["code"],"label":reference["label"],
                    "category":categories.get(s(reference,"categoryId")).ok_or(INVALID)?,"unit":reference["unit"],"quantity":l["quantity"],
                    "reusable":l["reusable"],"preparedQuantity":0,"preparedBy":"","note":reference["note"]}));
            }
            suggestions.push(json!({"id":plan["id"],"label":plan["title"],"lines":lines,
                "reason":format!("Matériel déjà prévu ensemble dans {n} préparation(s) récente(s). Vérifiez quantités et compatibilité avant l’ajout.")}));
        }
        Ok(
            json!({"suggestions":suggestions,"catalogueRevision":reply["revision"],"message":"Suggestions locales issues des préparations, sans IA distante, sans ajout automatique ni garantie de compatibilité."}),
        )
    }
}
