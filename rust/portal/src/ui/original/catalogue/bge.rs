//! CPU-only BGE worker. No network listener and no file or prompt arguments.
//! The child accepts a bounded JSON value via stdin. DLLs and weights are
//! opened from the pinned pack and held read-only for the complete call.
use super::*;
use glpi_pilot::{models::local, sheets};
use std::{
    io::{Read, Write},
    os::windows::process::CommandExt,
    process::{Command, Stdio},
    time::{Duration, Instant},
};
mod llama;
pub(crate) const FLAG: &str = "--bge-local";
const FAIL: &str =
    "Calcul BGE indisponible. Vérifiez le moteur et les poids dans Réglages → Assistant.";
const QUESTION: &str = "Papier bloqué dans l’imprimante";
const PASSAGES: [&str; 2] = [
    "Retrait de la feuille coincée dans le bac de l’imprimante.",
    "Ajout d’une salle à un calendrier.",
];
const CAP: u64 = 512 * 1024;
#[derive(serde::Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Request {
    rank: bool,
    texts: Vec<String>,
}
impl Request {
    fn check(&self) -> Local<()> {
        if self.rank && !self.texts.is_empty()
            || !self.rank && !(1..=64).contains(&self.texts.len())
            || self
                .texts
                .iter()
                .any(|t| t.trim().is_empty() || t.contains('\0') || t.encode_utf16().count() > 900)
        {
            return Err(FAIL);
        }
        Ok(())
    }
    fn model(&self) -> Local<&'static Model> {
        get(if self.rank { RANKING } else { MEANING })
    }
    fn compute(&self, bin: &Path, dir: &Path) -> Local<Vec<u8>> {
        self.check()?;
        let model = self.model()?;
        let [part] = model.files.as_slice() else {
            return Err(FAIL);
        };
        let _dir = crate::transfer::pin(dir)?;
        let _bin = crate::transfer::pin(bin)?;
        let files = local::runtime(bin, &|| false)?;
        if !["llama.dll", "ggml.dll", "ggml-base.dll"]
            .iter()
            .all(|n| bin.join(n).is_file())
        {
            return Err(FAIL);
        }
        let path = dir.join(&part.name);
        let file = store::input(&path)?;
        if file.metadata().map_err(|_| FAIL)?.len() != part.bytes {
            return Err(FAIL);
        }
        store::write_part(&file, std::io::sink(), part, &Progress::default())?;
        let texts = if self.rank {
            &PASSAGES.map(String::from)[..]
        } else {
            &self.texts[..]
        };
        let result = llama::compute(bin, &path, self.rank.then_some(QUESTION), texts)?;
        drop((file, files));
        if result.len() != texts.len() {
            return Err(FAIL);
        }
        let mut bytes = Vec::new();
        for row in result {
            if row.len() != if self.rank { 1 } else { sheets::DIMENSION }
                || row.iter().any(|n| !n.is_finite())
            {
                return Err(FAIL);
            }
            if self.rank {
                bytes.extend_from_slice(&row[0].to_le_bytes())
            } else {
                bytes.extend(sheets::pack(&row))
            }
        }
        Ok(bytes)
    }
}
// A lightweight presence check for the original page. The child always
// verifies actual lengths and digests before loading the model.
pub(crate) fn available() -> bool {
    let (Ok(app), Ok(base), Ok(m)) = (
        crate::assistant::pack(),
        crate::ui::model_base(),
        get(MEANING),
    ) else {
        return false;
    };
    let [part] = m.files.as_slice() else {
        return false;
    };
    app.join("bin/llama.dll").is_file()
        && [app, model::managed(&base).join(&m.id)].iter().any(|d| {
            d.join("models")
                .join(&part.name)
                .symlink_metadata()
                .is_ok_and(|f| f.is_file() && f.len() == part.bytes)
        })
}
pub(crate) fn child() -> Local<()> {
    let mut raw = Vec::new();
    std::io::stdin()
        .take(CAP + 1)
        .read_to_end(&mut raw)
        .map_err(|_| FAIL)?;
    if raw.len() as u64 > CAP {
        return Err(FAIL);
    }
    let input: Request = serde_json::from_slice(&raw).map_err(|_| FAIL)?;
    input.check()?;
    let base = crate::ui::model_base()?;
    let app = crate::assistant::pack()?;
    let model = input.model()?;
    let dir = if store::intact(&base, model) {
        model::managed(&base).join(&model.id).join("models")
    } else {
        app.join("models")
    };
    let bytes = input.compute(&app.join("bin"), &dir)?;
    std::io::stdout().write_all(&bytes).map_err(|_| FAIL)
}
struct Child(std::process::Child);
impl Drop for Child {
    fn drop(&mut self) {
        let _ = self.0.kill();
        let _ = self.0.wait();
    }
}
fn run(input: Request, cancelled: impl Fn() -> bool) -> Local<Vec<u8>> {
    input.check()?;
    if cancelled() {
        return Err(CANCELLED);
    }
    let expected = if input.rank {
        8
    } else {
        input.texts.len() * sheets::DIMENSION
    };
    let payload = serde_json::to_vec(&input).map_err(|_| FAIL)?;
    if payload.len() as u64 > CAP {
        return Err(FAIL);
    }
    let mut cmd = Command::new(std::env::current_exe().map_err(|_| FAIL)?);
    crate::process::isolate_cuda(&mut cmd)?;
    let mut child = Child(
        cmd.arg(FLAG)
            .creation_flags(0x08000000)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .spawn()
            .map_err(|_| FAIL)?,
    );
    let mut stdin = child.0.stdin.take().ok_or(FAIL)?;
    let stdout = child.0.stdout.take().ok_or(FAIL)?;
    let task = std::thread::Builder::new()
        .spawn(move || -> Local<Vec<u8>> {
            stdin.write_all(&payload).map_err(|_| FAIL)?;
            drop(stdin);
            let mut out = vec![];
            stdout
                .take(expected as u64 + 1)
                .read_to_end(&mut out)
                .map_err(|_| FAIL)?;
            (out.len() == expected).then_some(out).ok_or(FAIL)
        })
        .map_err(|_| FAIL)?;
    let start = Instant::now();
    loop {
        if cancelled() {
            return Err(CANCELLED);
        }
        if start.elapsed() > Duration::from_secs(180) {
            return Err("Délai du calcul BGE dépassé.");
        }
        if let Some(exit) = child.0.try_wait().map_err(|_| FAIL)? {
            if !exit.success() {
                return Err(FAIL);
            }
            return task.join().map_err(|_| FAIL)?;
        }
        std::thread::sleep(Duration::from_millis(25))
    }
}
pub(crate) fn vectors(texts: &[String], stop: impl Fn() -> bool) -> Local<Vec<Vec<u8>>> {
    Ok(run(
        Request {
            rank: false,
            texts: texts.to_owned(),
        },
        stop,
    )?
    .chunks_exact(sheets::DIMENSION)
    .map(<[u8]>::to_vec)
    .collect())
}
// The Rust test harness does not dispatch --bge-local. A dedicated
// ignored test runs this same verified backend inside its own child.
#[cfg(test)]
pub(crate) fn proof_vectors(texts: &[String], bin: &Path, weights: &Path) -> Local<Vec<Vec<u8>>> {
    let request = Request {
        rank: false,
        texts: texts.to_owned(),
    };
    Ok(request
        .compute(bin, weights)?
        .chunks_exact(sheets::DIMENSION)
        .map(<[u8]>::to_vec)
        .collect())
}
fn scores(bytes: &[u8]) -> Local<[f32; 2]> {
    if bytes.len() != 8 {
        return Err(FAIL);
    }
    let values = [0, 4].map(|i| f32::from_le_bytes(bytes[i..i + 4].try_into().unwrap()));
    values
        .iter()
        .all(|v| v.is_finite())
        .then_some(values)
        .ok_or(FAIL)
}
pub(super) struct Diagnostic {
    pub(super) id: String,
    owner: Owner,
    progress: Arc<Progress>,
    task: Option<JoinHandle<Local<Value>>>,
}
impl Drop for Diagnostic {
    fn drop(&mut self) {
        self.progress.cancel()
    }
}
impl Manager {
    pub(super) fn stop_rank(&self) {
        if let Some(d) = &self.rank {
            d.progress.cancel()
        }
    }
    pub(super) fn begin_rank(&mut self, id: &str, owner: Owner) -> Local<Value> {
        let progress = Arc::<Progress>::default();
        let p = progress.clone();
        let task=std::thread::Builder::new().spawn(move||{
            let start=Instant::now();
            let result=run(Request{rank:true,texts:vec![]},||p.check().is_err()).and_then(|v|scores(&v));
            p.check()?;
            Ok(match result{
                Ok([a,b])=>json!({"ok":true,"message":format!("Deux passages fictifs classés en {} ms. {}",start.elapsed().as_millis(),if a>b{"Le passage sur le papier arrive en premier."}else{"Ordre inattendu. Vérifiez le modèle de classement."})}),
                Err(e)=>json!({"ok":false,"message":e})
            })
        }).map_err(|_|FAIL)?;
        self.rank = Some(Diagnostic {
            id: id.into(),
            owner,
            progress,
            task: Some(task),
        });
        Ok(Value::Null)
    }
    pub(super) fn tick_rank(&mut self, web: &Original, owner: Owner, free: bool) -> Result<()> {
        let Some(d) = &self.rank else { return Ok(()) };
        let same = owner == d.owner && owner.valid() && web.local_source().is_some();
        if !free || !same {
            d.progress.cancel()
        }
        if d.task.as_ref().is_some_and(|t| t.is_finished()) {
            let mut d = self.rank.take().unwrap();
            let result = d.task.take().unwrap().join().unwrap_or(Err(FAIL));
            if same {
                reply(web, &d.id, d.progress.check().and(result))?
            }
        }
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use base64::{Engine, engine::general_purpose::STANDARD};
    #[test]
    fn closed_protocol_and_cancellation() {
        assert!(
            run(
                Request {
                    rank: true,
                    texts: vec![]
                },
                || true
            )
            .is_err()
        );
        assert!(
            Request {
                rank: true,
                texts: vec!["private".into()]
            }
            .check()
            .is_err()
        );
        assert!(
            Request {
                rank: false,
                texts: vec!["x".repeat(901)]
            }
            .check()
            .is_err()
        );
        assert!(scores(&[255; 8]).is_err());
        assert!(scores(&[0; 7]).is_err());
    }
    #[test]
    #[ignore = "requires verified CPU pack and both BGE models"]
    fn hp_pinned_cpu_bge_vectors_and_ranking() {
        // Keep the DLL search path and the native backend registry process-local.
        if std::env::var_os("GLPI_BGE_CHILD").is_none() {
            let mut cmd = Command::new(std::env::current_exe().unwrap());
            crate::process::isolate_cuda(&mut cmd).unwrap();
            let result = cmd
                .env("GLPI_BGE_CHILD", "1")
                .args([
                    "--ignored",
                    "--nocapture",
                    "hp_pinned_cpu_bge_vectors_and_ranking",
                ])
                .status()
                .unwrap();
            assert!(result.success());
            return;
        }
        let dir = PathBuf::from(std::env::var_os("GLPI_BGE_WEIGHTS").expect("BGE fixture"));
        let bin = PathBuf::from(std::env::var_os("GLPI_BGE_BIN").expect("CPU fixture"));
        let expected: Value =
            serde_json::from_str(include_str!("../../../../../parity/bge.json")).unwrap();
        assert_eq!(json!(PASSAGES), expected["passages"]);
        assert_eq!(QUESTION, expected["question"]);
        let vectors = Request {
            rank: false,
            texts: std::iter::once(QUESTION)
                .chain(PASSAGES)
                .map(String::from)
                .collect(),
        }
        .compute(&bin, &dir)
        .unwrap();
        let rank = Request {
            rank: true,
            texts: vec![],
        }
        .compute(&bin, &dir)
        .unwrap();
        for (i, v) in vectors.chunks_exact(1024).enumerate() {
            let bytes = STANDARD
                .decode(expected["vectors"][i].as_str().unwrap())
                .unwrap();
            let similarity = sheets::cosine(v, &bytes);
            println!(
                "BGE vector {i}: cosine={similarity:.9} exact={}",
                v == bytes
            );
            assert!(similarity > 0.999);
        }
        let values = scores(&rank).unwrap();
        println!("BGE scores {values:?}");
        for (i, v) in values.iter().enumerate() {
            assert!((*v as f64 - expected["scores"][i].as_f64().unwrap()).abs() < 0.001)
        }
        assert!(values[0] > values[1])
    }
}
