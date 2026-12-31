//! Sites v1 file boundary for the original settings window. The name comes
//! from the protocol, never from a manifest entry or from a message.
use super::*;

#[cfg(test)]
pub(crate) const FILE_NAME: &str = FILE;
#[cfg(test)]
pub(crate) const SUM_NAME: &str = SUM;
pub(crate) const MAX_BYTES: usize = LIMIT;
const WRONG: &str = "Le manifeste du patch doit désigner uniquement GLPI-Pilot-Sites-v1.csv.";
const SIZE: &str = "Le patch de sites est absent, vide ou dépasse 8 Mio.";
const COPY: &str = "La copie ne correspond pas à l’empreinte publiée sur le partage. Le fichier peut être incomplet ou modifié.";
const CELL: &str = "Le patch contient une cellule encodée GLPI Pilot v1 invalide. Régénérez-le avec le lanceur Admin.";
const BAD_LIST: &str = "Le patch contient une liste encodée GLPI Pilot v1 invalide. Régénérez-le avec le lanceur Admin.";
const MISSING_LIST: &str =
    "Le patch v1 doit conserver ses listes encodées. Régénérez-le avec le lanceur Admin.";
pub(crate) const LARGE: &str = "Le patch dépasse 8 Mio. Réduisez le référentiel diffusé.";

pub(crate) fn read(folder: &Path, expected: Option<(&str, usize)>) -> Result<(String, Vec<u8>)> {
    if folder.as_os_str().is_empty() {
        return Err(
            r"Choisissez un dossier absolu ou un partage réseau Windows accessible, par exemple \\serveur\diffusion\GLPI-Pilot.",
        );
    }
    valid_source(folder)?;
    team::directory(folder)?;
    if folder
        .join(SUM)
        .symlink_metadata()
        .is_ok_and(|m| m.len() > 1024 * 1024)
    {
        return Err("Le manifeste de diffusion dépasse 1 Mio.");
    }
    let entries = manifest(folder, SUM)?;
    let hash = entries
        .iter()
        .find(|(name, _)| name.eq_ignore_ascii_case(FILE))
        .filter(|_| entries.len() == 1)
        .map(|(_, hash)| hash)
        .ok_or(WRONG)?;
    let path = folder.join(FILE);
    let meta = path.symlink_metadata().map_err(|_| SIZE)?;
    if !meta.is_file()
        || meta.file_attributes() & 0x400 != 0
        || !(1..=LIMIT as u64).contains(&meta.len())
    {
        return Err(SIZE);
    }
    if expected.is_some_and(|(sha, n)| sha != hash.as_str() || n as u64 != meta.len()) {
        return Err("Le patch publié a changé. Rechargez son aperçu avant de l’appliquer.");
    }
    let body = team::read(&path, LIMIT)?;
    if meta.len() != body.len() as u64 || digest(&body) != *hash {
        return Err(COPY);
    }
    Ok((hash.clone(), body))
}
pub(crate) fn parse(bytes: &[u8]) -> Result<Vec<Vec<String>>> {
    if bytes.len() > LIMIT {
        return Err(SIZE);
    }
    let text = std::str::from_utf8(bytes).map_err(|_| INCOMPATIBLE)?;
    crate::atlas::csv_escaped(text.strip_prefix('\u{feff}').unwrap_or(text), CELL)
}
pub(crate) fn list(cell: &str) -> Result<Vec<String>> {
    let encoded = cell.strip_prefix(LIST).ok_or(MISSING_LIST)?;
    let data = STANDARD.decode(encoded).map_err(|_| BAD_LIST)?;
    if STANDARD.encode(&data) != encoded {
        return Err(BAD_LIST);
    }
    serde_json::from_slice::<Vec<String>>(&data).map_err(|_| BAD_LIST)
}
pub(crate) fn aliases(bytes: &[u8]) -> String {
    format!("{LIST}{}", STANDARD.encode(bytes))
}
pub(crate) fn field(text: &str) -> String {
    encode(text)
}

// Publish the pair together, under a random, local, brand new directory.
// No replacement, no edits to an approved share, no recursive cleanup.
pub(crate) fn stage(
    folder: &Path,
    body: &[u8],
    guard: impl Fn() -> Result<()>,
) -> Result<(PathBuf, String)> {
    guard()?;
    export_folder(folder)?;
    let _pins = crate::transfer::pin(folder)?;
    if body.len() > LIMIT {
        return Err(LARGE);
    }
    let hash = digest(body);
    let name = team::guid()?;
    let target = folder.join(format!(
        "GLPI-Pilot-Sites-{}-{}",
        chrono::DateTime::<chrono::Utc>::from(std::time::SystemTime::now()).format("%Y%m%d-%H%M%S"),
        &name[..8]
    ));
    let tmp = folder.join(format!(".sites-{name}.tmp"));
    guard()?;
    fs::create_dir(&tmp).map_err(|_| team::IO)?;
    let mut csv_written = false;
    let mut sum_written = false;
    let result = (|| {
        let pins = crate::transfer::pin(&tmp)?;
        team::write_checked(&tmp.join(FILE), body, false, &guard)?;
        csv_written = true;
        team::write_checked(
            &tmp.join(SUM),
            format!("{hash}  {FILE}\n").as_bytes(),
            false,
            &guard,
        )?;
        sum_written = true;
        let (_, readback) = read(&tmp, Some((&hash, body.len())))?;
        if readback != body {
            return Err(COPY);
        }
        guard()?;
        if target.try_exists().map_err(|_| team::IO)? {
            return Err(team::IO);
        }
        drop(pins);
        fs::rename(&tmp, &target).map_err(|_| team::IO)?;
        Ok((target, hash))
    })();
    if result.is_err() && team::directory(&tmp).is_ok() {
        if sum_written {
            let _ = fs::remove_file(tmp.join(SUM));
        }
        if csv_written {
            let _ = fs::remove_file(tmp.join(FILE));
        }
        let _ = fs::remove_dir(&tmp);
    }
    result
}
