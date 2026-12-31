//! Every completed batch is a single encrypted redb transaction with its
//! receipt. No model output is eligible as an original source or a search hit.
use super::*;

const BGE: &str = "bge-m3/1";
const BATCH: usize = 8;
const INVALID: &str = "BGE n’a pas rendu des vecteurs exploitables. Les passages déjà indexés et la recherche par les mots restent disponibles.";
const TITLE: &str = "analysis";
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Chunk {
    first: usize,
    count: usize,
    model: String,
    digest: String,
    passages: String,
}
impl Chunk {
    fn key(&self) -> String {
        format!("bge/{}", self.first)
    }
    fn size(&self) -> usize {
        self.count * DIMENSION
    }
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(in crate::guides) struct Record {
    source: String,
    pub(super) model: String,
    pub(super) analyzed: usize,
    pub(super) analysis_state: String,
    pub(super) analysis_detail: String,
    pub(super) index_state: String,
    pub(super) index_detail: String,
    pub(super) preview: String,
    full: Option<(String, usize)>,
    batches: Vec<Chunk>,
}
fn source_hash(parts: &[Part]) -> String {
    let mut sha = Sha256::new();
    for p in parts {
        sha.update(p.hash.as_bytes());
    }
    format!("{:x}", sha.finalize())
}
impl Record {
    pub(super) fn initial(g: &Guide) -> Self {
        Self {
            source: g.hash.clone(),
            model: String::new(),
            analysis_state: "unavailable".into(),
            analysis_detail: BLOCKED.into(),
            index_state: "unavailable".into(),
            index_detail: NO_BGE.into(),
            analyzed: 0,
            preview: String::new(),
            full: None,
            batches: vec![],
        }
    }
    pub(super) fn ready(&self, g: &Guide) -> bool {
        self.analysis_state == "ready"
            && self.analyzed == g.count
            && self.index_state == "ready"
            && self.indexed() == g.count
    }
    pub(super) fn indexed(&self) -> usize {
        self.batches.iter().map(|b| b.count).sum()
    }
    pub(in crate::guides) fn remove(&self, id: &str, remove: &mut Vec<String>) {
        if let Some((_, size)) = &self.full {
            remove.extend(keys(id, TITLE, *size));
        }
        for b in &self.batches {
            remove.extend(keys(id, &b.key(), b.size()));
        }
    }
    pub(super) fn verify(
        &self,
        hub: &Hub,
        g: &Guide,
        parts: &[Part],
        role: &impl Fn() -> Role,
    ) -> Result<()> {
        if self.source != g.hash
            || self.analyzed > parts.len()
            || self.analyzed > 0 && self.model.is_empty()
        {
            return Err(IO);
        }
        let mut start = 0;
        for b in &self.batches {
            check_scope(role(), hub.role)?;
            if b.model != BGE
                || b.first != start
                || !(1..=BATCH).contains(&b.count)
                || start + b.count > parts.len()
                || b.passages != source_hash(&parts[start..start + b.count])
            {
                return Err(IO);
            }
            let bytes = hub.blob(&g.id, &b.key(), b.size(), &b.digest)?;
            if bytes
                .chunks_exact(DIMENSION)
                .any(|v| v.iter().all(|b| *b == 0))
            {
                return Err(IO);
            }
            start += b.count;
        }
        Ok(())
    }
    fn persist(
        &self,
        hub: &mut Hub,
        g: &Guide,
        add: &[Blob<'_>],
        remove: &[String],
        role: &impl Fn() -> Role,
    ) -> Result<()> {
        if hub.guide(&g.id)?.hash != self.source || !hub.guide(&g.id)?.enabled {
            return Err(STALE);
        }
        let mut catalog = hub.catalog.clone();
        catalog.item(&g.id)?.preparation = Some(self.clone());
        hub.save(catalog, add, remove, role)
    }
    pub(super) fn state(&self, hub: &mut Hub, g: &Guide, role: &impl Fn() -> Role) -> Result<()> {
        self.persist(hub, g, &[], &[], role)
    }
    pub(super) fn store_notes(
        &mut self,
        hub: &mut Hub,
        g: &Guide,
        body: &str,
        role: &impl Fn() -> Role,
    ) -> Result<()> {
        let mut remove = vec![];
        if let Some((_, size)) = self.full.take() {
            remove.extend(keys(&g.id, TITLE, size));
        }
        self.preview = notes::clip(body, 1000).into();
        if body.is_empty() {
            self.persist(hub, g, &[], &remove, role)
        } else {
            self.full = Some((hash(body.as_bytes()), body.len()));
            self.persist(
                hub,
                g,
                &[Blob {
                    id: &g.id,
                    kind: TITLE,
                    data: body.as_bytes(),
                }],
                &remove,
                role,
            )
        }
    }
    pub(super) fn embed(
        &mut self,
        hub: &mut Hub,
        g: &Guide,
        parts: &[Part],
        engine: &dyn Engine,
        role: &impl Fn() -> Role,
        progress: &mut Progress<'_>,
    ) -> Result<()> {
        let mut start = self.indexed();
        while start < parts.len() {
            let end = (start + BATCH).min(parts.len());
            let batch = &parts[start..end];
            let texts = batch.iter().map(|v| v.text.clone()).collect::<Vec<_>>();
            check_scope(role(), hub.role)?;
            progress(
                "embedding",
                start,
                parts.len(),
                format!("BGE prépare « {} ».", g.name),
            );
            let out = engine.embed(&texts, &|| role() != hub.role);
            check_scope(role(), hub.role)?;
            let Ok(rows) = out else {
                self.index_state = "failed".into();
                self.index_detail =
                    "Calcul BGE indisponible. Les passages déjà indexés restent conservés.".into();
                return self.state(hub, g, role);
            };
            if rows.len() != texts.len()
                || rows
                    .iter()
                    .any(|v| v.len() != DIMENSION || v.iter().all(|b| *b == 0))
            {
                self.index_state = "failed".into();
                self.index_detail = INVALID.into();
                return self.state(hub, g, role);
            }
            let bytes = rows.concat();
            let receipt = Chunk {
                model: BGE.into(),
                first: start,
                count: batch.len(),
                passages: source_hash(batch),
                digest: hash(&bytes),
            };
            let kind = receipt.key();
            self.batches.push(receipt);
            self.index_state = "partial".into();
            self.index_detail = "BGE indexe les passages d’origine par lots.".into();
            self.persist(
                hub,
                g,
                &[Blob {
                    id: &g.id,
                    kind: &kind,
                    data: &bytes,
                }],
                &[],
                role,
            )?;
            start = end;
        }
        self.index_state = "ready".into();
        self.index_detail = "Tous les passages sont indexés avec BGE.".into();
        self.state(hub, g, role)
    }
}

impl Hub {
    pub(in crate::guides) fn summary(&self, g: &Guide) -> Result<String> {
        let Some(record) = &g.preparation else {
            return Ok(String::new());
        };
        if record.source != g.hash {
            return Err(IO);
        }
        let Some((digest, size)) = &record.full else {
            return Ok(String::new());
        };
        if *size > 240000 {
            return Err(IO);
        }
        let bytes = self.blob(&g.id, TITLE, *size, digest)?;
        let summary = String::from_utf8(bytes).map_err(|_| IO)?;
        if notes::clip(&summary, 1000) != record.preview {
            return Err(IO);
        }
        Ok(summary)
    }
}
