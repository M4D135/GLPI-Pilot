//! Windows-user DPAPI plus an explicit binding to the verified account,
//! profile, entities, installation and the active search configuration.
//! Nothing under this directory is part of a library exchange.
use super::*;
use crate::{transfer, workspace};

const MAX: usize = 4096;
fn load(path: &Path, b: &Binding) -> Option<Observation> {
    let bytes = team::read(path, MAX).ok()?;
    let value: Observation = workspace::unseal(&bytes).ok()?;
    b.current(&value).then_some(value)
}
fn dir(root: &Path) -> std::path::PathBuf {
    root.join("ticket-totals-v1")
}
fn file(root: &Path, b: &Binding) -> std::path::PathBuf {
    dir(root).join(format!("{}.bin", hash(&b.key)))
}
pub(super) fn read(root: &Path, b: &Binding) -> Option<Observation> {
    if b.role == Role::User || !b.durable || b.account.is_empty() {
        return None;
    }
    let _pin = transfer::pin(&dir(root)).ok()?;
    load(&file(root, b), b)
}
pub(super) fn save(
    root: &Path,
    b: &Binding,
    obs: &Observation,
    verify: impl Fn() -> Local<()>,
) -> Local<()> {
    access(b.role)?;
    verify()?;
    if !b.durable || b.account.is_empty() || !b.current(obs) {
        return Err(CHANGED);
    }
    team::make_local(root)?;
    let _root = transfer::pin(root)?;
    let directory = dir(root);
    team::make_local(&directory)?;
    let _pin = transfer::pin(&directory)?;
    let _lock = team::exclusive(&directory.join("total.lock"))?;
    let path = file(root, b);
    let exists = path.try_exists().map_err(|_| FAILED)?;
    let current = load(&path, b);
    if current.as_ref().is_some_and(|o| o.at >= obs.at) {
        return verify();
    }
    let data = workspace::sealed(obs)?;
    if data.len() > MAX {
        return Err(FAILED);
    }
    team::write_checked(&path, &data, exists, || {
        verify()?;
        if load(&path, b) != current {
            return Err(CHANGED);
        }
        Ok(())
    })?;
    verify()?;
    if load(&path, b).as_ref() != Some(obs) {
        return Err(FAILED);
    }
    Ok(())
}
