//! Single pinned release. Retain the private prefix across cancellation,
//! validate a range before appending, and authenticate all bytes again.
use super::*;
use std::io::{Read, Seek, SeekFrom, Write};
use std::os::windows::io::AsRawHandle;
use windows_sys::Win32::Storage::FileSystem::{
    BY_HANDLE_FILE_INFORMATION, GetFileInformationByHandle,
};

const INTERRUPTED: &str =
    "Téléchargement interrompu. Relancez l’installation pour reprendre la réception.";
const BAD_ARCHIVE: &str = "La taille ou l’empreinte SHA-256 du téléchargement est incorrecte.";
const OVER: &str = "Le téléchargement dépasse la plage publiée.";
const SPACE: &str = "Espace disque insuffisant pour le composant.";

impl Component {
    fn partial(&self) -> PathBuf {
        // Never consume an older client's in-progress transfer with its own lock.
        self.root.join(format!("opencode-{VERSION}.zip.partial"))
    }
    pub(super) fn discard_partial(&self, check: &impl Fn() -> Result<()>) -> Result<()> {
        let path = self.partial();
        if exists(&path)? {
            let file = private(&path)?;
            check()?;
            file.set_len(0).map_err(|_| IO)?;
        }
        Ok(())
    }
    pub(crate) fn receive<R: Read>(
        &self,
        check: impl Fn() -> Result<()>,
        capacity: impl FnOnce(&Path) -> Result<u64>,
        report: impl Fn(u64),
        cancelled: impl Fn() -> Result<()>,
        open: impl FnOnce(u64) -> Result<(R, bool)>,
    ) -> Result<()> {
        check()?;
        let _lock = self.lock()?;
        if exists(&self.component())? || self.inspect()?.0 {
            return Err(UNKNOWN);
        }
        if capacity(&self.root)? < (BYTES as u64) + (320 << 20) {
            return Err(SPACE);
        }
        check()?;
        let mut file = private(&self.partial())?;
        // UI session/profile changes signal the atomic cancellation flag. Check
        // it around every read and revalidate the role before any publication.
        let data = fetch(&mut file, BYTES, cancelled, report, open)?;
        check()?;
        if format!("{:x}", Sha256::digest(&data)) != ARCHIVE {
            check()?;
            file.set_len(0).map_err(|_| IO)?;
            return Err(BAD_ARCHIVE);
        }
        // Installation independently verifies the ZIP and the sole executable.
        self.install_locked(&data, check)?;
        // Do not unlink by name after the verified handle closes. An empty
        // reusable slot holds no package, including after a complete install.
        let _ = file.set_len(0);
        Ok(())
    }
}

// Only ever write to the single, fixed-name file under the pinned parent.
// An exclusive Windows handle prevents replacement, including via another name.
fn private(path: &Path) -> Result<File> {
    let file = team::exclusive(path)?;
    let mut info = BY_HANDLE_FILE_INFORMATION::default();
    // SAFETY: the owned file is open and info is fully writable.
    if !file.metadata().map_err(|_| IO)?.is_file()
        || unsafe { GetFileInformationByHandle(file.as_raw_handle(), &mut info) } == 0
        || info.nNumberOfLinks != 1
    {
        return Err(team::INVALID);
    }
    Ok(file)
}

fn fetch<R: Read>(
    file: &mut File,
    expected: usize,
    check: impl Fn() -> Result<()>,
    report: impl Fn(u64),
    open: impl FnOnce(u64) -> Result<(R, bool)>,
) -> Result<Vec<u8>> {
    check()?;
    let size = expected as u64;
    let mut offset = file.metadata().map_err(|_| IO)?.len();
    if offset > size {
        file.set_len(0).map_err(|_| IO)?;
        offset = 0;
    }
    report(offset);
    if offset < size {
        let (mut body, append) = open(offset)?;
        check()?;
        if !append && offset != 0 {
            file.set_len(0).map_err(|_| IO)?;
            offset = 0;
            report(0);
        }
        file.seek(SeekFrom::Start(offset)).map_err(|_| IO)?;
        let mut buffer = vec![0; 128 * 1024];
        let mut last = offset;
        loop {
            check()?;
            let n = body.read(&mut buffer);
            check()?;
            let n = n.map_err(|_| "Connexion interrompue. Le téléchargement reste reprenable.")?;
            if n == 0 {
                break;
            }
            if n as u64 > size - offset {
                return Err(OVER);
            }
            file.write_all(&buffer[..n]).map_err(|_| IO)?;
            offset += n as u64;
            if offset - last >= 4 * 1024 * 1024 || offset == size {
                report(offset);
                last = offset;
            }
        }
        file.sync_all().map_err(|_| IO)?;
        if offset != size {
            return Err(INTERRUPTED);
        }
    }
    check()?;
    file.rewind().map_err(|_| IO)?;
    let mut data = Vec::new();
    data.try_reserve_exact(expected).map_err(|_| IO)?;
    data.resize(expected, 0);
    file.read_exact(&mut data).map_err(|_| IO)?;
    Ok(data)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{cell::Cell, io::Cursor};

    struct Root(PathBuf);
    impl Root {
        fn new() -> Self {
            let path = std::env::temp_dir().join(format!("harnessdesk-{}", team::guid().unwrap()));
            fs::create_dir(&path).unwrap();
            Self(path)
        }
    }
    impl Drop for Root {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn harnessdesk_retains_prefix_and_restarts_only_on_full_response() {
        let root = Root::new();
        let path = root.0.join("partial");
        let ok = || Ok(());
        let none = |_| {};
        {
            let mut file = private(&path).unwrap();
            assert_eq!(
                fetch(&mut file, 6, ok, none, |n| {
                    assert_eq!(n, 0);
                    Ok((Cursor::new(b"abc"), false))
                }),
                Err(INTERRUPTED)
            );
        }
        assert_eq!(fs::read(&path).unwrap(), b"abc");
        let mut file = private(&path).unwrap();
        assert_eq!(
            fetch(&mut file, 6, ok, none, |n| {
                assert_eq!(n, 3);
                Err::<(Cursor<&[u8]>, bool), _>("plage invalide")
            }),
            Err("plage invalide")
        );
        let seen = Cell::new(0);
        assert_eq!(
            fetch(
                &mut file,
                6,
                ok,
                |n| seen.set(n),
                |n| {
                    assert_eq!(n, 3);
                    Ok((Cursor::new(b"def"), true))
                }
            )
            .unwrap(),
            b"abcdef"
        );
        assert_eq!(seen.get(), 6);
        assert_eq!(
            fetch::<Cursor<&[u8]>>(&mut file, 6, ok, none, |_| panic!("complete")).unwrap(),
            b"abcdef"
        );
        file.set_len(3).unwrap();
        assert_eq!(
            fetch(&mut file, 6, ok, none, |n| {
                assert_eq!(n, 3);
                Ok((Cursor::new(b"123456"), false))
            })
            .unwrap(),
            b"123456"
        );
        file.set_len(2).unwrap();
        assert_eq!(
            fetch(&mut file, 6, ok, none, |_| Ok((
                Cursor::new(b"34567"),
                true
            ))),
            Err(OVER)
        );
        assert_eq!(file.metadata().unwrap().len(), 2);
        let stopped = Cell::new(false);
        assert_eq!(
            fetch(
                &mut file,
                6,
                || if stopped.get() {
                    Err("annulé")
                } else {
                    Ok(())
                },
                none,
                |_| {
                    stopped.set(true);
                    Ok((Cursor::new(b"abcdef"), false))
                }
            ),
            Err("annulé")
        );
        assert_eq!(file.metadata().unwrap().len(), 2);
    }

    #[test]
    fn harnessdesk_local_space_hardlinks_and_lease_are_checked_before_a_transfer() {
        let root = Root::new();
        let c = Component::fixture(root.0.join("local"), root.0.join("pack"));
        let never = |_| -> Result<(Cursor<Vec<u8>>, bool)> { panic!("no connection") };
        let receive =
            |capacity: u64| c.receive(|| Ok(()), |_| Ok(capacity), |_| {}, || Ok(()), never);
        assert_eq!(receive(0), Err(SPACE));
        assert!(!c.partial().exists());
        let keep = root.0.join("keep");
        fs::write(&keep, b"other").unwrap();
        fs::hard_link(&keep, c.partial()).unwrap();
        assert_eq!(receive(u64::MAX), Err(team::INVALID));
        assert!(c.remove(|| Ok(())).is_err());
        assert_eq!(fs::read(keep).unwrap(), b"other");
        fs::remove_file(c.partial()).unwrap();
        fs::write(c.partial(), b"data").unwrap();
        {
            let _lease = c.lock().unwrap();
            assert!(receive(u64::MAX).is_err());
        }
        c.remove(|| Ok(())).unwrap();
        assert_eq!(fs::metadata(c.partial()).unwrap().len(), 0);
    }
}
