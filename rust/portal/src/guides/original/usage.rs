//! Fixed topics and guide identifiers only. No raw questions, paths, times or names.
use super::*;

#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(in crate::guides) struct Counter {
    theme: String,
    pub(in crate::guides) document_id: String,
    count: u64,
}

fn theme(q: &str) -> &'static str {
    content_words(q)
        .iter()
        .find_map(|s| {
            Some(match s.as_str() {
                "imprimer" | "photocopieur" | "scanner" | "toner" => "Impression et numérisation",
                "mail" | "outlook" | "exchange" | "messagerie" | "smtp" | "imap" => "Messagerie",
                "vpn" | "wi-fi" | "réseau" | "internet" | "wifi" | "ethernet" => {
                    "Réseau et accès distant"
                }
                "compte" | "mot-de-passe" | "authentification" | "connexion" | "sso" | "mfa" => {
                    "Comptes et accès"
                }
                "téléphone" | "teams" | "voip" | "casque" => "Téléphonie et réunion",
                "ordinateur" | "écran" | "clavier" | "disque" | "windows" | "macos" | "linux" => {
                    "Poste de travail"
                }
                "excel" | "word" | "licence" | "sap" | "citrix" => "Applications",
                _ => return None,
            })
        })
        .unwrap_or("Autres demandes")
}
impl Hub {
    pub(super) fn usage_view(&self) -> Value {
        let mut counters = self.catalog.counts.iter().collect::<Vec<_>>();
        counters.sort_by(|x, y| y.count.cmp(&x.count).then_with(|| x.theme.cmp(&y.theme)));
        json!(counters)
    }
    pub(in crate::guides) fn record_usage(
        &mut self,
        query: &str,
        hits: &[Hit],
        role: &impl Fn() -> Role,
    ) -> Result<()> {
        check_scope(role(), self.role)?;
        let mut next = self.catalog.clone();
        let topic = theme(query);
        let mut ids = Vec::new();
        if hits.is_empty() {
            ids.push("");
        }
        for h in hits {
            let g = self.guide(&h.document)?;
            if !g.enabled || g.hash != h.document_hash {
                return Err("Documents modifiés. Relancez la recherche.");
            }
            if !ids.contains(&g.id.as_str()) {
                ids.push(g.id.as_str());
            }
        }
        for id in ids {
            if let Some(c) = next
                .counts
                .iter_mut()
                .find(|c| c.document_id == id && c.theme == topic)
            {
                c.count = c.count.checked_add(1).ok_or(IO)?;
            } else {
                next.counts.push(Counter {
                    theme: topic.into(),
                    document_id: id.into(),
                    count: 1,
                });
            }
        }
        // A usage-only update must not invalidate an otherwise valid document selection.
        let tx = self.db.begin_write().map_err(|_| IO)?;
        {
            let mut table = tx.open_table(TABLE).map_err(|_| IO)?;
            table
                .insert("catalog", sealed(&next)?.as_slice())
                .map_err(|_| IO)?;
        }
        check_scope(role(), self.role)?;
        tx.commit().map_err(|_| IO)?;
        self.catalog = next;
        Ok(())
    }
}
