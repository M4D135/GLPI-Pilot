//! Explicit Windows copy. The test desktop exercises preparation only.
use super::*;
use windows::ApplicationModel::DataTransfer::{Clipboard, ClipboardContentOptions, DataPackage};
use windows::core::HSTRING;
const FAILED_COPY: &str = "Copie Windows indisponible. Réessayez depuis la fenêtre active.";
const CANCEL: &str = "Copie annulée.";
const COPIED: &str = "Texte copié dans le presse-papiers Windows.";
type CopyResult<T> = std::result::Result<T, &'static str>;
fn valid(text: &str) -> bool {
    !text.is_empty() && !text.contains('\0') && text.encode_utf16().count() <= 2_000_000
}
fn prepare(text: &str) -> windows::core::Result<(DataPackage, ClipboardContentOptions)> {
    let content = DataPackage::new()?;
    content.SetText(&HSTRING::from(text))?;
    let options = ClipboardContentOptions::new()?;
    options.SetIsRoamable(false)?;
    options.SetIsAllowedInHistory(false)?;
    Ok((content, options))
}
impl App {
    pub(super) fn copy_checked(
        &self,
        source: impl Fn() -> CopyResult<String>,
        label: &str,
    ) -> CopyResult<&'static str> {
        self.win.copy_value(self.check, source, label)
    }
}
impl Window {
    // Only the explicit text command accepts a zero-length payload.
    // Ask for confirmation even if the request would clear existing text.
    pub(super) fn copy_message(&self, check: bool, text: &str) -> CopyResult<()> {
        self.copy_guarded(check, || Ok(text.to_owned()), "le texte affiché", true)
            .map(|_| ())
    }
    pub(super) fn copy_value(
        &self,
        check: bool,
        source: impl Fn() -> CopyResult<String>,
        label: &str,
    ) -> CopyResult<&'static str> {
        self.copy_guarded(check, source, label, false)
    }
    fn copy_guarded(
        &self,
        check: bool,
        source: impl Fn() -> CopyResult<String>,
        label: &str,
        empty_allowed: bool,
    ) -> CopyResult<&'static str> {
        let role = policy::profile().active();
        if policy::blocked() {
            return Err(CANCEL);
        }
        let value = source()?;
        if !(valid(&value) || empty_allowed && value.is_empty()) {
            return Err("Texte vide, invalide ou trop long pour la copie.");
        }
        if check {
            let (data, options) = prepare(&value).map_err(|_| FAILED_COPY)?;
            if options.IsRoamable().unwrap_or(true)
                || options.IsAllowedInHistory().unwrap_or(true)
                || !data
                    .GetView()
                    .and_then(|v| v.Contains(&HSTRING::from("Text")))
                    .unwrap_or(false)
            {
                return Err(FAILED_COPY);
            }
            return Err(CANCEL);
        }
        let count = value.encode_utf16().count();
        if !self.confirm(&format!("Copier {label} dans le presse-papiers Windows ?\n{count} unités UTF-16. Le contenu peut inclure des données privées et être lu par d’autres applications.")){
            return Err(CANCEL)
        }
        if policy::blocked() || policy::profile().active() != role || source()? != value {
            return Err("Contenu ou profil modifié. Copie annulée.");
        }
        let (data, options) = prepare(&value).map_err(|_| FAILED_COPY)?;
        if !Clipboard::SetContentWithOptions(&data, &options).map_err(|_| FAILED_COPY)? {
            return Err(FAILED_COPY);
        }
        match Clipboard::Flush() {
            Ok(()) => Ok(COPIED),
            Err(_) => Ok("Copié. Gardez cette fenêtre ouverte jusqu’au collage."),
        }
    }
}
impl App {
    pub(super) fn copy_output(&self) {
        let pane = self.win.selected(PANEL);
        let source = || {
            if pane == self.win.selected(PANEL) {
                Ok(self.win.get(OUTPUT))
            } else {
                Err(CANCEL)
            }
        };
        let status = self
            .copy_checked(source, "le texte affiché")
            .unwrap_or_else(|s| s);
        self.win.status(status)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_utf16_limits_and_nul() {
        assert!(!valid("") && !valid("x\0y"));
        assert!(valid("à\r\n😀"));
        let mut text = "😀".repeat(1_000_000);
        assert!(valid(&text));
        text.push('a');
        assert!(!valid(&text))
    }
}
