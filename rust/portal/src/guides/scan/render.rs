//! Aperçu JPEG et texte d'une page scannée, entièrement en mémoire.
//! Aucun processus, aucun fichier, aucun réseau : le PDF, la page et
//! l'aperçu restent dans des flux WinRT en mémoire.

use base64::{Engine, engine::general_purpose::STANDARD};
use std::thread;
use windows::{
    Data::Pdf::{PdfDocument, PdfPageRenderOptions},
    Graphics::Imaging::{BitmapAlphaMode, BitmapDecoder, BitmapEncoder, BitmapPixelFormat},
    Media::Ocr::OcrEngine,
    Storage::Streams::{DataReader, DataWriter, InMemoryRandomAccessStream},
    Win32::System::WinRT::{RO_INIT_MULTITHREADED, RoInitialize, RoUninitialize},
};

const MAX_BYTES: usize = 32 * 1024 * 1024;
const MAX_PAGES: u32 = 1_000;
const MAX_DIMENSION: u32 = 2_048;
const MAX_TEXT: usize = 60_000;
const MAX_PREVIEW_BYTES: u64 = 4_194_304;
const MAX_PREVIEW_BASE64: usize = 5_600_000;
const PAGE_ERROR: &str = "Page hors du PDF.";
const PAGES_ERROR: &str = "Choisissez un PDF de 1 à 1 000 pages.";
const TEXT_ERROR: &str = "Le texte reconnu dépasse la limite de relecture.";
const PREVIEW_ERROR: &str = "Aperçu trop volumineux. Vérifiez le PDF et réessayez.";

struct RoGuard;

impl RoGuard {
    fn new() -> super::Result<Self> {
        unsafe { RoInitialize(RO_INIT_MULTITHREADED) }.map_err(|_| super::OCR)?;
        Ok(Self)
    }
}

impl Drop for RoGuard {
    fn drop(&mut self) {
        unsafe {
            RoUninitialize();
        }
    }
}

fn run(bytes: Vec<u8>, page: u32) -> super::Result<(u32, String, String)> {
    let _guard = RoGuard::new()?;
    render(&bytes, page)
}

pub(super) fn process(b: &[u8], page: u32) -> super::Result<(u32, String, String)> {
    if b.is_empty() || b.len() > MAX_BYTES {
        return Err(super::OCR);
    }
    let owned = b.to_vec();
    let handle = match thread::Builder::new().spawn(move || run(owned, page)) {
        Ok(handle) => handle,
        Err(_) => return Err(super::OCR),
    };
    match handle.join() {
        Ok(result) => result,
        Err(_) => Err(super::OCR),
    }
}

fn render(bytes: &[u8], page: u32) -> super::Result<(u32, String, String)> {
    if bytes.is_empty() {
        return Err(super::OCR);
    }
    let stream = InMemoryRandomAccessStream::new().map_err(|_| super::OCR)?;
    let writer =
        DataWriter::CreateDataWriter(&stream.GetOutputStreamAt(0).map_err(|_| super::OCR)?)
            .map_err(|_| super::OCR)?;
    writer.WriteBytes(bytes).map_err(|_| super::OCR)?;
    writer
        .StoreAsync()
        .map_err(|_| super::OCR)?
        .join()
        .map_err(|_| super::OCR)?;
    writer.DetachStream().map_err(|_| super::OCR)?;
    stream.Seek(0).map_err(|_| super::OCR)?;
    let pdf = PdfDocument::LoadFromStreamAsync(&stream)
        .map_err(|_| super::OCR)?
        .join()
        .map_err(|_| super::OCR)?;
    let count = pdf.PageCount().map_err(|_| super::OCR)?;
    if !(1..=MAX_PAGES).contains(&count) {
        return Err(PAGES_ERROR);
    }
    if page == 0 {
        return Ok((count, String::new(), String::new()));
    }
    if page > count {
        return Err(PAGE_ERROR);
    }
    let sheet = pdf.GetPage(page - 1).map_err(|_| super::OCR)?;
    let size = sheet.Size().map_err(|_| super::OCR)?;
    if !size.Width.is_finite() || !size.Height.is_finite() || size.Width < 1. || size.Height < 1. {
        return Err(super::OCR);
    }
    let bound = OcrEngine::MaxImageDimension()
        .map_err(|_| super::OCR)?
        .min(MAX_DIMENSION);
    if bound == 0 {
        return Err(super::OCR);
    }
    let longest = size.Width.max(size.Height);
    if !longest.is_finite() || longest < 1. {
        return Err(super::OCR);
    }
    let factor = bound as f64 / longest as f64;
    if !factor.is_finite() || factor <= 0. {
        return Err(super::OCR);
    }
    let dest_width = (size.Width as f64 * factor) as u32;
    let dest_height = (size.Height as f64 * factor) as u32;
    if dest_width == 0
        || dest_height == 0
        || dest_width > MAX_DIMENSION
        || dest_height > MAX_DIMENSION
    {
        return Err(super::OCR);
    }
    let pixels = (dest_width as u64).saturating_mul(dest_height as u64);
    if pixels > (MAX_DIMENSION as u64).saturating_mul(MAX_DIMENSION as u64) {
        return Err(super::OCR);
    }
    let opts = PdfPageRenderOptions::new().map_err(|_| super::OCR)?;
    opts.SetDestinationWidth(dest_width)
        .map_err(|_| super::OCR)?;
    opts.SetDestinationHeight(dest_height)
        .map_err(|_| super::OCR)?;
    let image = InMemoryRandomAccessStream::new().map_err(|_| super::OCR)?;
    sheet
        .RenderWithOptionsToStreamAsync(&image, &opts)
        .map_err(|_| super::OCR)?
        .join()
        .map_err(|_| super::OCR)?;
    image.Seek(0).map_err(|_| super::OCR)?;
    let decoder = BitmapDecoder::CreateAsync(&image)
        .map_err(|_| super::OCR)?
        .join()
        .map_err(|_| super::OCR)?;
    let bitmap = decoder
        .GetSoftwareBitmapConvertedAsync(BitmapPixelFormat::Bgra8, BitmapAlphaMode::Premultiplied)
        .map_err(|_| super::OCR)?
        .join()
        .map_err(|_| super::OCR)?;
    let engine = OcrEngine::TryCreateFromUserProfileLanguages().map_err(|_| super::OCR)?;
    let result = engine
        .RecognizeAsync(&bitmap)
        .map_err(|_| super::OCR)?
        .join()
        .map_err(|_| super::OCR)?;
    let text = result.Text().map_err(|_| super::OCR)?.to_string();
    if text.contains('\0') || text.encode_utf16().count() > MAX_TEXT {
        return Err(TEXT_ERROR);
    }
    let preview_stream = InMemoryRandomAccessStream::new().map_err(|_| super::OCR)?;
    let encoder = BitmapEncoder::CreateAsync(
        BitmapEncoder::JpegEncoderId().map_err(|_| super::OCR)?,
        &preview_stream,
    )
    .map_err(|_| super::OCR)?
    .join()
    .map_err(|_| super::OCR)?;
    encoder.SetSoftwareBitmap(&bitmap).map_err(|_| super::OCR)?;
    encoder
        .FlushAsync()
        .map_err(|_| super::OCR)?
        .join()
        .map_err(|_| super::OCR)?;
    let preview_size = preview_stream.Size().map_err(|_| super::OCR)?;
    if preview_size == 0 || preview_size > MAX_PREVIEW_BYTES {
        return Err(PREVIEW_ERROR);
    }
    let reader =
        DataReader::CreateDataReader(&preview_stream.GetInputStreamAt(0).map_err(|_| super::OCR)?)
            .map_err(|_| super::OCR)?;
    let read = reader
        .LoadAsync(preview_size as u32)
        .map_err(|_| super::OCR)?
        .join()
        .map_err(|_| super::OCR)?;
    let mut jpeg = vec![0_u8; preview_size as usize];
    reader.ReadBytes(&mut jpeg).map_err(|_| super::OCR)?;
    if read as usize != jpeg.len()
        || !jpeg.ends_with(&[0xFF, 0xD9])
        || !jpeg.starts_with(&[0xFF, 0xD8, 0xFF])
    {
        return Err(super::OCR);
    }
    let preview = STANDARD.encode(&jpeg);
    if !preview.starts_with("/9j/") {
        return Err(super::OCR);
    }
    if preview.len() > MAX_PREVIEW_BASE64 {
        return Err(PREVIEW_ERROR);
    }
    Ok((count, text, preview))
}
