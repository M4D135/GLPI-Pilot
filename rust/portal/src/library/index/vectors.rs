//! Optional BGE overlay. Only the current public, confirmed revision can
//! contribute a title. Pages already written remain usable after cancellation.
use super::*;
use glpi_pilot::sheets::{DIMENSION, cosine};
const LIMIT: usize = 8;
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Embedding {
    revision: i64,
    text: String,
    vector: Vec<u8>,
}
pub(super) fn text(d: &Doc) -> String {
    let flat = format!("{}. {}", d.seed.title, d.seed.category)
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ");
    let mut length = 0;
    flat.chars()
        .take_while(|c| {
            length += c.len_utf16();
            length <= 900
        })
        .collect()
}
fn key(h: &Head, id: u64) -> String {
    format!("bge-m3/1/{}/{id}", h.scope)
}
fn stored(lib: &Library, h: &Head, hit: &Hit, source: &str) -> Result<Option<Vec<u8>>> {
    let Some(e) = get::<Embedding>(&lib.db, &key(h, hit.id))? else {
        return Ok(None);
    };
    if e.revision != hit.revision || e.text != hash(source) {
        return Ok(None);
    }
    if e.vector.len() != DIMENSION {
        return Err(IO);
    }
    Ok(Some(e.vector))
}
impl Library {
    fn with_titles(
        &self,
        h: &Head,
        active: Role,
        role: &impl Fn() -> Role,
        mut visit: impl FnMut(Hit, String, String) -> Result<()>,
    ) -> Result<()> {
        if h.included == 0 {
            return Err("L’index ne contient pas encore de titre à préparer avec BGE.");
        }
        check(active, role)?;
        let current = self.visit_index(role, |hit| {
            if hit.limited || hit.hidden != 0 {
                return Ok(());
            }
            let d = self.latest(&hit.id.to_string())?;
            if d.central_revision != hit.revision {
                return Err(STALE);
            }
            if d.pending || d.conflict_count() != 0 || d.seed.title.trim().is_empty() {
                return Ok(());
            }
            let source = text(&d);
            visit(hit, source, d.seed.title)
        })?;
        if current.run != h.run {
            return Err(STALE);
        }
        check(active, role)
    }
    pub(super) fn embed_titles(
        &self,
        role: impl Fn() -> Role,
        mut embed: impl FnMut(&[String]) -> Result<Vec<Vec<u8>>>,
    ) -> Result<String> {
        let active = role();
        let h = self.checkpoint(active)?;
        let mut batch = Vec::<(Hit, String)>::new();
        let retained = std::cell::Cell::new(0usize);
        let mut written = 0;
        let mut save = |batch: &mut Vec<(Hit, String)>| -> Result<()> {
            if batch.is_empty() {
                return Ok(());
            }
            check(active, &role)?;
            let texts = batch.iter().map(|(_, s)| s.clone()).collect::<Vec<_>>();
            let outputs = embed(&texts)?;
            check(active, &role)?;
            if outputs.len() != batch.len()
                || outputs
                    .iter()
                    .any(|v| v.len() != DIMENSION || v.iter().all(|n| *n == 0))
            {
                return Err(IO);
            }
            let mut rows = vec![];
            for ((hit, source), vector) in batch.drain(..).zip(outputs) {
                let k = key(&h, hit.id);
                let bytes = encoded(
                    &k,
                    &Embedding {
                        revision: hit.revision,
                        text: hash(source),
                        vector,
                    },
                )?;
                rows.push((k, bytes));
            }
            // The persisted progress must never lag an acknowledged vector batch.
            let count = rows.len();
            let key = format!("{}/vectors", h.scope);
            let receipt = encoded(&key, &(&h.run, written + retained.get() + count))?;
            rows.push((key, receipt));
            self.commit(&rows, None, || {
                if role() == active { active } else { Role::User }
            })?;
            written += count;
            Ok(())
        };
        self.with_titles(&h, active, &role, |hit, source, _| {
            if stored(self, &h, &hit, &source)?.is_some() {
                retained.set(retained.get() + 1);
                return Ok(());
            }
            batch.push((hit, source));
            if batch.len() == LIMIT {
                save(&mut batch)?
            }
            Ok(())
        })?;
        save(&mut batch)?;
        check(active, &role)?;
        let key = format!("{}/vectors", h.scope);
        let retained = retained.get();
        let receipt = encoded(&key, &(&h.run, written + retained))?;
        self.commit(&[(key, receipt)], None, || {
            if role() == active { active } else { Role::User }
        })?;
        Ok(format!(
            "BGE • {written} titres préparés, {retained} déjà vérifiés. {} titres dans l’index lexical.",
            h.included
        ))
    }
    pub(super) fn semantic(
        &self,
        raw: &str,
        role: impl Fn() -> Role,
        embed: impl FnOnce(&[String]) -> Result<Vec<Vec<u8>>>,
    ) -> Result<String> {
        let active = role();
        let h = self.checkpoint(active)?;
        let raw = raw.trim();
        if raw.is_empty() || raw.encode_utf16().count() > 900 {
            return Err("Indiquez le symptôme recherché (900 caractères au maximum).");
        }
        let q = embed(&[raw.to_owned()])?
            .pop()
            .filter(|v| v.len() == DIMENSION)
            .ok_or(IO)?;
        let mut best = Vec::new();
        let mut count = 0;
        self.with_titles(&h, active, &role, |hit, source, title| {
            if let Some(v) = stored(self, &h, &hit, &source)? {
                count += 1;
                best.push((cosine(&q, &v), hit.id, title));
                best.sort_by(|a, b| b.0.total_cmp(&a.0).then(a.1.cmp(&b.1)));
                best.truncate(20);
            }
            Ok(())
        })?;
        if count == 0 {
            return Err("Préparez les titres avec BGE avant cette recherche.");
        }
        let mut report = format!(
            "BGE • {count} titres vérifiés sur {}. Les scores indiquent une proximité à vérifier.",
            h.included
        );
        for (score, id, title) in best {
            write!(report, "\r\n#{id} • {score:.3} • {title}").unwrap()
        }
        Ok(report)
    }
}
