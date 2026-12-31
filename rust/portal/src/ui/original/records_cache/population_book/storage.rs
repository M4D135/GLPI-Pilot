//! One protected inventory per Windows user. No lock is held across a native
//! dialog. Check the original ciphertext again immediately before publication.
use super::*;
use crate::workspace;
const NAME: &str = "site-populations-v1";
const CONFLICT: &str = "L’inventaire a changé dans une autre fenêtre. Actualisez cet écran.";
pub(super) struct Snapshot<'a> {
    root: &'a Path,
    bytes: Option<Vec<u8>>,
}
fn load(root: &Path) -> Local<Option<Vec<u8>>> {
    let path = root.join(NAME);
    if path.try_exists().map_err(|_| team::IO)? {
        team::read(&path, MAX * 2).map(Some)
    } else {
        Ok(None)
    }
}
impl<'a> Snapshot<'a> {
    pub(super) fn open(root: &'a Path) -> Local<Self> {
        team::make_local(root)?;
        team::directory(root)?;
        Ok(Self {
            root,
            bytes: load(root)?,
        })
    }
    pub(super) fn read(&self) -> Local<Vec<Population>> {
        let Some(data) = &self.bytes else {
            return Ok(Vec::new());
        };
        let (name, version, rows): (String, u8, Vec<Population>) = workspace::unseal(data)?;
        if name != NAME || version != 1 {
            return Err(BAD);
        }
        document::validate(&rows, &mut None).map_err(|_| BAD)?;
        document::write(&rows)?;
        Ok(rows)
    }
    pub(super) fn persist(self, rows: &[Population], guard: impl Fn() -> Local<()>) -> Local<()> {
        guard()?;
        let bytes = workspace::sealed(&(NAME, 1u8, rows))?;
        if bytes.len() > MAX * 2 {
            return Err(LARGE);
        }
        let _lock = team::exclusive(&self.root.join("site-populations.lock"))?;
        team::write_checked(&self.root.join(NAME), &bytes, self.bytes.is_some(), || {
            if load(self.root)? != self.bytes {
                return Err(CONFLICT);
            }
            guard()
        })
    }
}
