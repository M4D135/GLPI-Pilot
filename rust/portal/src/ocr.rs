//! Windows OCR, strictly local. The worker only yields editable question
//! text. No automatic generation, submission, capture or clipboard polling.
pub mod picture;
use std::{
    os::windows::fs::MetadataExt,
    path::{Component, Path, Prefix},
};
use windows::{
    Graphics::Imaging::BitmapDecoder,
    Media::Ocr::OcrEngine,
    Storage::{FileAccessMode, StorageFile},
    Win32::System::WinRT::{RO_INIT_MULTITHREADED, RoInitialize, RoUninitialize},
    core::HSTRING,
};
const BAD: &str = "Image non lisible. Vérifiez le format et la langue de reconnaissance Windows.";
pub type Output = Result<String, &'static str>;
fn recognize(path: &Path) -> Output {
    let file = StorageFile::GetFileFromPathAsync(&HSTRING::from(path.as_os_str()))
        .and_then(|op| op.join())
        .map_err(|_| BAD)?;
    let stream = file
        .OpenAsync(FileAccessMode::Read)
        .and_then(|op| op.join())
        .map_err(|_| BAD)?;
    if stream.Size().map_err(|_| BAD)? > 12 * 1024 * 1024 {
        return Err(BAD);
    }
    let decoder = BitmapDecoder::CreateAsync(&stream)
        .and_then(|op| op.join())
        .map_err(|_| BAD)?;
    let (w, h) = (
        decoder.PixelWidth().map_err(|_| BAD)?,
        decoder.PixelHeight().map_err(|_| BAD)?,
    );
    let limit = OcrEngine::MaxImageDimension().map_err(|_| BAD)?;
    if w.max(h) > limit || w.saturating_mul(h) > 12_000_000 {
        return Err("Image trop grande. Recadrez la zone utile.");
    }
    let engine = OcrEngine::TryCreateFromUserProfileLanguages().map_err(|_| BAD)?;
    let image = decoder
        .GetSoftwareBitmapAsync()
        .and_then(|op| op.join())
        .map_err(|_| BAD)?;
    let result = engine
        .RecognizeAsync(&image)
        .and_then(|op| op.join())
        .map_err(|_| BAD)?;
    let text = result.Text().map_err(|_| BAD)?.to_string();
    if text.trim().is_empty() {
        return Err("Aucun texte reconnu.");
    }
    if text.encode_utf16().count() > 8000 {
        return Err("Texte trop long. Recadrez la capture.");
    }
    Ok(text)
}
pub fn read(path: &Path) -> Output {
    if !matches!(path.components().next(),Some(Component::Prefix(p)) if matches!(p.kind(),Prefix::Disk(_)|Prefix::VerbatimDisk(_)))
        || !matches!(
            path.extension()
                .and_then(|s| s.to_str())
                .unwrap_or_default()
                .to_ascii_lowercase()
                .as_str(),
            "png" | "jpg" | "jpeg" | "bmp"
        )
    {
        return Err(BAD);
    }
    let m = path.symlink_metadata().map_err(|_| BAD)?;
    if !m.is_file() || m.file_attributes() & 0x400 != 0 || m.len() > 12 * 1024 * 1024 {
        return Err(BAD);
    }
    unsafe { RoInitialize(RO_INIT_MULTITHREADED) }.map_err(|_| BAD)?;
    let result = recognize(path);
    unsafe { RoUninitialize() }
    result
}
