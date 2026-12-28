//! Commands for the one WebView2 that belongs to this window.
//! Inspection and manual reads cannot broaden the visible search.
use super::*;
use crate::{site::Page, team};
const FIRST: &str = "Relisez la page des tickets, puis inspectez son tableau.";
const CHANGED: &str = "La liste ou sa révision a changé. Inspectez de nouveau le tableau.";
pub(super) fn hint(op: usize) -> &'static str {
    match op {
        87 => "Afficher la fenêtre GLPI intégrée sans rouvrir de session.",
        88 => {
            "Masquer GLPI sans fermer la session. Les résultats déjà lus restent visibles dans les volets du client."
        }
        89 => {
            "Afficher la page active et sa révision, sans publier son adresse de recherche. Cette actualisation oublie le tableau sélectionné."
        }
        90 => {
            "Inspecter le seul tableau de tickets reconnu sur la dernière page lue. Aucune navigation."
        }
        91 => "Révision et numéro du tableau, tels qu’affichés à l’inspection. Exemple • 12;1",
        _ => {
            "Révision et numéro du tableau sélectionné. Relire la page visible uniquement, sans lancer de collecte complète."
        }
    }
}
pub(super) fn choice(raw: &str, revision: u64) -> team::Result<()> {
    match raw.trim().split_once(';') {
        Some((r, t)) if r.trim().parse::<u64>() == Ok(revision) && t.trim() == "1" => Ok(()),
        _ => Err(CHANGED),
    }
}
impl App {
    pub(super) fn navigation(&mut self, op: usize) -> team::Result<()> {
        use crate::workspace::require;
        let active = policy::profile().active();
        require(active, false)?;
        if policy::blocked()
            || self.transfer.is_some()
            || self.sync_job.is_some()
            || self.started.is_some()
        {
            return Err(CHANGED);
        }
        let win = &self.win;
        let browser = self.browser.as_ref().ok_or(FIRST)?;
        let result = match op {
            87 | 88 => {
                browser.set_displayed(op == 87).map_err(|_| CHANGED)?;
                if op == 87 {
                    "GLPI affiché.".to_owned()
                } else {
                    "GLPI masqué • session toujours ouverte.".to_owned()
                }
            }
            89 => {
                let (revision, page) = browser.page().ok_or(CHANGED)?;
                browser.inspect_table(None);
                let label = match page {
                    Page::Portal => "Portail".to_owned(),
                    Page::List => "Liste de tickets".to_owned(),
                    Page::Ticket(id) => format!("Ticket #{id}"),
                };
                format!(
                    "Page active • {label}\r\nInstallation • {}\r\nRévision {revision} • {}",
                    browser.site.home(),
                    if browser.displayed() {
                        "affichée"
                    } else {
                        "masquée"
                    }
                )
            }
            90..=92 => {
                let Some((revision, Page::List)) = browser.page() else {
                    return Err(FIRST);
                };
                let t = self
                    .view
                    .as_ref()
                    .and_then(|v| v.table.as_ref())
                    .ok_or(FIRST)?;
                if self.generation != Some(revision) {
                    return Err(CHANGED);
                }
                let summary = format!(
                    "Tableau 1 • {} lignes • {} colonnes\r\n{}\r\nSélection • {revision};1",
                    t.rows.len(),
                    t.columns.len(),
                    t.columns.join(" · ")
                );
                if op == 90 {
                    browser.inspect_table(Some(revision));
                    summary
                } else {
                    choice(&win.get(ENTRY), revision)?;
                    if op == 91 {
                        if !browser.select_table(revision) {
                            return Err(CHANGED);
                        }
                        format!("Tableau sélectionné pour cette lecture.\r\n{summary}")
                    } else {
                        if !browser.chosen(revision) {
                            return Err(CHANGED);
                        }
                        if policy::profile().active() != active || policy::blocked() {
                            return Err(PROFILE);
                        }
                        browser.read().map_err(|_| FIRST)?;
                        browser.inspect_table(None);
                        self.view = None;
                        self.generation = None;
                        self.started = Some(Instant::now());
                        win.set(ENTRY, "");
                        win.set(FILTER, "");
                        win.set(OUTPUT, "");
                        win.panel(READER);
                        self.win
                            .layout(self.browser.as_ref())
                            .map_err(|_| CHANGED)?;
                        self.win.status("Relecture du tableau affiché…");
                        return Ok(());
                    }
                }
            }
            _ => return Err(FIRST),
        };
        if policy::profile().active() != active || policy::blocked() {
            return Err(PROFILE);
        }
        win.set(OUTPUT, &result);
        win.status("Navigateur actif • aucune soumission.");
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    #[test]
    fn exact_revision_one_unambiguous_table() {
        assert!(super::choice("42;1", 42).is_ok());
        for v in ["41;1", "42;0", "42;2", "41;1;2", "42", "42;1;", "0;1", ""] {
            assert!(super::choice(v, 42).is_err())
        }
    }
}
