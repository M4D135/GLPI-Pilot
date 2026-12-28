//! Explicit review of source-only portable patches and local settings.
//! A confirmation is tied to both the original catalogue and the input file.
use super::*;
use crate::{
    team,
    workspace::{
        require,
        sources::{self, Catalog, Change, transfer},
    },
};
use std::path::PathBuf;
const CHANGED: &str = "Aperçu absent, expiré ou périmé. Préparez une nouvelle comparaison.";
const CANCEL: &str = "Opération annulée. Les réglages restent inchangés.";
pub(super) struct Review {
    before: Catalog,
    change: Change,
    file: Option<(PathBuf, Vec<u8>)>,
    role: Role,
    created: Instant,
}
impl Review {
    fn valid(&self, role: Role, now: &Catalog) -> bool {
        self.before == *now
            && self.role == role
            && self.created.elapsed() < Duration::from_secs(300)
            && self.file.as_ref().is_none_or(|(path, data)| {
                path.to_str()
                    .is_some_and(|s| metrics::file_path(s, "json").is_ok())
                    && team::read(path, 4 * 1024 * 1024).is_ok_and(|v| v == *data)
            })
    }
}
impl App {
    pub(super) fn configure_sources(
        &mut self,
        cmd: usize,
        op: usize,
        role: Role,
    ) -> team::Result<()> {
        require(role, false)?;
        if policy::blocked() || self.sync_job.is_some() || self.collecting() {
            return Err(PROFILE);
        }
        if self.check && self.site().is_none_or(|s| s.home() != fixture::HOME) {
            return Err(CHANGED);
        }
        let base = work::local(self.check)?;
        let win = &self.win;
        let catalog = sources::load(&base, role)?;
        let input = win.get(ENTRY);
        let raw = input.trim();
        let host = win.get(HOST);
        let guard = || {
            !policy::blocked()
                && policy::profile().active() == role
                && win.selected(PANEL) == SOURCES
                && win.selected(OPTION) == op
                && win.get(ENTRY) == input
                && win.get(HOST) == host
        };
        if !guard() {
            return Err(CHANGED);
        }
        if cmd != PRIMARY {
            if cmd == SECOND || op != 17 && cmd == OPTION {
                self.configuration = None
            }
            if cmd == SECOND {
                win.set(ENTRY, "")
            }
            let info = if op == 17 {
                self.configuration
                    .as_ref()
                    .filter(|v| v.valid(role, &catalog))
                    .map(|v| v.change.review())
                    .transpose()?
                    .unwrap_or_else(|| CHANGED.into())
            } else {
                format!("{}\r\n\r\n{}", sources::help(op), catalog.list())
            };
            win.set(OUTPUT, &info);
            win.set(
                PRIMARY,
                match op {
                    10 | 12 => "Consulter",
                    14 => "Exporter…",
                    17 => "Appliquer…",
                    _ => "Prévisualiser",
                },
            );
            return Ok(());
        }
        let prior = self.configuration.take();
        match op {
            10 => {
                let form = catalog.private_form()?;
                if !input.is_empty()
                    && input != form
                    && !self.check
                    && !win.confirm("Remplacer la saisie par les réglages actuels du poste ?")
                {
                    return Err(CANCEL);
                }
                if !guard() {
                    return Err(CHANGED);
                }
                win.set(ENTRY, &form);
                win.set(
                    OUTPUT,
                    &format!(
                        "{}\r\n\r\n{}\r\n{}",
                        sources::help(op),
                        catalog.list(),
                        catalog
                            .automation
                            .summary(crate::workspace::automation::now())?
                    ),
                );
                win.status(
                    "Réglages du poste. Pour les partager utilisez l’export limité aux sources.",
                );
            }
            12 => {
                let text = transfer::versions(&base, role, &catalog)?;
                if !guard() {
                    return Err(CHANGED);
                }
                win.set(OUTPUT, &text);
                win.status("Historique chiffré du poste.");
            }
            14 => {
                let choice = files::Selection::ExportSources.path(win, raw, self.check)?;
                if !guard() {
                    return Err(CHANGED);
                }
                let raw = choice.as_str();
                let path = metrics::file_path(raw, "json")?;
                let data = catalog.export()?;
                if self.check||!win.confirm(&format!("Créer un fichier de configuration portable pour GLPI Pilot 6.3.1 ? Les noms, adresses et limites des sources seront en clair.\n{raw}")){return Err(CANCEL)}
                let _lock = team::exclusive(&base.join("sources.lock"))?;
                if sources::load(&base, role)? != catalog {
                    return Err(CHANGED);
                }
                team::write_checked(path, &data, false, || {
                    if guard() { Ok(()) } else { Err(CHANGED) }
                })?;
                win.set(ENTRY, "");
                win.set(OUTPUT,"Fichier de sources enregistré. La planification et les données privées restent sur le poste.");
            }
            17 => {
                if !self.check && self.browser.is_some() {
                    return Err("Déconnectez-vous avant de préparer et appliquer des réglages.");
                }
                let preview = prior.ok_or(CHANGED)?;
                if !preview.valid(role, &catalog) {
                    return Err(CHANGED);
                }
                let text = preview.change.review()?;
                if text != win.get(OUTPUT) {
                    return Err(CHANGED);
                }
                if !self.check&&!win.confirm("Appliquer l’aperçu affiché ? La sélection active sera réinitialisée. Les réglages précédents seront conservés dans les versions locales."){return Err(CANCEL)}
                sources::save(&base, role, &catalog, &preview.change, || {
                    guard() && preview.valid(role, &catalog)
                })?;
                win.set(ENTRY, "");
                win.set(OUTPUT, &preview.change.report());
                win.status("Réglages locaux enregistrés. Aucun lancement de collecte.");
            }
            11 | 13 | 15 | 16 => {
                if !self.check && self.browser.is_some() {
                    return Err("Déconnectez-vous avant de préparer et appliquer des réglages.");
                }
                let mut file = None;
                let change = match op {
                    11 => catalog.local_change(raw)?,
                    13 => transfer::restore(
                        &base,
                        role,
                        &catalog,
                        raw.parse().map_err(|_| sources::help(op))?,
                    )?,
                    _ => {
                        let choice = files::Selection::LoadSources.path(win, raw, self.check)?;
                        if !guard() {
                            return Err(CHANGED);
                        }
                        let path = metrics::file_path(&choice, "json")?;
                        let bytes = team::read(path, 4 * 1024 * 1024)?;
                        let plan = catalog.portable_change(&bytes, op == 15)?;
                        file = Some((path.to_owned(), bytes));
                        plan
                    }
                };
                if !guard() {
                    return Err(CHANGED);
                }
                let text = change.review()?;
                win.set(OUTPUT, &text);
                if win.get(OUTPUT) != text {
                    return Err("Aperçu tronqué. Aucune modification possible.");
                }
                self.configuration = Some(Review {
                    before: catalog,
                    change,
                    file,
                    role,
                    created: Instant::now(),
                });
                win.status("Vérifiez les changements puis choisissez Appliquer l’aperçu dans les cinq minutes.");
            }
            _ => return Err(CHANGED),
        }
        Ok(())
    }
}
