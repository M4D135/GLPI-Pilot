//! Per-user model preference for the native client. The application pack
//! remains read-only. Never pass a path or unrecognised ID to the engine.
use super::*;
use glpi_pilot::models::{
    self, Memory,
    weights::{self, Installation},
};
use std::fmt::Write as _;
const MISSING: &str =
    "Modèle absent ou incomplet. Choisissez un modèle installé dans le catalogue.";
const CHANGED: &str = "Le choix ou le profil a changé. Actualisez le catalogue.";
pub const ACTIONS: &[&str] = &[
    "Moteur • catalogue et mémoire",
    "Moteur • taille des fichiers",
    "Moteur • sélectionner un modèle…",
    "Moteur • reprendre le choix du pack…",
];
pub fn help(op: usize) -> &'static str {
    match op {
        48 => "Inventaire du pack Relais et recommandations locales, sans téléchargement.",
        49 => "Identifiant du modèle pour afficher les fichiers et la taille d’une copie complète.",
        50 => "Identifiant exact du modèle installé à utiliser lors des prochaines générations.",
        _ => "Retirer la préférence privée et retrouver la sélection automatique du pack.",
    }
}
pub(crate) fn memory() -> Memory {
    use windows_sys::Win32::System::SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX};
    let mut m = MEMORYSTATUSEX {
        dwLength: std::mem::size_of::<MEMORYSTATUSEX>() as u32,
        ..Default::default()
    };
    if unsafe { GlobalMemoryStatusEx(&mut m) } == 0 {
        return Memory {
            total: 0,
            available: 0,
        };
    }
    Memory {
        total: m.ullTotalPhys,
        available: m.ullAvailPhys,
    }
}
#[derive(Default, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
pub struct Choice {
    revision: u64,
    id: Option<String>,
}
const FILE: &str = "model-choice.v1";
impl Choice {
    pub fn load(base: &Path) -> Result<Self> {
        let path = base.join(FILE);
        if !path.try_exists().map_err(|_| IO)? {
            return Ok(Self::default());
        }
        let choice: Self = unseal(&team::read(&path, 65536)?)?;
        if choice.revision == 0
            || choice
                .id
                .as_ref()
                .is_some_and(|id| models::memory_need(id).is_none())
        {
            return Err(INVALID);
        }
        Ok(choice)
    }
    pub(crate) fn selected<'a>(&'a self, inv: &'a Installation) -> Result<&'a str> {
        if let Some(id) = &self.id {
            if inv.installed.contains(id) {
                return Ok(id);
            }
            return Err(MISSING);
        }
        if inv.selected_installed {
            Ok(&inv.selected_id)
        } else if let [id] = inv.installed.as_slice() {
            Ok(id)
        } else {
            Err(MISSING)
        }
    }
    pub fn prepare(
        &self,
        role: Role,
        target: Option<&str>,
        inv: &Installation,
    ) -> Result<(Self, String)> {
        require(role, false)?;
        if let Some(id) = target
            && (models::memory_need(id).is_none() || !inv.installed.iter().any(|i| i == id))
        {
            return Err(MISSING);
        }
        let next = Self {
            revision: self.revision.checked_add(1).ok_or(INVALID)?,
            id: target.map(str::to_string),
        };
        let current = self.selected(inv).unwrap_or("aucun modèle utilisable");
        let effective = next.selected(inv).unwrap_or("aucun modèle utilisable");
        let mut prompt = format!("Modèle actuel • {current}\nProchain modèle • {effective}\n");
        if let Some(id) = target {
            let need = models::memory_need(id).ok_or(MISSING)?;
            let available = memory().available;
            if available > 0 && available < need + (1 << 30) {
                prompt.push_str("Mémoire disponible faible pour ce modèle.\n")
            }
        } else {
            prompt.push_str("Retour au choix du pack.\n")
        }
        prompt.push_str("Enregistrer ce choix pour les prochaines générations locales de ce compte Windows ? Aucun téléchargement.");
        Ok((next, prompt))
    }
    pub fn apply(
        &self,
        base: &Path,
        role: Role,
        next: &Self,
        guard: impl Fn() -> bool,
    ) -> Result<()> {
        require(role, false)?;
        if self.revision.checked_add(1) != Some(next.revision) || !guard() {
            return Err(CHANGED);
        }
        team::make_local(base)?;
        team::directory(base)?;
        let _lock = team::exclusive(&base.join("model-choice.lock"))?;
        if Self::load(base)? != *self {
            return Err(CHANGED);
        }
        team::write_checked(&base.join(FILE), &sealed(next)?, true, || {
            if guard() { Ok(()) } else { Err(CHANGED) }
        })
    }
}

// The executable is always read from the application pack. Private installs
// contribute only catalogue weights, never a binary or command line.
pub struct Selection {
    runtime: PathBuf,
    weights: PathBuf,
}
impl models::local::Source for Selection {
    fn runtime_root(&self) -> &Path {
        &self.runtime
    }
    fn weights_root(&self) -> &Path {
        &self.weights
    }
}
pub(crate) fn managed(base: &Path) -> PathBuf {
    base.join("modeles")
}
pub(crate) fn receipt(root: &Path, id: &str) -> Result<String> {
    team::directory(root)?;
    let (model, nonce): (String, String) = unseal(&team::read(&root.join("receipt.dat"), 65536)?)?;
    if model != id || nonce.is_empty() {
        return Err(INVALID);
    }
    Ok(nonce)
}
pub(crate) fn owned(base: &Path, id: &str) -> bool {
    if models::memory_need(id).is_none() {
        return false;
    }
    let root = managed(base).join(id);
    receipt(&root, id).is_ok()
        && weights::inspect(id, &root.join("models"), false).is_ok_and(|r| r.valid_structure)
}
pub fn inventory(base: &Path, pack: Option<&Path>) -> Result<Installation> {
    let mut inv = match pack {
        Some(root) => weights::installation(root)?,
        None => Installation::from_inventory(vec![], vec![], None),
    };
    let folder = managed(base);
    if !folder.try_exists().map_err(|_| IO)? {
        return Ok(inv);
    }
    team::directory(&folder)?;
    for row in memory().catalogue() {
        let id = row.id;
        if !inv.installed.contains(&id) && owned(base, &id) {
            inv.incomplete.retain(|i| i != &id);
            inv.installed.push(id);
        }
    }
    Ok(Installation::from_inventory(
        inv.installed,
        inv.incomplete,
        inv.selected_installed.then_some(inv.selected_id.as_str()),
    ))
}
pub fn resolve(root: &Path) -> Result<(Selection, String)> {
    let base = crate::ui::model_base()?;
    let inv = inventory(&base, Some(root))?;
    let id = Choice::load(&base)?.selected(&inv)?.to_owned();
    let weights = if owned(&base, &id) {
        managed(&base).join(&id)
    } else {
        root.to_owned()
    };
    Ok((
        Selection {
            runtime: root.to_owned(),
            weights,
        },
        id,
    ))
}

pub fn effective(inv: &Installation) -> Result<String> {
    let base = crate::ui::model_base()?;
    let choice = Choice::load(&base)?;
    Ok(choice.selected(inv)?.to_owned())
}
fn gib(bytes: u64) -> String {
    format!("{:.2} Gio", bytes as f64 / 1_073_741_824.)
}
pub fn status(base: &Path, inv: &Installation) -> Result<String> {
    let choice = Choice::load(base)?;
    let ram = memory();
    let mut rows = ram.catalogue();
    inv.apply_issues(&mut rows);
    let id = choice.selected(inv).unwrap_or("aucun modèle utilisable");
    let mut out = format!(
        "Modèle effectif • {id}\r\nPréférence privée • {}\r\nMémoire disponible • {} sur {}\r\n\r\n",
        choice.id.as_deref().unwrap_or("choix du pack"),
        gib(ram.available),
        gib(ram.total)
    );
    for r in &rows {
        let fit = match r.fit.as_str() {
            "ok" => "adapté",
            "tight" => "serré",
            "too-large" => "trop grand",
            _ => "inconnu",
        };
        let present = if inv.installed.contains(&r.id) {
            "présent"
        } else if r.issue.is_empty() {
            "absent"
        } else {
            "incomplet"
        };
        let _ = write!(
            out,
            "{} • {present} • {fit}{}{}{}\r\n",
            r.id,
            if r.trial { " • essai" } else { "" },
            if r.memory_short {
                " • mémoire libre faible"
            } else {
                ""
            },
            if r.recommended {
                " • recommandé pour cette mémoire"
            } else {
                ""
            }
        );
    }
    for id in &inv.installed {
        if !rows.iter().any(|m| &m.id == id) {
            let _ = write!(out, "{id} • ancien modèle présent\r\n");
        }
    }
    out.push_str(
        "\r\nLa présence est vérifiée par en-tête. Les empreintes sont vérifiées avant génération.",
    );
    Ok(out)
}
pub fn size(id: &str) -> Result<String> {
    let parts = weights::sizes(id)?;
    let mut out = format!("Copie complète • {id}\r\n");
    let mut total = 0u64;
    for (name, bytes) in parts {
        total = total.checked_add(bytes).ok_or(INVALID)?;
        let _ = write!(out, "{name} • {bytes} octets\r\n");
    }
    let need = models::memory_need(id).ok_or(MISSING)?;
    let _ = write!(
        out,
        "\r\nTaille totale • {total} octets ({})\r\nMémoire estimée • {}\r\nLes fichiers déjà présents ne sont pas déduits. Aucun téléchargement.",
        gib(total),
        gib(need)
    );
    Ok(out)
}

#[cfg(test)]
mod tests {
    use super::*;
    fn inventory() -> Installation {
        Installation::from_inventory(
            vec!["qwen3.5-2b".into(), "gemma-4-e4b".into()],
            vec!["qwen3.5-9b".into()],
            None,
        )
    }
    #[test]
    fn model_choices_only_installed_and_private_across_reopen() {
        let base = std::env::temp_dir().join(format!("glpi-model-{}", team::guid().unwrap()));
        let inv = inventory();
        let initial = Choice::load(&base).unwrap();
        assert_eq!(initial.selected(&inv), Ok("qwen3.5-2b"));
        assert!(
            initial
                .prepare(Role::User, Some("gemma-4-e4b"), &inv)
                .is_err()
        );
        for raw in [
            "",
            "..\\x",
            "qwen3.5-9b",
            "QWEN3.5-2B",
            "http://test.invalid",
            "gemma-4-e4b\n",
        ] {
            assert!(initial.prepare(Role::Tech, Some(raw), &inv).is_err());
        }
        let next = initial
            .prepare(Role::Tech, Some("gemma-4-e4b"), &inv)
            .unwrap()
            .0;
        assert!(initial.apply(&base, Role::User, &next, || true).is_err());
        assert_eq!(
            initial.apply(&base, Role::Tech, &next, || false),
            Err(CHANGED)
        );
        assert!(!base.exists());
        initial.apply(&base, Role::Tech, &next, || true).unwrap();
        assert_eq!(
            initial.apply(&base, Role::Tech, &next, || true),
            Err(CHANGED)
        );
        let current = Choice::load(&base).unwrap();
        assert_eq!(current.selected(&inv), Ok("gemma-4-e4b"));
        let mut removed = inventory();
        removed.installed.pop();
        assert_eq!(current.selected(&removed), Err(MISSING));
        let reset = current.prepare(Role::Admin, None, &removed).unwrap().0;
        current.apply(&base, Role::Admin, &reset, || true).unwrap();
        assert_eq!(
            Choice::load(&base).unwrap().selected(&inv),
            Ok("qwen3.5-2b")
        );
        fs::write(base.join(FILE), b"bad").unwrap();
        assert!(Choice::load(&base).is_err());
        fs::remove_dir_all(&base).unwrap()
    }
    #[test]
    fn model_choices_estimate_for_multi_file_and_reject_paths() {
        let plan = size("qwen3.8-4b-distill").unwrap();
        assert!(plan.contains("2783446304 octets"));
        assert!(size("..\\x").is_err());
        for row in memory().catalogue() {
            let plan = size(&row.id).unwrap();
            assert_eq!(
                plan.matches(".gguf").count(),
                weights::sizes(&row.id).unwrap().len()
            );
        }
    }
}
