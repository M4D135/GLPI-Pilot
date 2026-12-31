//! Manual, offline management of the pinned component. No launch or network access.
use super::{ARCHIVE, EXECUTABLE, VERSION, state};
use crate::team::{self, IO, Result};
use glpi_pilot::models::opencode::{self, BYTES};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    fs::{self, File},
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Path, PathBuf},
};
const UNKNOWN: &str = "Le dossier contient une version incomplète ou des fichiers inconnus. Aucun remplacement automatique.";
const INSTALL: &str = "Installez d’abord le composant.";
const CHANGED: &str = "Le contenu du composant ne correspond pas au programme attendu.";
fn exists(p: &Path) -> Result<bool> {
    p.try_exists().map_err(|_| IO)
}
mod resume;
#[derive(Clone)]
pub(crate) struct Component {
    root: PathBuf,
    bundle: PathBuf,
    pack: fn() -> Option<PathBuf>,
}
impl Component {
    pub(crate) fn system() -> Result<Self> {
        let root = PathBuf::from(std::env::var_os("LOCALAPPDATA").ok_or(IO)?)
            .join("GLPI-Pilot")
            .join("Relais")
            .join("assistant");
        let bundle = std::env::current_exe()
            .map_err(|_| IO)?
            .with_file_name("wad")
            .join("components")
            .join(format!("opencode-{VERSION}"));
        if [&root,&bundle].iter().any(|p|!matches!(p.components().next(),Some(std::path::Component::Prefix(p)) if matches!(p.kind(),std::path::Prefix::Disk(_)|std::path::Prefix::VerbatimDisk(_)))){return Err(IO);}
        Ok(Self {
            root,
            bundle,
            pack: || crate::assistant::pack().ok(),
        })
    }
    #[cfg(test)]
    pub(crate) fn fixture(root: PathBuf, bundle: PathBuf) -> Self {
        Self {
            root,
            bundle,
            pack: || None,
        }
    }
    fn component(&self) -> PathBuf {
        self.root.join(format!("opencode-{VERSION}"))
    }
    pub(super) fn inspect(&self) -> Result<(bool, bool, bool)> {
        let root = &self.root;
        let local = self.component();
        let bundled = &self.bundle;
        let exists = |path: &std::path::Path| path.try_exists().map_err(|_| team::IO);
        if exists(root)? {
            team::directory(root)?
        }
        let use_local = exists(&local.join("recu.json"))? || exists(&local.join("opencode.exe"))?;
        let dir = if use_local { &local } else { bundled };
        if exists(dir)? {
            team::directory(dir)?;
        }
        let path = dir.join("opencode.exe");
        let size = if exists(&path)? {
            let m = path.symlink_metadata().map_err(|_| team::IO)?;
            if !m.is_file() || m.file_attributes() & 0x400 != 0 {
                return Err(team::INVALID);
            }
            m.len()
        } else {
            0
        };
        let read = |path: PathBuf, limit| -> team::Result<Option<Vec<u8>>> {
            if exists(&path)? {
                team::read(&path, limit).map(Some)
            } else {
                Ok(None)
            }
        };
        let raw = read(dir.join("recu.json"), 4096)?.unwrap_or_default();
        let choice = read(root.join("actif"), 64)?;
        let choice = choice
            .as_deref()
            .map(std::str::from_utf8)
            .transpose()
            .map_err(|_| team::INVALID)?;
        let (installed, enabled) = state(
            &raw,
            size,
            choice,
            exists(&root.join("desactive"))?,
            !use_local,
        );

        Ok((installed, enabled, !use_local && installed))
    }
    pub(crate) fn status(&self, isolated: bool) -> Result<Value> {
        let (installed, enabled, bundled) = if isolated {
            (false, false, false)
        } else {
            self.inspect()?
        };
        let pack = (!isolated).then(self.pack).flatten();
        let engine = pack.as_ref().is_some_and(|p| {
            let bin = p.join("bin");
            team::directory(&bin).is_ok()
                && bin
                    .join("llama-server.exe")
                    .symlink_metadata()
                    .is_ok_and(|m| m.is_file() && m.file_attributes() & 0x400 == 0)
        });
        // RelaisHarnessFits excludes the two slow legacy languages. Current
        // languages and the legacy extractive 2B remain eligible.
        let ready = pack.is_some_and(|p| {
            crate::workspace::model::resolve(&p)
                .is_ok_and(|(_, id)| !matches!(id.as_str(), "bonsai-2.5-27b" | "qwen3.8-27b"))
        });
        Ok(
            json!({"available":!isolated&&cfg!(target_arch="x86_64"),"name":format!("OpenCode {VERSION}"),
     "downloadBytes":BYTES,"sourceUrl":format!("https://github.com/anomalyco/opencode/releases/tag/v{VERSION}"),
     "installed":installed,"bundled":bundled,"enabled":enabled,"running":false,"suspended":false,
     "engineInstalled":engine,"modelReady":ready,"install":null}),
        )
    }
    fn lock(&self) -> Result<(Vec<File>, File)> {
        team::make_local(&self.root)?;
        let pins = crate::transfer::pin(&self.root)?;
        let lease = team::exclusive(&self.root.join(".install.lock"))
            .map_err(|_| "Le composant est déjà en cours d’installation.")?;
        Ok((pins, lease))
    }
    fn verify(&self, bundled: bool) -> Result<File> {
        let dir = if bundled {
            self.bundle.clone()
        } else {
            self.component()
        };
        team::directory(&dir)?;
        let mut f = File::options()
            .read(true)
            .share_mode(1)
            .custom_flags(0x00200000)
            .open(dir.join("opencode.exe"))
            .map_err(|_| IO)?;
        let meta = f.metadata().map_err(|_| IO)?;
        if !meta.is_file() || meta.len() > 400 * 1024 * 1024 || meta.file_attributes() & 0x400 != 0
        {
            return Err(CHANGED);
        }
        let mut h = Sha256::new();
        std::io::copy(&mut f, &mut h).map_err(|_| IO)?;
        if format!("{:x}", h.finalize()) != EXECUTABLE {
            return Err(CHANGED);
        }
        Ok(f)
    }
    fn set_choice(&self, on: bool, check: &impl Fn() -> Result<()>) -> Result<()> {
        let (set, unset, bytes) = if on {
            ("actif", "desactive", VERSION)
        } else {
            ("desactive", "actif", "off")
        };
        let other = self.root.join(unset);
        if exists(&other)? {
            team::read(&other, 64)?;
        }
        // 6.4 only needs a durable opt-out to override an actual bundled
        // directory. Never clear a prior opt-out on an unbundled installation.
        if on || exists(&self.bundle)? {
            team::write_checked(&self.root.join(set), bytes.as_bytes(), true, check)?;
        }
        if exists(&other)? {
            check()?;
            fs::remove_file(other).map_err(|_| IO)?
        }
        Ok(())
    }
    pub(crate) fn enable(&self, on: bool, check: impl Fn() -> Result<()>) -> Result<()> {
        check()?;
        let _lock = self.lock()?;
        let (installed, _, bundled) = self.inspect()?;
        let _verified = if on {
            if !installed {
                return Err(INSTALL);
            }
            Some(self.verify(bundled)?)
        } else {
            None
        };
        self.set_choice(on, &check)
    }
    pub(crate) fn import(&self, archive: &Path, check: impl Fn() -> Result<()>) -> Result<()> {
        check()?;
        if !matches!(archive.components().next(),Some(std::path::Component::Prefix(p)) if matches!(p.kind(),std::path::Prefix::Disk(_)|std::path::Prefix::VerbatimDisk(_)))
            || !archive
                .extension()
                .is_some_and(|x| x.eq_ignore_ascii_case("zip"))
        {
            return Err(IO);
        }
        team::directory(archive.parent().ok_or(IO)?)?;
        let data = team::read(archive, BYTES)?;
        self.install_bytes(&data, check)
    }
    pub(crate) fn install_bytes(&self, data: &[u8], check: impl Fn() -> Result<()>) -> Result<()> {
        check()?;
        if data.len() != BYTES {
            return Err(
                "Cette archive n’est pas celle qui est publiée : sa taille ou son empreinte SHA-256 diffère.",
            );
        }
        let _lock = self.lock()?;
        self.install_locked(data, check)
    }
    fn install_locked(&self, data: &[u8], check: impl Fn() -> Result<()>) -> Result<()> {
        check()?;
        let dest = self.component();
        if exists(&dest)? {
            return Err(UNKNOWN);
        }
        let stage = self.root.join(format!("{}.tmp", team::guid()?));
        fs::create_dir(&stage).map_err(|_| IO)?;
        let result = (|| {
            team::directory(&stage)?;
            let mut size = 0;
            team::stream_checked(
                &stage.join("opencode.exe"),
                false,
                |f| {
                    size = opencode::extract_pinned(data, f)?;
                    Ok(())
                },
                &check,
            )?;
            let receipt =
                json!({"Version":VERSION,"Archive":ARCHIVE,"Bytes":size,"Sha256":EXECUTABLE});
            team::write_checked(
                &stage.join("recu.json"),
                receipt.to_string().as_bytes(),
                false,
                &check,
            )?;
            self.set_choice(false, &check)?;
            check()?;
            fs::rename(&stage, dest).map_err(|_| IO)
        })();
        if result.is_err() && team::directory(&stage).is_ok() {
            for name in ["opencode.exe", "recu.json"] {
                let _ = fs::remove_file(stage.join(name));
            }
            let _ = fs::remove_dir(stage);
        }
        result
    }
    pub(crate) fn remove(&self, check: impl Fn() -> Result<()>) -> Result<()> {
        check()?;
        if !exists(&self.root)? && !exists(&self.bundle)? {
            return Ok(());
        }
        let _lock = self.lock()?;
        let (installed, _, bundled) = self.inspect()?;
        if !installed {
            // A second removal is harmless. Do not repair or erase a component
            // with an unrecognised receipt or a directory we cannot authenticate.
            if exists(&self.component())? || exists(&self.bundle)? {
                return Err(UNKNOWN);
            }
            self.discard_partial(&check)?;
            if exists(&self.root.join("actif"))? {
                self.set_choice(false, &check)?;
            }
            return Ok(());
        }
        if bundled {
            return self.set_choice(false, &check);
        }
        let local = self.component();
        for entry in fs::read_dir(&local).map_err(|_| IO)? {
            let file = entry.map_err(|_| IO)?;
            if !matches!(
                file.file_name().to_str(),
                Some("recu.json" | "opencode.exe")
            ) {
                return Err(UNKNOWN);
            }
        }
        let verified = self.verify(false)?;
        self.discard_partial(&check)?;
        self.set_choice(false, &check)?;
        let quarantine = self.root.join(format!("{}.retired", team::guid()?));
        check()?;
        drop(verified);
        fs::rename(&local, &quarantine).map_err(|_| IO)?;
        team::directory(&quarantine)?;
        for name in ["opencode.exe", "recu.json"] {
            fs::remove_file(quarantine.join(name)).map_err(|_| IO)?
        }
        fs::remove_dir(quarantine).map_err(|_| IO)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn component_rejects_forged_receipt_and_keeps_bundled_and_unrelated_files() {
        let root = std::env::temp_dir().join(team::guid().unwrap());
        let c = Component::fixture(root.join("user"), root.join("pack"));
        let ok = || Ok(());
        assert!(c.enable(true, || Err("interdit")).is_err());
        assert!(!c.root.exists());
        team::make_local(&c.bundle).unwrap();
        let exe = c.bundle.join("opencode.exe");
        fs::write(&exe, b"simulated").unwrap();
        let receipt = json!({"Version":VERSION,"Archive":ARCHIVE,"Bytes":9,"Sha256":EXECUTABLE});
        fs::write(c.bundle.join("recu.json"), receipt.to_string()).unwrap();
        assert_eq!(c.inspect().unwrap(), (true, true, true));
        c.remove(ok).unwrap();
        assert!(exe.exists());
        assert_eq!(c.inspect().unwrap(), (true, false, true));
        assert_eq!(c.enable(true, ok).unwrap_err(), CHANGED);
        let local = c.component();
        team::make_local(&local).unwrap();
        for name in ["opencode.exe", "recu.json"] {
            fs::copy(c.bundle.join(name), local.join(name)).unwrap();
        }
        fs::write(local.join("notice"), b"keep").unwrap();
        assert_eq!(c.remove(ok).unwrap_err(), UNKNOWN);
        assert!(local.join("notice").exists());
        let bad = root.join("invalide.zip");
        fs::write(&bad, b"test").unwrap();
        assert!(c.import(&bad, ok).is_err());
        assert_eq!(c.inspect().unwrap(), (true, false, false));
        fs::remove_dir_all(&root).unwrap();
    }
}
