//! Distribution lookup and sites-v1 transfer. Installation is never invoked.
//! A checksum binds bytes to the selected manifest, not to a trusted publisher.
// The original client now reviews the full CitySettings beside the editor.
// Keep the flat atlas bridge as a regression fixture for the alternate tools.
#[cfg(test)]
pub(crate) mod portal;
pub(crate) mod sites;
use super::*;
use base64::{Engine, engine::general_purpose::STANDARD};
use sha2::{Digest, Sha256};
use std::{
    fs,
    os::windows::fs::MetadataExt,
    path::PathBuf,
    time::{Duration, Instant},
};
const FILE: &str = "GLPI-Pilot-Sites-v1.csv";
const SUM: &str = "GLPI-Pilot-Sites.sha256";
const LIST: &str = "~glpi-list-v1:";
const TEXT: &str = "~glpi-text-v1:";
const INVALID: &str = "Inventaire invalide, en double ou incomplet.";
const MISMATCH: &str = "Le contenu ou l’empreinte a changé. Reprenez la comparaison.";
const INCOMPATIBLE: &str = "Correctif v1 incompatible. Aucune modification du référentiel.";
fn digest(bytes: &[u8]) -> String {
    format!("{:x}", Sha256::digest(bytes))
}
pub(crate) fn valid_source(path: &Path) -> Result<()> {
    use std::path::{Component, Prefix};
    let text = path.to_str().ok_or(INVALID)?;
    if !path.is_absolute()
        || text.encode_utf16().count() > 3000
        || text.chars().any(|c| c.is_control())
        || text.contains("://")
        || path.components().any(|c| match c {
            Component::Prefix(p) => !matches!(p.kind(), Prefix::Disk(_) | Prefix::UNC(_, _)),
            Component::ParentDir => true,
            Component::Normal(n) => n.to_string_lossy().contains(':'),
            _ => false,
        })
    {
        return Err("Choisissez un dossier Windows absolu sans flux secondaire ni remontée.");
    }
    Ok(())
}
fn manifest(folder: &Path, filename: &str) -> Result<BTreeMap<String, String>> {
    valid_source(folder)?;
    team::directory(folder)?;
    let bytes = team::read(&folder.join(filename), 1024 * 1024)?;
    inventory(std::str::from_utf8(&bytes).map_err(|_| INVALID)?)
}
// Archive entries and manifests must agree on every Windows name restriction.
pub(crate) fn relative(name: &str) -> Result<()> {
    if name.is_empty()
        || name.starts_with('/')
        || name.encode_utf16().count() > 240
        || name
            .chars()
            .any(|c| c.is_control() || "\\<>:\"|?*".contains(c))
    {
        return Err("Chemin d’archive non portable ou dangereux.");
    }
    for part in name.split('/') {
        let stem = part
            .split('.')
            .next()
            .unwrap_or_default()
            .trim_end()
            .to_uppercase();
        if part.is_empty()
            || part.ends_with(['.', ' '])
            || matches!(
                stem.as_str(),
                "CON" | "PRN" | "NUL" | "AUX" | "CONIN$" | "CONOUT$"
            )
            || stem
                .strip_prefix("COM")
                .or_else(|| stem.strip_prefix("LPT"))
                .is_some_and(|s| s.chars().count() == 1 && "0123456789¹²³".contains(s))
        {
            return Err("Le chemin d’archive contient une traversée ou un nom Windows réservé.");
        }
    }
    Ok(())
}
pub(crate) fn inventory(document: &str) -> Result<BTreeMap<String, String>> {
    const LINE: &str = "Une ligne de l’inventaire SHA-256 est invalide.";
    let mut entries = BTreeMap::new();
    let mut unique = BTreeSet::new();
    for line in document
        .trim_start_matches('\u{feff}')
        .lines()
        .filter(|s| !s.is_empty())
    {
        let (hash, name) = line.split_once("  ").ok_or(LINE)?;
        if hash.len() != 64 || name.is_empty() || !hash.bytes().all(|c| c.is_ascii_hexdigit()) {
            return Err(LINE);
        }
        relative(name)?;
        if !unique.insert(name.to_uppercase()) || unique.len() > 50000 {
            return Err("L’inventaire SHA-256 contient des doublons ou trop de fichiers.");
        }
        entries.insert(name.into(), hash.to_ascii_lowercase());
    }
    Ok(entries)
}
pub(crate) fn publications(folder: &Path) -> Result<BTreeMap<String, String>> {
    manifest(folder, "SHA256SUMS.txt")
}
#[derive(Debug, PartialEq, Eq)]
pub(crate) struct Offer {
    pub(crate) name: String,
    pub(crate) version: String,
    pub(crate) bytes: u64,
    pub(crate) hash: String,
}
pub(crate) fn find(folder: &Path, edition: &str) -> Result<Offer> {
    if !matches!(edition, "PROD" | "PROD-LIGHT" | "correctif") {
        return Err("Précisez PROD, PROD-LIGHT ou correctif.");
    }
    for_edition(folder, edition, &publications(folder)?)
}
pub(crate) fn for_edition(
    folder: &Path,
    edition: &str,
    entries: &BTreeMap<String, String>,
) -> Result<Offer> {
    valid_source(folder)?;
    team::directory(folder)?;
    let pattern = match edition {
        "PROD" | "PROD-LIGHT" => {
            format!(r"^GLPI-Pilot_([0-9]+\.[0-9]+\.[0-9]+)_{edition}_Windows-x64\.zip$")
        }
        "correctif" => {
            r"^GLPI-Pilot_[0-9]+\.[0-9]+\.[0-9]+-vers-([0-9]+\.[0-9]+\.[0-9]+)_Windows-x64\.zip$"
                .to_owned()
        }
        _ => return Err("Précisez PROD, PROD-LIGHT ou correctif."),
    };
    let re = regex::Regex::new(&pattern).map_err(|_| INVALID)?;
    let mut choices = vec![];
    for (name, hash) in entries {
        if let Some(captures) = re.captures(name) {
            let v = captures[1]
                .split('.')
                .map(|s| s.parse::<i32>().map_err(|_| INVALID))
                .collect::<Result<Vec<_>>>()?;
            choices.push((v, name.clone(), hash.clone()));
        }
    }
    choices.sort();
    let (version, name, hash) = choices
        .pop()
        .ok_or("Aucune publication pour cette édition.")?;
    if choices.last().is_some_and(|c| c.0 == version) {
        return Err("Plusieurs publications annoncent la même version.");
    }
    const MISSING: &str = "Le pack annoncé est absent, incomplet ou dépasse la taille autorisée.";
    let m = folder.join(&name).symlink_metadata().map_err(|_| MISSING)?;
    if !m.is_file() || m.file_attributes() & 0x400 != 0 || !(1..=4u64 << 30).contains(&m.len()) {
        return Err(MISSING);
    }
    Ok(Offer {
        name,
        version: version
            .iter()
            .map(i32::to_string)
            .collect::<Vec<_>>()
            .join("."),
        bytes: m.len(),
        hash,
    })
}
fn load(folder: &Path) -> Result<(String, Vec<u8>)> {
    let entries = manifest(folder, SUM)?;
    let hash = entries
        .get(FILE)
        .filter(|_| entries.len() == 1)
        .ok_or(INVALID)?;
    let bytes = team::read(&folder.join(FILE), LIMIT)?;
    if bytes.is_empty() || digest(&bytes) != *hash {
        return Err(MISMATCH);
    }
    Ok((hash.clone(), bytes))
}
fn encode(s: &str) -> String {
    static SPECIAL: std::sync::LazyLock<regex::Regex> =
        std::sync::LazyLock::new(|| regex::Regex::new(r"^[\s\p{Cc}\p{Cf}]*[=+@-]").unwrap());
    if s.starts_with(['\'', '\t', '\r', '\n'])
        || s.starts_with(TEXT)
        || s.starts_with(LIST)
        || SPECIAL.is_match(s)
    {
        format!("{TEXT}{}", STANDARD.encode(s.as_bytes()))
    } else {
        s.into()
    }
}
fn decode_list(s: &str) -> Result<String> {
    let value = s.strip_prefix(LIST).ok_or(INCOMPATIBLE)?;
    let data = STANDARD.decode(value).map_err(|_| INCOMPATIBLE)?;
    let list: Vec<String> = serde_json::from_slice(&data).map_err(|_| INCOMPATIBLE)?;
    if STANDARD.encode(&data) != value
        || list
            .iter()
            .any(|t| t.trim() != t || t.is_empty() || t.contains(['|', ';']))
    {
        return Err(INCOMPATIBLE);
    }
    Ok(list.join(" | "))
}
impl Catalog {
    fn patch_export(&self) -> Result<Vec<u8>> {
        self.validate()?;
        if self.0.is_empty() {
            return Err("Aucune référence à exporter.");
        }
        let mut out = String::from("\u{feff}");
        crate::history::csv_row(&mut out, &HEADERS)?;
        for row in &self.0 {
            let mut cells: Vec<_> = row.iter().map(|s| encode(s)).collect();
            for j in [4, 12, 18] {
                let data = serde_json::to_vec(&terms(&row[j]).collect::<Vec<_>>())
                    .map_err(|_| INCOMPATIBLE)?;
                cells[j] = format!("{LIST}{}", STANDARD.encode(data));
            }
            crate::history::csv_row(
                &mut out,
                &cells.iter().map(String::as_str).collect::<Vec<_>>(),
            )?;
            if out.len() > LIMIT {
                return Err(INCOMPATIBLE);
            }
        }
        Ok(out.into_bytes())
    }
    fn patch_read(&self, bytes: &[u8]) -> Result<(Self, Vec<Change>)> {
        if bytes.len() > LIMIT {
            return Err(INCOMPATIBLE);
        }
        let mut rows = csv(std::str::from_utf8(bytes)
            .map_err(|_| INCOMPATIBLE)?
            .trim_start_matches('\u{feff}'))?;
        if rows.len() < 2 || rows[0] != HEADERS {
            return Err(INCOMPATIBLE);
        }
        for row in &mut rows[1..] {
            if row.len() != HEADERS.len()
                || !TYPES.contains(&row[0].as_str())
                || row.iter().any(|v| v.trim() != v)
            {
                return Err(INCOMPATIBLE);
            }
            guid(&row[1])?;
            for j in [4, 12, 18] {
                row[j] = decode_list(&row[j])?
            }
        }
        self.merge_rows(&rows)
    }
}
fn export_folder(folder: &Path) -> Result<()> {
    valid_source(folder)?;
    if !matches!(folder.components().next(),Some(std::path::Component::Prefix(p)) if matches!(p.kind(),std::path::Prefix::Disk(_)))
    {
        return Err("Utilisez un dossier local de préparation.");
    }
    let mut root: Vec<u16> = folder.to_string_lossy()[..2].encode_utf16().collect();
    root.extend([b'\\' as u16, 0]);
    if unsafe { windows_sys::Win32::Storage::FileSystem::GetDriveTypeW(root.as_ptr()) } != 3 {
        return Err("Utilisez un disque local fixe pour la préparation.");
    }
    team::directory(folder)
}
fn export_local(folder: &Path, book: &Catalog) -> Result<PathBuf> {
    export_folder(folder)?;
    let body = book.patch_export()?;
    let hash = digest(&body);
    let path = folder.join(format!("GLPI-Pilot-Sites-{}", team::guid()?));
    fs::create_dir(&path).map_err(|_| team::IO)?;

    team::write(&path.join(FILE), &body, false)?;
    team::write(
        &path.join(SUM),
        format!("{hash}  {FILE}\n").as_bytes(),
        false,
    )?;
    let (_, read) = load(&path)?;
    if read != body || Catalog::default().patch_read(&read)?.0.0 != book.0 {
        return Err(INCOMPATIBLE);
    }
    Ok(path)
}
pub(super) struct Patch {
    code: String,
    folder: PathBuf,
    created: Instant,
    hash: String,
    book: Catalog,
    changes: Vec<Change>,
    details: Vec<String>,
}
impl Patch {
    fn compare(folder: &Path, base: &Catalog) -> Result<Self> {
        let (hash, bytes) = load(folder)?;
        let (book, changes) = base.patch_read(&bytes)?;
        let mut details = vec![];
        let before = base.rows();
        let after = book.rows();
        for change in &changes {
            let id = format!("{}:{}", PREFIX[kind(&change[1])?], change[2]);
            let current = after.get(&id).ok_or(BAD)?;
            let previous = before.get(&id);
            let mut fields = vec![];
            for (i, key) in HEADERS.iter().enumerate() {
                let old = previous.map(|r| r[i].as_str()).unwrap_or_default();
                if old != current[i] {
                    fields.push(format!("{key} • {old} → {}", current[i]))
                }
            }
            details.push(format!(
                "{} • {} • {}\r\n{}",
                change[0],
                id,
                current[3],
                fields.join("\r\n")
            ))
        }
        Ok(Self {
            code: token()?,
            folder: folder.into(),
            created: Instant::now(),
            hash,
            book,
            changes,
            details,
        })
    }
    fn valid(&self, folder: &Path) -> Result<()> {
        if self.created.elapsed() > Duration::from_secs(1800) || folder != self.folder {
            return Err(STALE);
        }
        Ok(())
    }
    fn render(&self, n: &str) -> Result<String> {
        let count = |s: &str| self.changes.iter().filter(|r| r[0] == s).count();
        Ok(format!(
            "Code • {} • validité 30 min\r\nSHA-256 • {}\r\n{} ajouts • {} modifications • {} identiques\r\n{}",
            self.code,
            self.hash,
            count("Ajout"),
            count("Modification"),
            count("Identique"),
            page(n, &self.details)?
        ))
    }
}

impl Draft {
    pub(super) fn distribution(
        &mut self,
        action: usize,
        text: &str,
        store: &mut Store,
        role: fn() -> Role,
        approve: &dyn Fn(&str) -> Result<()>,
    ) -> Result<String> {
        require(role(), true)?;
        let source = store.distribution(role())?;
        if action == 31 {
            let path = Path::new(text);
            if !text.is_empty() {
                valid_source(path)?;
            }
            approve(&format!(
                "Enregistrer le dossier de diffusion de ce site ?\n{}\nAucun téléchargement.",
                if text.is_empty() {
                    "Détacher la source"
                } else {
                    text
                }
            ))?;
            store.set_distribution(role(), path)?;
            self.patch = None;
            return Ok("Réglage enregistré sur ce poste. Les recherches restent manuelles.".into());
        }
        if action != 33 && source.as_os_str().is_empty() {
            return Err("Choisissez puis enregistrez le dossier de diffusion.");
        }
        if action == 32 {
            approve(&format!(
                "Lire l’inventaire et les tailles du dossier {} pour l’édition {text} ?",
                source.display()
            ))?;
            let offer = find(&source, text)?;
            return Ok(format!(
                "Édition {text} • version {} • {} octets\r\n{}\r\nSHA-256 annoncé • {}\r\nLecture du manifeste uniquement. Archive non installée, signature et compatibilité non vérifiées.",
                offer.version, offer.bytes, offer.name, offer.hash
            ));
        }
        if self.book != self.base.catalog || self.import.is_some() {
            return Err(
                "Enregistrez ou abandonnez le brouillon en cours avant de traiter un correctif.",
            );
        }
        match action {
            33 => {
                approve(&format!(
                    "Préparer un sous-dossier local avec le référentiel enregistré et ses contacts ?\n{text}\nAucune publication."
                ))?;
                let path = export_local(Path::new(text), &self.book)?;
                Ok(format!(
                    "Référentiel préparé et relu • {} lignes\r\n{}",
                    self.book.0.len(),
                    path.display()
                ))
            }
            34 => {
                self.patch = None;
                approve(&format!(
                    "Lire et comparer le correctif des sites ?\n{}",
                    source.display()
                ))?;
                let patch = Patch::compare(&source, &self.book)?;
                patch.book.project(&self.base)?;
                let report = patch.render("")?;
                self.patch = Some(patch);
                Ok(report)
            }
            35 | 36 => {
                let patch = self.patch.as_ref().ok_or(STALE)?;
                patch.valid(&source)?;
                if action == 35 {
                    return patch.render(text);
                }
                if text != patch.code {
                    return Err(STALE);
                }
                let count = patch.changes.iter().filter(|c| c[0] != "Identique").count();
                if count == 0 {
                    self.patch = None;
                    return Ok("Référentiel identique. Aucune écriture.".into());
                }
                let next = patch.book.project(&self.base)?;
                approve(&format!(
                    "Appliquer {count} changement(s) au référentiel enregistré après sauvegarde ?\n{}\nSHA-256 • {}\nCode • {}",
                    source.display(),
                    patch.hash,
                    patch.code
                ))?;
                self.check(store)?;
                patch.valid(&store.distribution(role())?)?;
                let (hash, _) = load(&source)?;
                if hash != patch.hash {
                    return Err(MISMATCH);
                }
                patch.valid(&source)?;
                let backup = store.verified_backup_path(role())?;
                let name = backup
                    .file_name()
                    .and_then(|s| s.to_str())
                    .ok_or(team::IO)?;
                *store.edit() = next;
                if let Err(e) = store.save(role(), true) {
                    *store.edit() = self.base.clone();
                    return Err(e);
                }
                *self = Self::open(store);
                Ok(format!(
                    "Référentiel mis à jour • {count} changement(s)\r\nSauvegarde • {name}\r\nSHA-256 • {hash}"
                ))
            }
            _ => Err(BAD),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    pub(super) fn fixture() -> serde_json::Value {
        serde_json::from_str(include_str!("../../../../parity/patch.json")).unwrap()
    }
    pub(super) fn body(data: &serde_json::Value) -> Vec<u8> {
        STANDARD.decode(data["body"].as_str().unwrap()).unwrap()
    }
    pub(super) fn directory() -> PathBuf {
        let root = std::env::temp_dir().join(format!("glpi-offer-{}", team::guid().unwrap()));
        fs::create_dir(&root).unwrap();
        root
    }
    #[test]
    fn shared_edition_manifest_matches_reference_631() {
        let data = fixture();
        let root = directory();
        let csv = body(&data);
        for f in data["files"].as_array().unwrap() {
            fs::write(root.join(f.as_str().unwrap()), &csv).unwrap();
        }
        let groups = data["groups"].as_array().unwrap();
        assert_eq!(groups.len(), 9);
        for case in groups {
            fs::write(
                root.join("SHA256SUMS.txt"),
                case["listing"].as_str().unwrap(),
            )
            .unwrap();
            let found = find(&root, case["edition"].as_str().unwrap());
            if case["found"].is_null() {
                assert!(found.is_err(), "{case}");
            } else {
                let offer = found.unwrap();
                assert_eq!(case["found"], offer.name);
                assert_eq!(case["version"], offer.version);
                assert_eq!(csv.len() as u64, offer.bytes);
                assert_eq!(offer.hash, digest(&csv));
            }
        }
        fs::remove_dir_all(&root).unwrap();
    }
    #[test]
    fn patch_read_write_reference_631() {
        let data = fixture();
        let root = directory();
        let csv = body(&data);
        fs::write(root.join(FILE), &csv).unwrap();
        fs::write(root.join(SUM), data["manifest"].as_str().unwrap()).unwrap();
        let (hash, bytes) = load(&root).unwrap();
        assert_eq!(data["Name"], FILE);
        assert_eq!(data["Sha256"], hash);
        assert_eq!(data["Bytes"], bytes.len());
        let current = Catalog::default();
        let patch = Patch::compare(&root, &current).unwrap();
        assert_eq!(serde_json::json!(patch.book.0), data["rows"]);
        assert_eq!(patch.changes.len(), 3);
        assert!(patch.render("1").unwrap().contains("Contact •  → =FICTIF"));
        let out = export_local(&root, &patch.book).unwrap();
        let (_, exported) = load(&out).unwrap();
        assert!(!std::str::from_utf8(&exported).unwrap().contains("=FICTIF"));
        assert_eq!(current.patch_read(&exported).unwrap().0, patch.book);
        assert!(
            Patch::compare(&out, &patch.book)
                .unwrap()
                .changes
                .iter()
                .all(|c| c[0] == "Identique")
        );
        assert!(decode_list("A | B").is_err());
        assert!(decode_list(&format!("{LIST}{}", STANDARD.encode(b"[\"A | B\"]"))).is_err());
        assert!(decode_list("~glpi-list-v1:!!!").is_err());
        if let Some(target) = std::env::var_os("GLPI_PATCH_FIXTURE_OUT") {
            let path = PathBuf::from(target);
            assert!(path.file_name().unwrap() == "patch-generated.csv" && path.is_absolute());
            team::write(&path, &exported, false).unwrap();
        }
        fs::remove_dir_all(root).unwrap();
    }
    #[test]
    fn confirmation_stale_expiry_replacement_and_backup() {
        let data = fixture();
        let root = directory();
        let mut store = Store::open(&root, "fixture", Role::Admin).unwrap();
        let body = body(&data);
        fs::write(root.join(FILE), &body).unwrap();
        fs::write(root.join(SUM), data["manifest"].as_str().unwrap()).unwrap();
        assert!(store.set_distribution(Role::Tech, &root).is_err());
        assert!(store.distribution(Role::User).is_err());
        let mut draft = Draft::open(&store);
        let admin = || Role::Admin;
        let yes = |_: &str| Ok(());
        let run = |d: &mut Draft, s: &mut Store, a, t: &str| d.distribution(a, t, s, admin, &yes);
        run(&mut draft, &mut store, 31, root.to_str().unwrap()).unwrap();
        run(&mut draft, &mut store, 34, "").unwrap();
        let stale = draft.patch.as_ref().unwrap().code.clone();
        draft.patch.as_mut().unwrap().created -= Duration::from_secs(1801);
        assert!(run(&mut draft, &mut store, 36, &stale).is_err());
        run(&mut draft, &mut store, 34, "").unwrap();
        let key = draft.patch.as_ref().unwrap().code.clone();
        assert!(run(&mut draft, &mut store, 36, &stale).is_err());
        assert!(
            draft
                .distribution(36, &key, &mut store, admin, &|_| Err("annulé"))
                .is_err()
        );
        let mut different = body.clone();
        let i = different.iter().position(|&b| b == b'R').unwrap();
        different[i] = b'S';
        fs::write(root.join(FILE), &different).unwrap();
        assert!(run(&mut draft, &mut store, 36, &key).is_err());
        fs::write(root.join(SUM), format!("{}  {FILE}\n", digest(&different))).unwrap();
        assert!(run(&mut draft, &mut store, 36, &key).is_err());
        assert_eq!(store.revision(), 0);
        assert!(store.backups(Role::Admin).unwrap().is_empty());
        fs::write(root.join(FILE), &body).unwrap();
        fs::write(root.join(SUM), data["manifest"].as_str().unwrap()).unwrap();
        run(&mut draft, &mut store, 34, "").unwrap();
        let k = draft.patch.as_ref().unwrap().code.clone();
        assert!(
            draft
                .distribution(36, &k, &mut store, || Role::Tech, &yes)
                .is_err()
        );
        run(&mut draft, &mut store, 36, &k).unwrap();
        assert_eq!(store.revision(), 1);
        assert!(run(&mut draft, &mut store, 36, &k).is_err());
        assert_eq!(store.backups(Role::Admin).unwrap().len(), 1);
        drop(store);
        let store = Store::open(&root, "fixture", Role::Admin).unwrap();
        assert_eq!(store.distribution(Role::Admin).unwrap(), root);
        assert_eq!(serde_json::json!(store.atlas().catalog.0), data["rows"]);
        drop(store);
        fs::remove_dir_all(root).unwrap();
    }
}
