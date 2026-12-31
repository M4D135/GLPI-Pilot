//! Read the same GPU markers as 6.3.1. Markers are not proof that a
//! library has been verified, loaded or used to generate a response.
use super::*;
use std::path::Path;
use windows_sys::Win32::UI::Shell::ShellExecuteW;
#[cfg(test)]
const CUDA: &str = "cuda-b13077";
const GRAPHICS: &str = "puce-graphique";
pub(super) const OPS: [&str; 8] = [
    "relais.cuda.install",
    "relais.cuda.cancel",
    "relais.cuda.enable",
    "relais.cuda.remove",
    "relais.graphics.status",
    "relais.graphics.use",
    "relais.cuda.licence",
    "relais.cuda.status",
];

fn marker(dir: &Path, name: &str, limit: usize) -> Option<Vec<u8>> {
    team::directory(dir).ok()?;
    team::read(&dir.join(name), limit).ok()
}
#[cfg(test)]
fn generation(raw: Option<&[u8]>) -> Option<String> {
    let b = raw?;
    if b.len() != 32 || !b.iter().all(u8::is_ascii_hexdigit) {
        return None;
    }
    std::str::from_utf8(b).ok().map(str::to_ascii_lowercase)
}
fn graphics(dir: &Path) -> &'static str {
    let b = marker(dir, GRAPHICS, 32).unwrap_or_default();
    match b.strip_prefix(&[0xef, 0xbb, 0xbf]).unwrap_or(&b) {
        b"toujours" => "toujours",
        b"jamais" => "jamais",
        _ => "auto",
    }
}
fn installed_graphics(base: &Path) -> bool {
    ["Relais", "wad/relais"]
        .iter()
        .any(|name| pack::regular(&base.join(name), "graphics/ggml-vulkan.dll"))
}
#[cfg(test)]
fn cuda(dir: &Path, app: &Path, bundle: bool) -> Value {
    let root = dir.join(CUDA);
    let bundled =
        bundle && team::directory(&app.join("wad/offline").join(CUDA).join("bin")).is_ok();
    let installed = bundled
        || generation(marker(&root, "installation", 32).as_deref())
            .is_some_and(|id| team::directory(&root.join(id).join("bin")).is_ok());
    let preference = marker(&root, "CUDA0", 5).as_deref() == Some(b"CUDA0");
    let removable = team::directory(&root).is_ok()
        && std::fs::read_dir(&root).is_ok_and(|mut entries| {
            entries.any(|e| e.is_ok_and(|e| !e.file_name().to_string_lossy().ends_with(".lock")))
        });
    // The legacy tree is inspected only by the 6.3.1 compatibility fixture.
    json!({"available":false,"installed":installed,"bundled":bundled,"enabled":false,
 "preferenceOn":preference,"removable":removable,"downloading":false,
 "last":"Aucun moteur CUDA chargé par ce client.","message":"Inventaire local uniquement."})
}
fn save(dir: &Path, choice: &str, check: impl FnOnce() -> Local<()>) -> Local<()> {
    if !matches!(choice, "auto" | "toujours" | "jamais") {
        return Err("Choix inconnu pour la puce graphique.");
    }
    team::make_local(dir)?;
    let path = dir.join(GRAPHICS);
    let old = path
        .try_exists()
        .map_err(|_| team::IO)?
        .then(|| team::read(&path, 32))
        .transpose()?;
    // Explicit 'auto' masks an inherited 6.3.1 preference without erasing it.
    team::write_checked(&path, choice.as_bytes(), old.is_some(), || {
        check()?;
        if old
            != path
                .try_exists()
                .map_err(|_| team::IO)?
                .then(|| team::read(&path, 32))
                .transpose()?
        {
            return Err("Le choix a changé. Relisez le réglage.");
        }
        Ok(())
    })
}
pub(super) fn graphics_request(
    role: Role,
    op: &str,
    args: &Value,
    dir: &Path,
    previous: &Path,
    available: bool,
    guard: impl Fn() -> Local<()>,
) -> Local<Value> {
    opencode::access(role)?;
    guard()?;
    match op {
        "relais.graphics.use" => {
            let choice = match &args["use"] {
                Value::Null => "",
                Value::String(s) if s.encode_utf16().count() <= 16 => s.as_str(),
                _ => return Err("Champ texte invalide : use"),
            };
            // 6.4 remembers the selection even when the optional driver is absent.
            save(dir, choice, &guard)?;
        }
        "relais.graphics.status" => {}
        _ => return Err(UNAVAILABLE),
    }
    guard()?;
    let choice = if marker(dir, GRAPHICS, 32).is_some() {
        graphics(dir)
    } else {
        graphics(previous)
    };
    // Keep an explicit CPU indication when the card is visible. A DLL and a
    // preference do not mean this client actually generated an answer on Vulkan.
    let cause = if available {
        "Préférence mémorisée. Ce client utilise le processeur."
    } else {
        ""
    };
    Ok(json!({"available":available,"use":choice,"active":false,"cause":cause}))
}
const URL: &str = "https://docs.nvidia.com/cuda/eula/index.html";
const QUESTION: &str = "Ouvrir la licence NVIDIA CUDA dans le navigateur par défaut ?";
fn licence(
    guard: impl Fn() -> bool,
    consent: impl FnOnce() -> bool,
    open: impl FnOnce(&str) -> isize,
) -> Local<Value> {
    if !guard() {
        return Err(PROFILE);
    }
    if !consent() {
        return Ok(json!({"opened":false}));
    }
    if !guard() {
        return Err(PROFILE);
    }
    if open(URL) <= 32 {
        return Err("Impossible d’ouvrir la licence NVIDIA.");
    }
    Ok(json!({"opened":true}))
}
fn external(win: &Window, url: &str) -> isize {
    let address = wide(url);
    // SAFETY: the owner window and NUL-terminated static target outlive this call.
    unsafe {
        ShellExecuteW(
            win.hwnd,
            w!("open"),
            address.as_ptr(),
            null(),
            null(),
            SW_SHOWNORMAL,
        ) as isize
    }
}
pub(in crate::ui) fn notices(win: &Window, guard: impl Fn() -> bool) -> Local<()> {
    let version = policy::generation();
    let result = licence(
        || guard() && version == policy::generation(),
        || win.confirm(QUESTION),
        |url| external(win, url),
    )?;
    win.status(if result["opened"] == true {
        "Licence ouverte dans le navigateur."
    } else {
        "Ouverture annulée."
    });
    Ok(())
}
impl Host {
    pub(super) fn accelerator(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
    ) -> Local<Value> {
        let graphics_op = op.starts_with("relais.graphics.");
        if graphics_op {
            opencode::access(self.profile.active())?;
        }
        let epoch = policy::generation();
        let isolated =
            self.check || self.demo.is_some() || (graphics_op && self.records_cache.testing());
        if !isolated && op.starts_with("relais.cuda.") && op != "relais.cuda.licence" {
            return self.cuda_action(win, web, id, op, args);
        }
        let guard = || {
            if isolated
                || epoch != policy::generation()
                || policy::blocked()
                || policy::profile() != self.profile
                || self.profile.active() == Role::User
                || web.local_source().is_none()
            {
                Err(PROFILE)
            } else {
                Ok(())
            }
        };
        if op == "relais.cuda.licence" {
            let version = policy::generation();
            return licence(
                || guard().is_ok() && version == policy::generation(),
                || web.confirming(id, || win.confirm(QUESTION)),
                |url| external(win, url),
            );
        }
        if isolated {
            return Ok(if op == "relais.cuda.status" {
                json!({"available":false,"installed":false,"bundled":false,"enabled":false,"removable":false,"downloading":false,"message":"","last":""})
            } else if op == "relais.graphics.status" {
                json!({"available":false,"use":"auto","active":false,"cause":""})
            } else if graphics_op {
                return Err(opencode::LOCKED);
            } else {
                return Err(PROFILE);
            });
        }
        guard()?;
        let local = work::local(false)?;
        let previous = local.parent().ok_or(team::IO)?.join("Relais");
        let base = pack::root()?;

        let available = installed_graphics(&base);
        let dir = local.join("Relais");
        graphics_request(
            self.profile.active(),
            op,
            args,
            &dir,
            &previous,
            available,
            guard,
        )
    }
}
#[cfg(test)]
mod tests {
    #[test]
    fn exact_target_and_response_no_browser_in_test() {
        let v: Value =
            serde_json::from_str(include_str!("../../../../parity/licence.json")).unwrap();
        let launch = |url: &str| {
            assert_eq!(url, v["url"]);
            33
        };
        assert_eq!(licence(|| true, || true, launch).unwrap(), v["reply"]);
        assert_eq!(
            licence(|| true, || false, |_| panic!()).unwrap()["opened"],
            false
        );
        assert!(licence(|| true, || true, |_| 32).is_err());
        let current = std::cell::Cell::new(true);
        assert_eq!(
            licence(
                || current.get(),
                || {
                    current.set(false);
                    true
                },
                |_| panic!()
            ),
            Err(PROFILE)
        );
        assert_eq!(licence(|| false, || panic!(), |_| panic!()), Err(PROFILE));
    }
    use super::*;
    use std::fs;
    struct Fixture(std::path::PathBuf);
    impl Fixture {
        fn new() -> Self {
            let dir =
                std::env::temp_dir().join(format!("glpi-accelerator-{}", team::guid().unwrap()));
            fs::create_dir(&dir).unwrap();
            Self(dir)
        }
    }
    impl Drop for Fixture {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }
    #[test]
    fn markers_follow_631_but_never_turn_a_preference_into_gpu_activity() {
        let fixture = Fixture::new();
        let app = &fixture.0;
        let dir = app.join("Relais");
        let root = dir.join(CUDA);
        fs::create_dir_all(&root).unwrap();
        fs::write(root.join("ignored.lock"), "").unwrap();
        let mut actual = vec![];
        let mut sample = |stage: &str| {
            let r = cuda(&dir, app, false);
            assert_eq!(r["enabled"], false);
            actual.push(json!({"stage":stage,"use":graphics(&dir),"installed":r["installed"],"enabled":r["preferenceOn"],"removable":r["removable"],"bundled":r["bundled"]}))
        };
        sample("empty");
        let id = "ABCDEF0123456789ABCDEF0123456789";
        fs::write(dir.join(GRAPHICS), "toujours").unwrap();
        fs::write(root.join("installation"), id).unwrap();
        fs::write(root.join("CUDA0"), "CUDA0").unwrap();
        sample("choice");
        fs::create_dir_all(root.join(id.to_ascii_lowercase()).join("bin")).unwrap();
        fs::write(dir.join(GRAPHICS), "jamais").unwrap();
        sample("installed");
        fs::write(root.join("installation"), format!("{id}\n")).unwrap();
        fs::write(root.join("CUDA0"), "CUDA0\n").unwrap();
        fs::write(dir.join(GRAPHICS), "toujours\n").unwrap();
        sample("invalid");
        fs::write(root.join("installation"), "Z".repeat(32)).unwrap();
        sample("not-guid");
        let reference: Value =
            serde_json::from_str(include_str!("../../../../parity/acceleration.json")).unwrap();
        assert_eq!(Value::Array(actual), reference);
        fs::create_dir_all(app.join("wad/offline").join(CUDA).join("bin")).unwrap();
        assert_eq!(cuda(&dir, app, true)["bundled"], true);
    }
    #[test]
    fn graphics_choice_is_atomic_and_uses_a_private_override() {
        let fixture = Fixture::new();
        let base = &fixture.0;
        let dir = base.join("espaces/Relais");
        assert!(!installed_graphics(base));
        fs::create_dir_all(base.join("wad/relais/graphics")).unwrap();
        fs::write(base.join("wad/relais/graphics/ggml-vulkan.dll"), "fixture").unwrap();
        assert!(installed_graphics(base));
        assert!(save(&dir, "jamais\n", || Ok(())).is_err());
        save(&dir, "toujours", || Ok(())).unwrap();
        assert!(save(&dir, "jamais", || Err(PROFILE)).is_err());
        assert_eq!(graphics(&dir), "toujours");
        save(&dir, "auto", || Ok(())).unwrap();
        assert_eq!(graphics(&dir), "auto");
    }
}
