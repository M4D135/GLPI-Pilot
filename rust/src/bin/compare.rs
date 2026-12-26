//! Exact comparison of Playwright screenshots. PNG compression and metadata are irrelevant.
#![forbid(unsafe_code)]

use png::{BitDepth, ColorType, Decoder, OutputInfo, Transformations};
use std::collections::BTreeSet;
use std::env;
use std::error::Error;
use std::fs::{self, File};
use std::io::BufReader;
use std::path::{Path, PathBuf};
use std::process::ExitCode;

type Result<T> = std::result::Result<T, Box<dyn Error>>;

fn check_path(path: &Path) -> Result<fs::Metadata> {
    let metadata = fs::symlink_metadata(path)?;
    let link = metadata.is_symlink();
    #[cfg(windows)]
    let link = link || std::os::windows::fs::MetadataExt::file_attributes(&metadata) & 0x400 != 0;
    if link {
        return Err(format!(
            "Lien symbolique refusé dans le jeu de captures ({})",
            path.display()
        )
        .into());
    }
    Ok(metadata)
}

fn captures(root: &Path) -> Result<BTreeSet<PathBuf>> {
    let mut files = BTreeSet::new();
    let mut pending = vec![PathBuf::new()];
    while let Some(dir) = pending.pop() {
        for entry in fs::read_dir(root.join(&dir))? {
            let entry = entry?;
            let metadata = check_path(&entry.path())?;
            let name = dir.join(entry.file_name());
            if metadata.is_dir() {
                pending.push(name);
            } else if name
                .extension()
                .is_some_and(|ext| ext.eq_ignore_ascii_case("png"))
            {
                if !metadata.is_file() {
                    return Err(format!("Capture irrégulière ({})", name.display()).into());
                }
                files.insert(name);
            }
        }
    }
    Ok(files)
}

struct Image {
    info: OutputInfo,
    data: Vec<u8>,
}

impl Image {
    fn read(path: &Path) -> Result<Self> {
        let mut decoder = Decoder::new(BufReader::new(File::open(path)?));
        decoder.set_transformations(Transformations::EXPAND | Transformations::ALPHA);
        let mut reader = decoder.read_info()?;
        if reader.info().animation_control.is_some() {
            return Err("une capture PNG animée ne constitue pas un écran fixe".into());
        }
        let size = reader
            .output_buffer_size()
            .ok_or("dimensions PNG invalides")?;
        let mut data = Vec::new();
        data.try_reserve_exact(size)?;
        data.resize(size, 0);
        let info = reader.next_frame(&mut data)?;
        reader.finish()?;
        if !matches!(info.color_type, ColorType::Rgba | ColorType::GrayscaleAlpha)
            || !matches!(info.bit_depth, BitDepth::Eight | BitDepth::Sixteen)
            || info.buffer_size() != size
        {
            return Err("format PNG inattendu après décodage".into());
        }
        Ok(Self { info, data })
    }

    // Expand 8-bit channels to 16 bits without rounding away any 16-bit differences.
    fn pixels(&self) -> impl Iterator<Item = [u16; 4]> + '_ {
        let channels = self.info.color_type.samples();
        let wide = self.info.bit_depth == BitDepth::Sixteen;
        self.data
            .chunks_exact(channels * if wide { 2 } else { 1 })
            .map(move |pixel| {
                let sample = |i: usize| {
                    if wide {
                        u16::from_be_bytes([pixel[i * 2], pixel[i * 2 + 1]])
                    } else {
                        u16::from(pixel[i]) * 257
                    }
                };
                if channels == 2 {
                    [sample(0), sample(0), sample(0), sample(1)]
                } else {
                    [sample(0), sample(1), sample(2), sample(3)]
                }
            })
    }
}

#[derive(Default)]
struct Report {
    pairs: usize,
    pixels: u64,
    differences: Vec<String>,
}

impl Report {
    fn compare_image(&mut self, name: &Path, a: Image, b: Image) {
        self.pairs += 1;
        let (width, height) = (a.info.width, a.info.height);
        if (width, height) != (b.info.width, b.info.height) {
            self.differences.push(format!(
                "{} — dimensions {} × {} avant, {} × {} après",
                name.display(),
                width,
                height,
                b.info.width,
                b.info.height
            ));
            return;
        }
        if a.info.color_type == b.info.color_type
            && a.info.bit_depth == b.info.bit_depth
            && a.data == b.data
        {
            return;
        }
        let mut mismatches = a
            .pixels()
            .zip(b.pixels())
            .enumerate()
            .filter(|(_, (left, right))| left != right);
        if let Some((index, _)) = mismatches.next() {
            let count = 1 + mismatches.count() as u64;
            self.pixels += count;
            self.differences.push(format!(
                "{} — pixels différents {}, premier écart en (x={}, y={})",
                name.display(),
                count,
                index % width as usize,
                index / width as usize
            ));
        }
    }
}

fn compare(before: &Path, after: &Path) -> Result<Report> {
    for root in [before, after] {
        // A trailing slash or dot must not make symlink_metadata follow a linked root.
        if !check_path(&root.components().collect::<PathBuf>())?.is_dir() {
            return Err(format!("Dossier attendu ({})", root.display()).into());
        }
    }
    if before.canonicalize()? == after.canonicalize()? {
        return Err("Deux dossiers distincts sont nécessaires.".into());
    }
    let left = captures(before)?;
    let right = captures(after)?;
    if left.is_empty() && right.is_empty() {
        return Err("Les deux dossiers sont dépourvus de captures PNG.".into());
    }
    let mut report = Report::default();
    for name in left.difference(&right) {
        report.differences.push(format!(
            "Capture manquante après modification — {}",
            name.display()
        ));
    }
    for name in right.difference(&left) {
        report.differences.push(format!(
            "Capture supplémentaire après modification — {}",
            name.display()
        ));
    }
    for name in left.intersection(&right) {
        let read = |folder: &Path| {
            let path = folder.join(name);
            Image::read(&path)
                .map_err(|error| format!("Lecture impossible de {} ({error})", path.display()))
        };
        report.compare_image(name, read(before)?, read(after)?);
    }
    Ok(report)
}

fn main() -> ExitCode {
    let args: Vec<PathBuf> = env::args_os().skip(1).map(PathBuf::from).collect();
    let [before, after] = args.as_slice() else {
        eprintln!("Utilisation de pilot-compare AVANT APRÈS");
        return ExitCode::from(2);
    };
    match compare(before, after) {
        Ok(report) => {
            for detail in &report.differences {
                println!("{detail}");
            }
            println!(
                "Paires comparées {} · captures en écart {} · pixels différents à dimensions égales {}",
                report.pairs,
                report.differences.len(),
                report.pixels
            );
            ExitCode::from(u8::from(!report.differences.is_empty()))
        }
        Err(error) => {
            eprintln!("Comparaison impossible — {error}");
            ExitCode::from(2)
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use png::{
        BitDepth::{Eight, Sixteen},
        ColorType::{Grayscale, GrayscaleAlpha, Rgb, Rgba},
    };
    use std::sync::atomic::{AtomicU32, Ordering};

    fn fixture(test: impl FnOnce(&Path, &Path) -> Result<()>) -> Result<()> {
        static NEXT: AtomicU32 = AtomicU32::new(0);
        let id = NEXT.fetch_add(1, Ordering::Relaxed);
        let root = env::temp_dir().join(format!("pilot-compare-{}-{id}", std::process::id()));
        fs::create_dir(&root)?;
        let (a, b) = (root.join("avant"), root.join("après"));
        fs::create_dir(&a)?;
        fs::create_dir(&b)?;
        let result = test(&a, &b);
        fs::remove_dir_all(root)?;
        result
    }

    fn png(
        path: PathBuf,
        width: u32,
        color: ColorType,
        depth: BitDepth,
        bytes: &[u8],
    ) -> Result<()> {
        let row = width as usize * color.samples() * if depth == Sixteen { 2 } else { 1 };
        let mut encoder = png::Encoder::new(File::create(path)?, width, (bytes.len() / row) as u32);
        encoder.set_color(color);
        encoder.set_depth(depth);
        let mut writer = encoder.write_header()?;
        writer.write_image_data(bytes)?;
        writer.finish()?;
        Ok(())
    }
    #[test]
    fn equivalent_channels_and_nested_names_match() -> Result<()> {
        fixture(|a, b| {
            for dir in [a, b] {
                fs::create_dir(dir.join("pages"))?;
            }
            png(a.join("pages/test.PNG"), 1, Grayscale, Eight, &[42])?;
            png(b.join("pages/test.PNG"), 1, Rgba, Eight, &[42, 42, 42, 255])?;
            png(a.join("test.png"), 1, Rgb, Eight, &[5, 6, 7])?;
            png(
                b.join("test.png"),
                1,
                Rgba,
                Sixteen,
                &[5, 5, 6, 6, 7, 7, 255, 255],
            )?;
            let report = compare(a, b)?;
            assert_eq!(report.pairs, 2);
            assert!(report.differences.is_empty());
            Ok(())
        })
    }

    #[test]
    fn first_mismatch_and_count_include_alpha_and_transparent_colors() -> Result<()> {
        fixture(|a, b| {
            let mut pixels = [0; 24];
            png(a.join("page.png"), 3, Rgba, Eight, &pixels)?;
            pixels[4 * 4 + 3] = 1;
            pixels[4 * 5] = 1;
            png(b.join("page.png"), 3, Rgba, Eight, &pixels)?;
            let report = compare(a, b)?;
            assert_eq!(report.pixels, 2);
            assert!(report.differences[0].contains("(x=1, y=1)"));
            Ok(())
        })
    }

    #[test]
    fn a_single_low_bit_matters() -> Result<()> {
        fixture(|a, b| {
            png(
                a.join("page.png"),
                1,
                GrayscaleAlpha,
                Sixteen,
                &[1, 0, 255, 255],
            )?;
            png(
                b.join("page.png"),
                1,
                GrayscaleAlpha,
                Sixteen,
                &[1, 1, 255, 255],
            )?;
            assert_eq!(compare(a, b)?.pixels, 1);
            Ok(())
        })
    }

    #[test]
    fn report_missing_extra_and_resized_files() -> Result<()> {
        fixture(|a, b| {
            for (file, width) in [
                (a.join("a.png"), 1),
                (b.join("b.png"), 1),
                (a.join("c.png"), 1),
                (b.join("c.png"), 2),
            ] {
                png(file, width, Rgba, Eight, &[8; 8])?;
            }
            let report = compare(a, b)?;
            assert_eq!(report.differences.len(), 3);
            assert!(report.differences[0].contains("a.png"));
            assert!(report.differences[1].contains("b.png"));
            assert!(report.differences[2].contains("1 × 2 avant, 2 × 1 après"));
            Ok(())
        })
    }

    #[test]
    fn refuse_empty_sets_self_comparison_and_invalid_png() -> Result<()> {
        fixture(|a, b| {
            fs::write(a.join("notes.txt"), "essai")?;
            assert!(compare(a, b).is_err());
            png(a.join("page.png"), 1, Rgba, Eight, &[1; 4])?;
            assert!(compare(a, &a.join(".")).is_err());
            assert_eq!(compare(a, b)?.differences.len(), 1);
            fs::write(b.join("page.png"), b"invalide")?;
            assert!(compare(a, b).is_err());
            Ok(())
        })
    }

    #[cfg(unix)]
    #[test]
    fn refuse_linked_roots_files_and_directories() -> Result<()> {
        use std::os::unix::fs::symlink;
        fixture(|a, b| {
            png(a.join("page.png"), 1, Rgba, Eight, &[1; 4])?;
            symlink(a.join("page.png"), b.join("page.png"))?;
            assert!(compare(a, b).is_err());
            fs::remove_file(b.join("page.png"))?;
            symlink(a, b.join("lien"))?;
            assert!(compare(a, b).is_err());
            let linked = b.join("lien/.");
            let err = compare(&linked, a).err().unwrap().to_string();
            assert!(err.contains("Lien symbolique"));
            Ok(())
        })
    }
}
