//! Bounded projection of the site's native guide catalogue. Never expose
//! source paths or redirect a document request to a different installation.
use super::*;
use serde_json::{Value, json};
fn card(g: &Guide) -> Value {
    json!({"id":g.id,"name":g.name,"format":g.format,"enabled":g.enabled,"bytes":g.size,
 "importedAt":g.imported,"passages":g.count,"authority":g.authority,"owner":g.owner,
 "edition":g.edition,"reviewedAt":g.reviewed,"supersededBy":g.successor,"state":"idle",
 "indexState":"disabled","indexed":0,"indexDetail":"Recherche lexicale sur ce poste.",
 "warnings":if g.legacy{vec!["Document en ancien encodage."]}else{vec![]}})
}
pub(crate) fn inactive(message: &str) -> Value {
    json!({"formats":["md","txt","docx"],"documents":[],"job":{"state":"idle","message":message},
 "meaningAvailable":false,"modelAvailable":false,"available":false,"message":message})
}
impl Hub {
    pub(crate) fn original(
        &mut self,
        op: &str,
        args: &Value,
        role: impl Fn() -> Role,
    ) -> Result<Value> {
        check_scope(role(), self.role)?;
        if op == "relais.documents.status" {
            let mut state = inactive(
                "Les guides du poste sont consultables dans cette fenêtre. Les imports utilisent les outils Rust.",
            );
            state["documents"] = json!(
                self.catalog
                    .items
                    .iter()
                    .rev()
                    .map(card)
                    .collect::<Vec<_>>()
            );
            state["available"] = json!(true);
            return Ok(state);
        }
        let id = args["id"].as_str().ok_or(BAD)?;
        let guide = self.guide(id)?;
        if op == "relais.documents.enable" {
            let enabled = args["enabled"].as_bool().ok_or(BAD)?;
            if guide.enabled != enabled {
                self.change(Change::Enable(id, enabled), role)?
            }
            return Ok(json!({"enabled":enabled}));
        }
        if op != "relais.documents.read" {
            return Err(BAD);
        }
        let parts = self.parts(id)?;
        let offset = if let Some(token) = args.get("passageId") {
            let number = token
                .as_str()
                .and_then(|v| v.strip_prefix(id))
                .and_then(|n| n.strip_prefix(':'))
                .and_then(|n| n.parse::<usize>().ok())
                .ok_or(BAD)?;
            if number == 0 || number > parts.len() {
                return Err(BAD);
            }
            number - 1
        } else {
            args.get("offset").map_or(Ok(0usize), |v| {
                v.as_u64().and_then(|n| usize::try_from(n).ok()).ok_or(BAD)
            })?
        };
        if offset > parts.len() {
            return Err(BAD);
        }
        let passages:Vec<_>=parts.iter().enumerate().skip(offset).take(25).map(|(i,p)|json!({"id":format!("{id}:{}",i+1),"text":p.text,"location":p.source,"ordinal":i+1})).collect();
        check_scope(role(), self.role)?;
        Ok(
            json!({"document":card(guide),"passages":passages,"total":parts.len(),"offset":offset,"more":offset+passages.len()<parts.len()}),
        )
    }
}
