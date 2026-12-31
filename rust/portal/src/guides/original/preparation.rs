//! Trusted adapters only. The WebView cannot select an engine, supply
//! prompt instructions, provide weights, or submit pre-computed evidence.
use super::*;
use glpi_pilot::sheets::DIMENSION;
use std::sync::Arc;
mod ledger;
pub(in crate::guides) mod notes;
pub(in crate::guides) use ledger::Record;

const BLOCKED: &str =
    "La préparation nécessite OpenCode, KBZA, BGE et le reclasseur. Le texte reste consultable.";
const NO_BGE: &str = "Installez BGE et son moteur pour la recherche par le sens. La recherche par les mots reste disponible.";
type Progress<'a> = dyn FnMut(&'static str, usize, usize, String) + 'a;

pub(in crate::guides) trait Engine: Send + Sync {
    fn model(&self) -> Option<&str> {
        None
    }
    fn available(&self) -> bool;
    fn embed(&self, texts: &[String], stop: &dyn Fn() -> bool) -> Result<Vec<Vec<u8>>>;
    // No direct Qwen fallback for a real document. A release must have a
    // verified private OpenCode session with KBZA erasure and policy checks.
    fn write(&self, _: &str, _: bool, _: &dyn Fn() -> bool) -> Result<String> {
        Err(BLOCKED)
    }
}

struct Native(bool);
impl Engine for Native {
    fn available(&self) -> bool {
        self.0
    }
    fn embed(&self, texts: &[String], stop: &dyn Fn() -> bool) -> Result<Vec<Vec<u8>>> {
        if !self.available() || stop() {
            return Err(STALE);
        }
        crate::ui::bge::vectors(texts, stop)
    }
}
impl Hub {
    pub(crate) fn desktop(mut self) -> Self {
        self.engine = Some(Arc::new(Native(crate::ui::bge::available())));
        self
    }
    pub(super) fn model_status(&self) -> (bool, bool) {
        self.engine
            .as_ref()
            .map_or((false, false), |m| (m.model().is_some(), m.available()))
    }
    pub(in crate::guides) fn prepare_models(
        &mut self,
        id: &str,
        role: impl Fn() -> Role,
        mut progress: impl FnMut(&'static str, usize, usize, String),
    ) -> Result<()> {
        let Some(engine) = self.engine.clone() else {
            return Ok(());
        };
        check_scope(role(), self.role)?;
        let g = self.guide(id)?.clone();
        if !g.enabled {
            return Err(STALE);
        }
        let parts = self.parts(id)?;
        let mut saved = g.preparation.clone().unwrap_or_else(|| Record::initial(&g));
        saved.verify(self, &g, &parts, &role)?;
        if let Some(model) = engine.model() {
            let mut start = if saved.model == model {
                saved.analyzed
            } else {
                0
            };
            let mut summary = if start > 0 {
                self.summary(&g)?
            } else {
                String::new()
            };
            while start < parts.len() {
                check_scope(role(), self.role)?;
                let batch = notes::next(&parts[start..]);
                progress(
                    "analysis",
                    start,
                    parts.len(),
                    format!("Analyse locale de « {} ».", g.name),
                );
                let result =
                    notes::analyze(engine.as_ref(), &g, start, batch, &|| role() != self.role);
                check_scope(role(), self.role)?;
                let answer = match result {
                    Ok(notes) => notes,
                    Err(error) => {
                        saved.analysis_state = "failed".into();
                        saved.analysis_detail = error.into();
                        saved.state(self, &g, &role)?;
                        break;
                    }
                };
                start += batch.len();
                let (new_body, bounded) = notes::append(&summary, &answer);
                summary = new_body;
                saved.model = model.into();
                saved.analyzed = start;
                saved.analysis_state = if start == parts.len() {
                    "ready"
                } else {
                    "partial"
                }
                .into();
                saved.analysis_detail=if bounded{
                    "Tous les passages traités sont conservés ; la synthèse affichée est limitée en taille."
                }else if start==parts.len(){
                    "Analyse locale terminée ; les extraits cités ont été vérifiés dans les passages originaux."
                }else{"Analyse partielle conservée ; préparation en cours."}.into();
                saved.store_notes(self, &g, &summary, &role)?;
            }
        } else {
            saved.analysis_state = "unavailable".into();
            saved.analysis_detail = BLOCKED.into();
        }
        if engine.available() {
            saved.embed(self, &g, &parts, engine.as_ref(), &role, &mut progress)
        } else {
            saved.index_state = "unavailable".into();
            saved.index_detail = NO_BGE.into();
            saved.state(self, &g, &role)
        }
    }
}
impl Record {
    pub(super) fn view(&self, g: &Guide, v: &mut Value) {
        v["analysisState"] = json!(self.analysis_state);
        v["analysisDetail"] = json!(self.analysis_detail);
        v["indexState"] = json!(self.index_state);
        v["indexDetail"] = json!(self.index_detail);
        v["modelId"] = json!(self.model);
        v["analyzed"] = json!(self.analyzed);
        v["indexed"] = json!(self.indexed());
        v["summary"] = json!(self.preview);
        v["state"] = json!(if self.ready(g) { "ready" } else { "partial" });
    }
}
