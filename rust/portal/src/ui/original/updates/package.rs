// Inspect bytes only. No extraction, signature check, updater invocation or
// reusable authorization. Even a structurally complete pack cannot be installed.
use super::*;
use crate::atlas::draft::patch::{self, Offer};

const COUNT: &str = "Le nombre d’entrées de l’archive est invalide.";
const ADMIN: &str = "GLPI-Pilot-Admin.exe";
const PROVENANCE: &str = "La provenance du pack ne correspond pas au produit, à la plateforme, au commit ou à l’exécutable attendu.";
const META: &str = "Métadonnées de version absentes, ambiguës ou trop volumineuses.";
const MIX: &str =
    "Le pack copié ne correspond pas à la version et à l’édition annoncées sur le partage.";
const UNVERIFIED: &str = "Intégrité des fichiers contrôlée. La signature de l’éditeur et le remplacement du programme ne sont pas pris en charge. Aucun pack préparé.";
const NEED_CERT: &str = "La règle de confiance exige une signature vérifiée. Le contrôle Authenticode n’est pas disponible. Aucun pack préparé.";
const FILES: &[&str] = &[
    "wad/web/index.html",
    "wad/web/css/app.css",
    "wad/web/js/app.js",
    "wad/web/js/bridge.js",
    "wad/web/js/ui.js",
    "wad/licenses/WebView2-SDK-LICENSE.txt",
];
const RUNTIME: &[&str] = &[
    "wad/runtime/webview2/msedgewebview2.exe",
    "wad/runtime/webview2/msedge.dll",
    "wad/runtime/webview2/msedge_elf.dll",
    "wad/runtime/webview2/icudtl.dat",
    "wad/runtime/webview2/resources.pak",
    "wad/runtime/webview2/v8_context_snapshot.bin",
    "wad/runtime/webview2/Locales/en-US.pak",
    "wad/runtime/webview2/Locales/fr.pak",
    "wad/licenses/WebView2-FixedRuntime-LICENSE.html",
];
pub(super) fn version(input: &str) -> Local<Vec<u32>> {
    if input.len() > 40 {
        return Err(PROVENANCE);
    }
    let mut result = Vec::new();
    for field in input.split('.') {
        if result.len() == 4 || !field.bytes().all(|c| c.is_ascii_digit()) {
            return Err(PROVENANCE);
        }
        result.push(field.parse::<i32>().map_err(|_| PROVENANCE)? as u32);
    }
    if result.len() < 3 {
        return Err(PROVENANCE);
    }
    Ok(result)
}
fn runtime_version(s: &str) -> bool {
    version(s).is_ok_and(|v| v.len() == 4 && v[0] > 0)
}
fn webview(meta: &Value, files: &BTreeMap<String, String>) -> Local<()> {
    let light = meta["distribution"] == "PROD-LIGHT";
    if meta["ui"] != "webview2"
        || meta["webview2_loader"]
            != if light {
                "evergreen-installed"
            } else {
                "bundled-native-x64"
            }
        || !meta["webview2_sdk"].as_str().is_some_and(runtime_version)
    {
        return Err(
            "Le pack WebView doit déclarer son interface, le SDK et son chargeur : runtime fixe intégré ou runtime Windows installé pour le pack allégé.",
        );
    }
    let runtime = optional(meta, "webview2_runtime")?;
    let sha = optional(meta, "webview2_runtime_sha256")?;
    if light {
        if !runtime.is_empty() || !sha.is_empty() {
            return Err("Le pack allégé ne déclare aucun runtime fixe.");
        }
    } else if !runtime_version(runtime) || !hex(sha, 64) {
        return Err(
            "Le pack complet doit déclarer son runtime fixe et l’empreinte du CAB Microsoft.",
        );
    }
    if FILES.iter().any(|k| !files.contains_key(*k))
        || !light && RUNTIME.iter().any(|k| !files.contains_key(*k))
    {
        return Err(
            "Le pack WebView est incomplet : interface locale, runtime fixe ou licences absents.",
        );
    }
    if light
        && files
            .keys()
            .any(|k| k.to_ascii_lowercase().starts_with("wad/runtime/"))
    {
        return Err("Le pack allégé ne doit contenir aucun runtime intégré.");
    }
    Ok(())
}

pub(super) struct Audit {
    files: BTreeMap<String, String>,
    declared: BTreeMap<String, String>,
    meta: Value,
}
fn optional<'a>(meta: &'a Value, k: &str) -> Local<&'a str> {
    meta.get(k).map_or(Ok(""), |v| v.as_str().ok_or(PROVENANCE))
}
impl Audit {
    fn provenance(&self, commit: &str) -> Local<Vec<u32>> {
        let meta = &self.meta;
        let v = version(meta["version"].as_str().ok_or(PROVENANCE)?)?;
        let source = meta["source_commit"].as_str().ok_or(PROVENANCE)?;
        let hash = self.declared.get(CLIENT).ok_or(PROVENANCE)?;
        if meta["application"] != "GLPI Pilot"
            || meta["target"] != "win-x64"
            || meta["self_contained"] != true
            || !matches!(
                meta["distribution"].as_str(),
                Some("PROD" | "PROD-LIGHT" | "DEV")
            )
            || !hex(source, 40)
            || !commit.is_empty() && !source.eq_ignore_ascii_case(commit)
            || !meta["executable_sha256"]
                .as_str()
                .is_some_and(|s| hash.eq_ignore_ascii_case(s))
        {
            return Err(PROVENANCE);
        }
        let admin = optional(meta, "admin_executable_sha256")?;
        if self.files.contains_key(ADMIN) == admin.is_empty()
            || self.files.contains_key(ADMIN) != self.declared.contains_key(ADMIN)
            || self.declared.get(ADMIN).is_some_and(|h| h != admin)
        {
            return Err(
                "Le lanceur Admin ne correspond pas à l’inventaire et aux métadonnées du pack.",
            );
        }
        Ok(v)
    }
    fn integrity(&self) -> Local<()> {
        if self.files != self.declared {
            return Err(
                "L’inventaire et les fichiers du ZIP diffèrent. Les correctifs différentiels nécessitent le pack d’origine.",
            );
        }
        Ok(())
    }
    fn complete(&self, commit: &str) -> Local<()> {
        if !self
            .declared
            .contains_key("wad/.playwright/node/win32_x64/node.exe")
            || !self.declared.contains_key("wad/.playwright/package/cli.js")
        {
            return Err("Le pack est incomplet : pilote Windows manquant.");
        }
        let next = self.provenance(commit)?;
        if next[0] >= 3 {
            webview(&self.meta, &self.declared)?;
        }
        if next <= version(env!("CARGO_PKG_VERSION"))? {
            return Err(
                "Le pack doit être plus récent que la version installée. Le retour à une version conservée dispose de sa propre action.",
            );
        }
        self.integrity()
    }
    pub(super) fn refusal(&self, commit: &str, policy: &Policy) -> Local<Value> {
        self.complete(commit)?;
        policy.validate()?;
        Err(
            if policy.require_signature || !policy.trusted_publisher_sha256.is_empty() {
                NEED_CERT
            } else {
                UNVERIFIED
            },
        )
    }
    #[cfg(test)]
    pub(super) fn integrity_only(&self, commit: &str) -> Local<Value> {
        self.integrity()?;
        self.provenance(commit)?;
        Ok(
            json!({"version":self.meta["version"],"edition":self.meta["distribution"],"files":self.files.len()+1,"originProven":false}),
        )
    }
}

fn metadata(bytes: &[u8]) -> Local<Value> {
    bridge::configuration_document(
        std::str::from_utf8(bytes)
            .map_err(|_| META)?
            .trim_start_matches('\u{feff}'),
    )
    .filter(Value::is_object)
    .ok_or(META)
}

impl Selection {
    pub(super) fn audit(
        mut self,
        args: &Value,
        offer: Option<&Offer>,
        check: impl Fn() -> Local<()>,
    ) -> Local<Audit> {
        let (expected, commit) = desktop::refs(args)?;
        if !hex(expected, 64) || !commit.is_empty() && !hex(commit, 40) {
            return Err(desktop::FAILED_REF);
        }
        self.file.rewind().map_err(|_| INVALID)?;
        if !digest(&self.file, self.size, &check, None)?
            .0
            .eq_ignore_ascii_case(expected)
        {
            return Err(if offer.is_some() {
                "La copie ne correspond pas à l’empreinte publiée sur le partage. Le fichier peut être incomplet ou modifié."
            } else {
                "L’empreinte de l’archive ne correspond pas à la publication attendue. Aucun fichier n’a été installé."
            });
        }
        self.file.rewind().map_err(|_| INVALID)?;
        crate::library::bootstrap::bounded_directory(&mut self.file, 0, 55000)
            .map_err(|_| INVALID)?;
        let mut zip = zip::ZipArchive::new(self.file).map_err(|_| INVALID)?;
        if let Some(offer) = offer {
            let mut item = zip.by_name(VERSION).map_err(|_| META)?;
            let n = item.size();
            if n > 32768 {
                return Err(META);
            }
            let meta = metadata(&digest(&mut item, n, &check, Some(32768))?.1)?;
            let edition = if offer.name.contains("_PROD-LIGHT_") {
                "PROD-LIGHT"
            } else {
                "PROD"
            };
            if meta["application"] != "GLPI Pilot"
                || meta["target"] != "win-x64"
                || meta["distribution"] != edition
                || meta["version"] != offer.version
                || !meta["source_commit"].as_str().is_some_and(|s| hex(s, 40))
            {
                return Err(MIX);
            }
        }
        if !(3..=55000).contains(&zip.len()) {
            return Err(COUNT);
        }
        let mut paths = BTreeSet::new();
        let mut files = BTreeMap::new();
        let mut inventory = Vec::new();
        let mut info = Vec::new();
        let mut total = 0u64;
        for i in 0..zip.len() {
            check()?;
            let mut entry = zip.by_index(i).map_err(|_| INVALID)?;
            let path = entry.name().map_err(|_| INVALID)?;
            let dir = path.ends_with('/');
            let name = path.strip_suffix('/').unwrap_or(&path).to_owned();
            patch::relative(&name)?;
            if !paths.insert(name.to_uppercase()) {
                return Err("L’archive contient un chemin dupliqué ou ambigu pour Windows.");
            }
            let attributes = entry.external_attributes();
            let kind = (attributes >> 16) & 0xf000;
            if entry.is_symlink()
                || attributes & 0x400 != 0
                || !matches!(kind, 0 | 0x8000 | 0x4000)
                || kind == 0x4000 && !dir
                || kind == 0x8000 && dir
                || dir != entry.is_dir()
            {
                return Err(
                    "Les liens et entrées spéciales ou incohérentes ne sont pas acceptés dans une mise à jour.",
                );
            }
            if name
                .split('/')
                .next()
                .is_some_and(|n| n.eq_ignore_ascii_case("models"))
            {
                return Err(COMPLETE_PACK);
            }
            if dir {
                if name != "wad" && !name.starts_with("wad/") {
                    return Err("Le pack contient un dossier racine inattendu.");
                }
                continue;
            }
            if !entry.is_file()
                || !(matches!(name.as_str(), CLIENT | ADMIN) || name.starts_with("wad/"))
            {
                return Err(
                    "Le pack doit contenir les lanceurs GLPI-Pilot.exe, éventuellement GLPI-Pilot-Admin.exe, et wad à sa racine.",
                );
            }
            let len = entry.size();
            total = total.checked_add(len).ok_or(INVALID)?;
            if len > 1024 * 1024 * 1024
                || len > 1024 * 1024 && len / entry.compressed_size().max(1) > 250
                || total > 6 * 1024 * 1024 * 1024
            {
                return Err(
                    "La taille décompressée ou le ratio de compression dépasse la limite autorisée.",
                );
            }
            let limit = match name.as_str() {
                INVENTORY => Some(3 * 1024 * 1024),
                VERSION => Some(32768),
                _ => None,
            };
            let (hash, bytes) = digest(&mut entry, len, &check, limit)?;
            if name == INVENTORY {
                inventory = bytes;
                continue;
            }
            if name == VERSION {
                info = bytes
            }
            files.insert(name, hash);
            if files.len() >= 50000 {
                return Err(INVALID);
            }
        }
        if !files.contains_key(CLIENT)
            || !files.contains_key(VERSION)
            || !paths.contains(&INVENTORY.to_uppercase())
        {
            return Err("Le pack est incomplet : exécutable, inventaire ou provenance manquant.");
        }
        let declared = patch::inventory(std::str::from_utf8(&inventory).map_err(|_| INVALID)?)?;
        if !declared.contains_key(VERSION) {
            return Err(
                "Le contenu du ZIP ne correspond pas à son inventaire SHA-256 : wad/version.json",
            );
        }
        if !declared.contains_key(CLIENT) {
            return Err(
                "Le contenu du ZIP ne correspond pas à son inventaire SHA-256 : GLPI-Pilot.exe",
            );
        }
        if declared.contains_key(INVENTORY) || files.keys().any(|k| !declared.contains_key(k)) {
            return Err(INVALID);
        }
        let meta = metadata(&info)?;
        check()?;
        Ok(Audit {
            files,
            declared,
            meta,
        })
    }
    #[cfg(test)]
    pub(super) fn verify(self, args: &Value, check: impl Fn() -> Local<()>) -> Local<Value> {
        self.audit(args, None, check)?
            .integrity_only(desktop::refs(args)?.1)
    }
}
