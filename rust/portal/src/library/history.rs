//! Incremental prefilter for the original local library. A page and its
//! checkpoint commit together. Never enable online collection from this view.
use super::*;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};
const PAGE: usize = 128;
pub(super) const IMPORT_EPOCH: &str = "import-epoch";
#[derive(Serialize, Deserialize)]
struct Receipt {
    source: String,
    enabled: bool,
    done: usize,
    total: usize,
    details: usize,
    last: String,
    updated: String,
}
#[derive(Serialize, Deserialize)]
struct Page {
    source: String,
    rows: BTreeMap<String, Summary>,
}
#[derive(Default, Serialize, Deserialize)]
struct Summary {
    bits: [u64; 32],
    fragments: usize,
    tokens: usize,
}
pub(super) static WORDS: std::sync::LazyLock<regex::Regex> =
    std::sync::LazyLock::new(|| regex::Regex::new(r"[\p{L}\p{N}\p{Co}]+").unwrap());
// A negative result skips a read, never a document in the corpus statistics.
// Match the same accent folding and tokenization as the ranking pass.
fn grams(s: &str) -> impl Iterator<Item = usize> + '_ {
    s.as_bytes()
        .windows(3)
        .map(|w| ((usize::from(w[0]) * 257 + usize::from(w[1])) * 257 + usize::from(w[2])) % 2048)
}
fn add(bits: &mut [u64; 32], text: &str) {
    for n in grams(text) {
        bits[n / 64] |= 1 << (n % 64)
    }
}
fn maybe(bits: &[u64; 32], words: &[&str]) -> bool {
    words.is_empty()
        || words
            .iter()
            .any(|w| grams(w).all(|n| bits[n / 64] & (1 << (n % 64)) != 0))
}
impl Library {
    fn scope_key(&self, role: Role) -> Result<(String, String)> {
        require(role, false)?;
        let k = format!(
            "private-history/v1/{}",
            hash(
                serde_json::to_vec(&(role, &self.state.site, &self.state.identity))
                    .map_err(|_| IO)?
            )
        );
        let stamp = get::<String>(&self.db, IMPORT_EPOCH)?.unwrap_or_default();
        let rev = hash(format!(
            "{k}/fragments-2/{}-{}-{stamp}",
            self.state.cursor, self.state.count
        ));
        Ok((k, rev))
    }
    fn local_page(&self, last: &str) -> Result<BTreeSet<String>> {
        let read = self.db.begin_read().map_err(|_| IO)?;
        let t = read.open_table(TABLE).map_err(|_| IO)?;
        let mut ids = BTreeSet::new();
        for prefix in ["ticket/", "import/", "capture-body/"] {
            let from = format!("{prefix}{last}");
            for pair in t.range(from.as_str()..).map_err(|_| IO)?.take(PAGE + 1) {
                let (k, _) = pair.map_err(|_| IO)?;
                let Some(id) = k.value().strip_prefix(prefix) else {
                    break;
                };
                if id > last {
                    ids.insert(id.to_owned());
                }
            }
        }
        Ok(ids.into_iter().take(PAGE).collect())
    }
    pub(super) fn history_command(
        &self,
        op: &str,
        role: Role,
        check: &impl Fn() -> Result<()>,
    ) -> Result<Value> {
        check()?;
        let (key, source) = self.scope_key(role)?;
        let old = get::<Receipt>(&self.db, &key)?;
        // The on/off decision belongs to the source. Never share pages or
        // text between operators. Preserve the legacy role receipt on upgrade.
        let switch = format!(
            "history-switch/v1/{}",
            hash(serde_json::to_vec(&(&self.state.site, &self.state.identity)).map_err(|_| IO)?)
        );
        let setting = get::<bool>(&self.db, &switch)?;
        let enabled = setting.unwrap_or_else(|| old.as_ref().is_none_or(|p| p.enabled));
        let mut p = match old {
            Some(r) if r.source == source => r,
            _ => Receipt {
                source,
                enabled,
                done: 0,
                total: self.local_ids()?.len(),
                details: 0,
                last: String::new(),
                updated: String::new(),
            },
        };
        p.enabled = enabled;
        if p.done > p.total
            || p.details > p.done
            || (p.done != p.total && !p.done.is_multiple_of(PAGE))
        {
            return Err(IO);
        }
        let mut entries = vec![];
        match op {
            "library.history.pause" => p.enabled = false,
            "library.history.resume" => p.enabled = true,
            "library.history.get" | "advance" => {}
            _ => return Err(BAD),
        }
        if op == "advance" && p.enabled && p.done < p.total {
            let ids = self.local_page(&p.last)?;
            if ids.len() != PAGE.min(p.total - p.done) {
                return Err(IO);
            }
            let mut page = Page {
                source: p.source.clone(),
                rows: BTreeMap::new(),
            };
            let pk = format!("{key}/{}", p.done / PAGE);
            for id in ids {
                check()?;
                let d = self.local_copy(&id)?.ok_or(IO)?;
                let d = d.with_disputes(self.keys(&format!("alternative/{id}/"))?.len())?;
                let mut summary = Summary::default();
                d.visit_fragments(check, |f| {
                    let s = glpi_pilot::context::plain(f["text"].as_str().ok_or(BAD)?);
                    summary.fragments += 1;
                    for word in WORDS.find_iter(&s) {
                        summary.tokens += 1;
                        add(&mut summary.bits, word.as_str());
                    }
                    Ok(())
                })?;
                page.rows.insert(id.clone(), summary);
                p.done += 1;
                p.last = id;
                p.details += usize::from(
                    d.confirmed() && self.keys(&format!("alternative/{}/", p.last))?.is_empty(),
                );
            }
            p.updated =
                chrono::DateTime::<chrono::Utc>::from(std::time::SystemTime::now()).to_rfc3339();
            entries.push((pk.clone(), encoded(&pk, &page)?));
        }
        if matches!(op, "library.history.pause" | "library.history.resume") {
            entries.push((switch.clone(), encoded(&switch, &p.enabled)?));
        }
        if !entries.is_empty() || enabled != p.enabled {
            entries.push((key.clone(), encoded(&key, &p)?));
            self.commit(&entries, None, || {
                if check().is_ok() { role } else { Role::User }
            })?
        }
        check()?;
        let running = p.enabled && p.done < p.total;
        let empty = p.total == 0;
        let phase = if !p.enabled {
            "paused"
        } else if running {
            "index"
        } else if empty {
            if setting.is_some() || op == "library.history.resume" {
                "paused"
            } else {
                "waiting"
            }
        } else {
            "current"
        };
        let message = if !p.enabled {
            "Synchronisation suspendue sur ce poste. Les données déjà lues sont conservées."
        } else if phase == "paused" {
            "Synchronisation suspendue. La progression est conservée."
        } else if empty {
            "Démarrage automatique dès que la session GLPI est ouverte."
        } else {
            "Titres et conversations des copies locales. Aucune synchronisation avec le serveur."
        };
        let stamp = (!p.updated.is_empty()).then_some(&p.updated);
        Ok(
            json!({"available":true,"enabled":p.enabled,"running":running,"suspended":false,
          "embedded":null,"phase":phase,"total":(!empty).then_some(p.total),"indexed":p.done,
          "details":p.details,"failed":0,"pending":p.done-p.details,
          "lastScanAt":stamp,"lastCompletedAt":if p.done==p.total{stamp}else{None},"nextAt":null,
          "contentBge":{"state":if empty{"waiting"}else{"disabled"},"reason":(!empty).then_some("Index lexical local uniquement."),
            "tickets":null,"readyTickets":null,"passages":null,"readyPassages":null,
            "solutions":null,"readySolutions":null,"queued":null,"skipped":null,"reviewed":null},
          "message":message}),
        )
    }
    // Only exclude IDs in completed pages for this exact revision. A stale
    // checkpoint or the unprocessed suffix always falls back to a full scan.
    pub(super) fn exclude_misses(
        &self,
        ids: &mut BTreeSet<String>,
        role: Role,
        words: &[&str],
        text: &str,
        check: &impl Fn() -> Result<()>,
    ) -> Result<(usize, usize)> {
        if words.is_empty() {
            return Ok((0, 0));
        }
        let (key, source) = self.scope_key(role)?;
        let Some(p) = get::<Receipt>(&self.db, &key)? else {
            return Ok((0, 0));
        };
        if p.source != source || p.total != ids.len() || p.done > p.total {
            return Ok((0, 0));
        }
        let (mut docs, mut tokens) = (0usize, 0usize);
        for i in 0..p.done.div_ceil(PAGE) {
            check()?;
            let Some(page) = get::<Page>(&self.db, &format!("{key}/{i}"))? else {
                continue;
            };
            if page.source != source {
                continue;
            }
            for (id, row) in page.rows {
                if id != text && !maybe(&row.bits, words) && ids.remove(&id) {
                    docs = docs.checked_add(row.fragments).ok_or(IO)?;
                    tokens = tokens.checked_add(row.tokens).ok_or(IO)?;
                }
            }
        }
        Ok((docs, tokens))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn literal_prefilter_preserves_accents_short_tokens_and_disjunction() {
        let mut bits = [0; 32];
        for text in ["Bureau ÉTAGE 3", "Suivi, pièce chargée", "文書"] {
            let folded = glpi_pilot::context::plain(text);
            add(&mut bits, &folded);
            for (i, _) in folded.char_indices() {
                assert!(maybe(&bits, &["absent", &folded[i..]]))
            }
        }
        assert!(!maybe(&bits, &["abcxyz"]));
        assert!(maybe(&bits, &["3"]));
    }
}
