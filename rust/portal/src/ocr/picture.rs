//! Clipboard bridge shared by both audiences. The page strips the data URL header.
use super::Output;
use base64::{Engine, engine::general_purpose::STANDARD};
use regex::Regex;
use std::sync::LazyLock;
use windows::{
    Graphics::Imaging::{
        BitmapAlphaMode, BitmapDecoder, BitmapInterpolationMode, BitmapPixelFormat,
        BitmapTransform, ColorManagementMode, ExifOrientationMode,
    },
    Media::Ocr::OcrEngine,
    Storage::Streams::{DataWriter, InMemoryRandomAccessStream},
    Win32::System::WinRT::{RO_INIT_MULTITHREADED, RoInitialize, RoUninitialize},
};

const BAD: &str = "Cette image n’a pas pu être lue.";
const MAX: usize = 4_000_000;
pub fn decode(raw: &str) -> Result<Vec<u8>, &'static str> {
    if raw.len() > MAX {
        return Err(BAD);
    }
    let encoded = raw
        .bytes()
        .filter(|b| !matches!(b, b' ' | b'\r' | b'\n' | b'\t'))
        .collect::<Vec<_>>();
    let data = STANDARD.decode(encoded).map_err(|_| BAD)?;
    if data.starts_with(b"\x89PNG") || data.starts_with(b"\xff\xd8\xff") {
        Ok(data)
    } else {
        Err(BAD)
    }
}

fn button_line(line: &str) -> bool {
    glpi_pilot::context::plain(line)
        .split(|c: char| !c.is_alphanumeric())
        .filter(|s| !s.is_empty())
        .all(|word| {
            matches!(
                word,
                "ok" | "0k"
                    | "annuler"
                    | "fermer"
                    | "oui"
                    | "non"
                    | "reessayer"
                    | "ignorer"
                    | "appliquer"
                    | "suivant"
                    | "precedent"
                    | "terminer"
                    | "abandonner"
                    | "cancel"
                    | "close"
                    | "yes"
                    | "no"
                    | "retry"
                    | "ignore"
                    | "apply"
                    | "next"
                    | "back"
                    | "finish"
                    | "abort"
            )
        })
}

fn tidy(raw: &str) -> String {
    static ARTICLE: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"\b(?:I(?:es?|a)\b|I['’][aeiouyhàâéèêëîïôûùœ]|å\b)").unwrap());
    static CODE: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"\b[0OoQ][xX×][ -]?([0-9A-Fa-fOoQIli|ZzSs]{8}|[0-9A-Fa-fOoQIl|](?: ?[0-9A-Fa-fOoQIl|]){7})\b").unwrap()
    });
    static LETTER: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"[\p{L}\p{Nd}]").unwrap());
    let lines: Vec<_> = raw
        .split(['\n', '\r', '\u{c}', '\u{85}', '\u{2028}', '\u{2029}'])
        .filter(|s| LETTER.is_match(s))
        .map(|s| s.split_whitespace().collect::<Vec<_>>().join(" "))
        .collect();
    let body: Vec<_> = lines
        .iter()
        .map(String::as_str)
        .filter(|s| {
            (s.encode_utf16().count() > 1 || s.chars().next().is_some_and(char::is_numeric))
                && !button_line(s)
        })
        .collect();
    let joined = if body.is_empty() {
        lines.join("\n")
    } else {
        body.join("\n")
    };
    let text = ARTICLE.replace_all(&joined, |m: &regex::Captures<'_>| {
        if &m[0] == "å" {
            "à".to_owned()
        } else {
            m[0].replacen('I', "l", 1)
        }
    });
    CODE.replace_all(&text, |m: &regex::Captures<'_>| {
        let digits: String = m[1]
            .chars()
            .filter(|&c| c != ' ')
            .map(|c| match c {
                'O' | 'o' | 'Q' => '0',
                'I' | 'l' | 'i' | '|' => '1',
                'Z' | 'z' => '2',
                'S' | 's' => '5',
                other => other,
            })
            .collect();
        format!("0x{digits}")
    })
    .into_owned()
}

fn scan(
    decoder: &BitmapDecoder,
    engine: &OcrEngine,
    factor: f64,
    heights: &mut Vec<f32>,
) -> windows::core::Result<String> {
    let scale = |n: u32| ((n as f64 * factor).floor() as u32).max(1);
    let transform = BitmapTransform::new()?;
    transform.SetScaledWidth(scale(decoder.PixelWidth()?))?;
    transform.SetScaledHeight(scale(decoder.PixelHeight()?))?;
    transform.SetInterpolationMode(BitmapInterpolationMode::Cubic)?;
    let bitmap = decoder
        .GetSoftwareBitmapTransformedAsync(
            BitmapPixelFormat::Bgra8,
            BitmapAlphaMode::Premultiplied,
            &transform,
            ExifOrientationMode::IgnoreExifOrientation,
            ColorManagementMode::DoNotColorManage,
        )?
        .join()?;
    let result = engine.RecognizeAsync(&bitmap)?.join()?;
    let mut lines = Vec::new();
    for line in result.Lines()? {
        lines.push(line.Text()?.to_string());
        for word in line.Words()? {
            heights.push(word.BoundingRect()?.Height);
        }
    }
    Ok(lines.join("\n"))
}

fn recognize(bytes: &[u8]) -> windows::core::Result<Option<String>> {
    let stream = InMemoryRandomAccessStream::new()?;
    let writer = DataWriter::CreateDataWriter(&stream.GetOutputStreamAt(0)?)?;
    writer.WriteBytes(bytes)?;
    writer.StoreAsync()?.join()?;
    writer.DetachStream()?;
    stream.Seek(0)?;
    let decoder = BitmapDecoder::CreateAsync(&stream)?.join()?;
    let (w, h) = (decoder.PixelWidth()?, decoder.PixelHeight()?);
    let pixels = w as f64 * h as f64;
    if pixels == 0. || pixels > 80_000_000. {
        return Ok(None);
    }
    let max = (OcrEngine::MaxImageDimension()? as f64 / w.max(h) as f64)
        .min((36_000_000. / pixels).sqrt());
    let engine = OcrEngine::TryCreateFromUserProfileLanguages()?;
    let mut heights = Vec::new();
    let first = scan(&decoder, &engine, max.min(1.), &mut heights)?;
    heights.sort_by(f32::total_cmp);
    let typical = heights
        .get(heights.len() / 2)
        .copied()
        .unwrap_or(10.)
        .max(1.) as f64;
    let mut best = None;
    let mut score = 0;
    let mut last = 1.1;
    for target in [14., 23., 36.] {
        let factor = (target / typical).min(4.).min(max);
        if factor <= last {
            continue;
        }
        last = factor;
        let text = scan(&decoder, &engine, factor, &mut Vec::new())?;
        let n = text.chars().filter(|c| c.is_alphanumeric()).count();
        if n > score {
            score = n;
            best = Some(text);
        }
    }
    Ok(Some(best.unwrap_or(first)))
}

/// Run on the dedicated MTA thread. No screenshot is ever saved to a file.
pub fn read(data: Vec<u8>) -> Output {
    unsafe { RoInitialize(RO_INIT_MULTITHREADED) }.map_err(|_| super::BAD)?;
    let result = recognize(&data);
    unsafe { RoUninitialize() };
    let text = result
        .map_err(|_| super::BAD)?
        .ok_or("Image trop grande. Recadrez la zone utile.")?;
    if text.encode_utf16().count() > 60_000 {
        return Err("Le texte reconnu dépasse la limite de relecture.");
    }
    Ok(tidy(&text))
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_clipboard_protocol() {
        for input in ["iVBORw0KGgo=", "/9j/4AAQ", "iVBO\r\nRw0KGgo="] {
            assert!(decode(input).is_ok());
        }
        for input in [
            "R0lGODlhAQABAAAAACw=",
            "JVBERi0xLjc=",
            "pas une image",
            "",
            "iVBORw==abc",
            "data:image/png;base64,iVBORw0K",
            "iVBORw0KGgo==",
        ] {
            assert_eq!(decode(input), Err(BAD));
        }
        assert!(decode(&"A".repeat(MAX + 1)).is_err());
    }
    #[test]
    fn approved_words_and_codes() {
        let cases: Vec<(String, String)> =
            serde_json::from_str(include_str!("../../../parity/picture-words.json")).unwrap();
        assert_eq!(cases.len(), 16);
        for (raw, expected) in cases {
            assert_eq!(tidy(&raw), expected, "{raw:?}");
        }
    }
}
