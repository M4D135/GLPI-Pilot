//! Native file handles stay outside the WebView, expire with the current
//! source, and only a successful save replaces the table with a folder.
use super::*;
use crate::files::{Owner, STALE, Session};
use std::path::{Path, PathBuf};
use zeroize::Zeroizing;
mod paste;
#[cfg(test)]
mod tests;
pub(super) const OPS: &[&str] = &[
    "relais.files.load",
    "relais.files.preview",
    "relais.files.save",
    "relais.files.clear",
    "relais.files.folder",
    "relais.files.assist",
];
pub(super) fn access(role: Role) -> Local<()> {
    if role == Role::User {
        Err("Cette opération nécessite le profil Technicien ou Administrateur.")
    } else {
        Ok(())
    }
}
const BAD_TEXT: &str = "Collez du texte non vide de 16 777 216 caractères au maximum.";
const BAD_LOAD: &str = "Choisissez un fichier ou collez du texte.";
const TOO_BIG: &str = "Le fichier doit contenir des données et ne pas dépasser 16 Mio.";
const IO: &str = "L’opération locale a échoué. Vérifiez le format, la disponibilité du fichier et les droits du dossier.";
pub(super) struct Work {
    id: String,
    rev: u64,
    data: Session,
}
enum Dialog<'a> {
    Open,
    Paste,
    Save(&'a str),
    Reveal(&'a Path),
}
enum Input {
    File(PathBuf),
    Text(Zeroizing<String>),
    Shown,
}
fn pasted(owner: Owner, body: &str) -> Local<(Session, String)> {
    if body.trim().is_empty() || body.encode_utf16().count() > glpi_pilot::copies::LIMIT {
        return Err(BAD_TEXT);
    }
    Ok((Session::paste(owner, body)?, "Texte collé".into()))
}
fn loaded(owner: Owner, path: &Path) -> Local<(Session, String)> {
    let ext = path
        .extension()
        .and_then(|v| v.to_str())
        .unwrap_or_default()
        .to_ascii_lowercase();
    if !matches!(
        ext.as_str(),
        "xlsx" | "csv" | "tsv" | "txt" | "log" | "md" | "pdf" | "docx"
    ) {
        return Err("Choisissez un fichier XLSX, CSV, TSV, TXT, LOG, MD, PDF ou DOCX.");
    }
    crate::guides::validate(path)?;
    let size = path.symlink_metadata().map_err(|_| IO)?.len();
    if size == 0 || size > glpi_pilot::copies::LIMIT as u64 {
        return Err(TOO_BIG);
    }
    let name = path.file_name().and_then(|v| v.to_str()).ok_or(IO)?;
    Ok((Session::load(owner, path)?, name.to_string()))
}
fn text<'a>(a: &'a Value, k: &str, n: usize) -> Local<&'a str> {
    if a[k].is_null() {
        return Ok("");
    }
    a[k].as_str()
        .filter(|s| s.encode_utf16().count() <= n)
        .ok_or(match k {
            "token" => "Champ texte invalide : token",
            "source" => "Champ texte invalide : source",
            "text" => "Champ texte invalide : text",
            "question" => "Champ texte invalide : question",
            _ => "Champ texte invalide : id",
        })
}
fn request(
    slot: &mut Option<Work>,
    rev: u64,
    op: &str,
    a: &Value,
    current: impl Fn() -> Local<Owner>,
    dialog: impl FnOnce(Dialog<'_>) -> Local<Option<Input>>,
) -> Local<Value> {
    let owner = current()?;
    access(owner.role)?;
    if slot
        .as_ref()
        .is_some_and(|work| work.rev != rev || work.data.check(&owner).is_err())
    {
        *slot = None;
    }
    let verify = || {
        if current()? == owner {
            Ok(owner.clone())
        } else {
            Err(STALE)
        }
    };
    let cancelled = || Ok(json!({"cancelled":true}));
    if op == "relais.files.load" {
        let (data, name) = match text(a, "source", 16)? {
            "text" => pasted(owner.clone(), text(a, "text", glpi_pilot::copies::LIMIT)?)?,
            source @ ("pick" | "clipboard") => {
                let picked = dialog(if source == "pick" {
                    Dialog::Open
                } else {
                    Dialog::Paste
                })?;
                match picked {
                    None => return cancelled(),
                    Some(Input::File(path)) => loaded(verify()?, &path)?,
                    Some(Input::Text(body)) if source == "clipboard" => pasted(verify()?, &body)?,
                    _ => return Err(BAD_LOAD),
                }
            }
            _ => return Err(BAD_LOAD),
        };
        data.check(&verify()?)?;
        let id = team::guid()?;
        let info = data.original_info(&id, &name)?;
        *slot = Some(Work { id, rev, data });
        return Ok(info);
    }
    if op == "relais.files.clear" {
        let id = text(a, "id", 32)?;
        let cleared = slot.as_ref().is_some_and(|work| work.id == id);
        if cleared {
            *slot = None;
        }
        return Ok(json!({"cleared":cleared}));
    }
    if op == "relais.files.save" {
        if a["confirmed"] != true {
            return Err("Confirmez l’aperçu pour enregistrer une copie.");
        }
        let token = text(a, "token", 32)?;
        let work = slot.as_mut().ok_or(STALE)?;
        let format = work.data.format(token)?;
        let Some(Input::File(path)) = dialog(Dialog::Save(format))? else {
            return cancelled();
        };
        let name = path.file_name().and_then(|x| x.to_str()).ok_or(IO)?;
        work.data.save(&path, token, true, verify)?;
        return Ok(json!({"saved":true,"name":name}));
    }
    if op == "relais.files.assist" && text(a, "question", 2000)?.trim().is_empty() {
        return Err("Indiquez le résultat souhaité.");
    }
    let id = text(a, "id", if op == "relais.files.assist" { 100 } else { 32 })?;
    let work = slot.as_mut().filter(|f| f.id == id).ok_or(STALE)?;
    match op {
        "relais.files.assist" => work.data.original_suggestion(),
        "relais.files.preview" => work.data.original_preview(&owner, a),
        "relais.files.folder" => {
            let folder = work.data.folder(&verify()?)?;
            if !matches!(dialog(Dialog::Reveal(folder))?, Some(Input::Shown)) {
                return cancelled();
            }
            Ok(json!({"opened":true}))
        }
        _ => Err(UNAVAILABLE),
    }
}
impl Host {
    pub(super) fn copy_owner(&self) -> Local<Owner> {
        if self.demo.is_some() || self.power.sleeping() || policy::profile() != self.profile {
            return Err(PROFILE);
        }
        let site = if self.check {
            "https://simulation.glpi-pilot.invalid".to_owned()
        } else {
            archives::site(&self.settings.value)?
        };
        let mut active = Owner::new(&site, self.profile.active(), policy::blocked(), false)?;
        active.generation = Some(policy::generation() as u64);
        Ok(active)
    }

    pub(super) fn copies(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let rev = self.revision;
        let owner = self.copy_owner()?;
        let mut slot = self.fichier.take();
        let active = || {
            if web.local_source().is_none()
                || rev != self.revision
                || policy::blocked()
                || self.copy_owner()? != owner
            {
                return Err(STALE);
            }
            Ok(owner.clone())
        };
        let result = request(&mut slot, rev, op, a, active, |kind| {
            if self.check {
                return Ok(None);
            }
            active()?;
            match kind {
                Dialog::Reveal(path) => {
                    files::open_folder(win, path)?;
                    Ok(Some(Input::Shown))
                }
                Dialog::Paste => {
                    let sequence = paste::sequence();
                    if !web.confirming(id,||win.confirm("Joindre le fichier ou le texte actuellement copié à l’outil de fichiers de l’Assistant ?")){return Ok(None);}
                    active()?;
                    paste::read(win, sequence)
                }
                _ => {
                    let extension = match kind {
                        Dialog::Save(format) => Some(format),
                        _ => None,
                    };
                    let mut path = None;
                    if !web.confirming(id, || {
                        path = Some(files::file_dialog(win, extension));
                        true
                    }) {
                        return Ok(None);
                    }
                    active()?;
                    match path.ok_or(IO)? {
                        Ok(p) => Ok(Some(Input::File(p))),
                        Err("Choix annulé.") => Ok(None),
                        Err(e) => Err(e),
                    }
                }
            }
        });
        if active().is_err() {
            self.relais_live.clear_links();
            return Err(STALE);
        }
        self.fichier = slot;
        if result.as_ref().is_ok_and(|v| v["cleared"] == true) {
            self.relais_live.clear_links();
        }
        result
    }
}
