//! Windows transport for llama-completion -f. No temporary file or network listener.
use glpi_pilot::models::{
    engine,
    local::{self, Answer, CANCELLED},
};
use std::{
    fs::File,
    hash::{BuildHasher, RandomState},
    io::{BufReader, Write},
    os::windows::{
        io::{AsRawHandle, FromRawHandle},
        process::CommandExt,
    },
    process::{Child, Command, Stdio},
    ptr::{null, null_mut},
    sync::atomic::{AtomicBool, Ordering},
    thread,
    time::{Duration, Instant},
};
use windows_sys::Win32::{
    Foundation::*,
    Storage::FileSystem::{FILE_FLAG_FIRST_PIPE_INSTANCE, PIPE_ACCESS_OUTBOUND},
    System::Pipes::*,
};

const PIPE_ERROR: &str = "Impossible de transmettre la question au moteur local.";
const FAILED: &str = "Échec de la génération locale. Vérifiez le pack et la mémoire disponible.";
const TIMEOUT: &str = "Délai de réponse du moteur dépassé.";
const CREATE_NO_WINDOW: u32 = 0x08000000;

fn pipe() -> Result<(String, File), &'static str> {
    let name = format!(
        r"\\.\pipe\glpi-pilot-{}-{:x}",
        std::process::id(),
        RandomState::new().hash_one(0u8)
    );
    let wide = super::wide(&name);
    // SAFETY: NUL-terminated name, default non-inheritable descriptor. Only the
    // local child with the correct PID can receive bytes (see deliver).
    let handle = unsafe {
        CreateNamedPipeW(
            wide.as_ptr(),
            PIPE_ACCESS_OUTBOUND | FILE_FLAG_FIRST_PIPE_INSTANCE,
            PIPE_NOWAIT | PIPE_REJECT_REMOTE_CLIENTS,
            1,
            16384,
            0,
            0,
            null(),
        )
    };
    if handle == INVALID_HANDLE_VALUE {
        return Err(PIPE_ERROR);
    }
    // SAFETY: this is the only owner of the valid handle just created.
    Ok((name, unsafe { File::from_raw_handle(handle) }))
}

fn deliver(pipe: &mut File, pid: u32, bytes: &[u8]) -> Result<bool, &'static str> {
    let handle = pipe.as_raw_handle();
    let mut client = 0;
    // SAFETY: handle stays open for this entire synchronous call. PIPE_NOWAIT
    // allows cancellation while llama is starting or before it opens -f.
    unsafe {
        if ConnectNamedPipe(handle, null_mut()) == 0 {
            match GetLastError() {
                ERROR_PIPE_LISTENING => return Ok(false),
                ERROR_PIPE_CONNECTED => (),
                _ => return Err(PIPE_ERROR),
            }
        }
        if GetNamedPipeClientProcessId(handle, &mut client) == 0 || client != pid {
            return Err(PIPE_ERROR);
        }
    }
    pipe.write_all(bytes).map_err(|_| PIPE_ERROR)?;
    Ok(true)
}

struct Running(Child);
impl Drop for Running {
    fn drop(&mut self) {
        let _ = self.0.kill();
        let _ = self.0.wait();
    }
}

pub fn ask(
    root: &(impl local::Source + ?Sized),
    model: Option<&str>,
    text: &str,
    cancel: &AtomicBool,
    started: &AtomicBool,
) -> Result<Answer, &'static str> {
    let (model, text, timings, sheet) = generate(
        started,
        || cancel.load(Ordering::Acquire),
        |name, check| local::prepare(root, model, text, name, check),
    )?;
    Ok(Answer {
        model,
        text,
        timings,
        source: sheet.title.clone(),
        original: &sheet.answer,
    })
}

pub(crate) fn isolate_cuda(cmd: &mut Command) -> Result<(), &'static str> {
    use std::os::windows::ffi::OsStringExt;
    use windows_sys::Win32::System::SystemInformation::GetSystemDirectoryW;
    let mut buffer = [0u16; 512];
    // SAFETY: the OS writes at most the supplied number of UTF-16 code units.
    let len = unsafe { GetSystemDirectoryW(buffer.as_mut_ptr(), buffer.len() as u32) } as usize;
    if len == 0 || len >= buffer.len() {
        return Err(FAILED);
    }
    cmd.env("PATH", std::ffi::OsString::from_wide(&buffer[..len]));
    for (name, _) in std::env::vars_os() {
        let key = name.to_string_lossy().to_ascii_uppercase();
        if ["CUDA_", "LLAMA_", "GGML_"]
            .iter()
            .any(|prefix| key.starts_with(prefix))
        {
            cmd.env_remove(name);
        }
    }
    Ok(())
}

pub fn generate<S>(
    started: &AtomicBool,
    cancelled: impl Fn() -> bool,
    prepare: impl FnOnce(&str, &dyn Fn() -> bool) -> Result<local::Prepared<S>, &'static str>,
) -> Result<(String, String, engine::Measurement, S), &'static str> {
    let begin = Instant::now();
    let check = || {
        if cancelled() {
            Err(CANCELLED)
        } else if begin.elapsed() >= Duration::from_secs(180) {
            Err(TIMEOUT)
        } else {
            Ok(())
        }
    };
    let (name, writer) = pipe()?;
    let request = prepare(&name, &|| check().is_err());
    check()?;
    let request = request?;
    let mut cmd = Command::new(&request.executable);
    cmd.current_dir(request.executable.parent().ok_or(FAILED)?)
        .creation_flags(CREATE_NO_WINDOW)
        .args(&request.args)
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped());
    for (name, _) in std::env::vars_os() {
        let upper = name.to_string_lossy().to_ascii_uppercase();
        if upper.starts_with("LLAMA_") || upper.starts_with("GGML_") {
            cmd.env_remove(name);
        }
    }
    if request.args.windows(2).any(|w| w == ["--device", "CUDA0"]) {
        isolate_cuda(&mut cmd)?
    }
    let clock = Instant::now();
    let mut child = Running(
        cmd.spawn()
            .map_err(|_| "Impossible de démarrer llama-completion.")?,
    );
    started.store(true, Ordering::Release);
    let stdout = child.0.stdout.take().ok_or(FAILED)?;
    let stderr = child.0.stderr.take().ok_or(FAILED)?;
    let output = thread::spawn(move || local::read_answer(stdout));
    let diagnostics = thread::spawn(move || engine::measure(BufReader::new(stderr), 0.0));
    let status = (|| {
        let mut pending = Some(writer);
        loop {
            check()?;
            if let Some(exit) = child.0.try_wait().map_err(|_| FAILED)? {
                return if exit.success() && pending.is_none() {
                    Ok(())
                } else {
                    Err(FAILED)
                };
            }
            if let Some(writer) = pending.as_mut()
                && deliver(writer, child.0.id(), &request.prompt)?
            {
                // Close the writing end so -f reads EOF after the buffered bytes.
                pending = None;
            }
            thread::sleep(Duration::from_millis(20));
        }
    })();
    // Always reap before joining: this unblocks both drainers on errors and cancellation.
    drop(child);
    let text = output.join();
    let metrics = diagnostics.join();
    status?;
    let mut timings = metrics.map_err(|_| FAILED)?.map_err(|_| FAILED)?;
    timings.finish(clock.elapsed().as_secs_f64() * 1000.0);
    Ok((
        request.model,
        text.map_err(|_| FAILED)??,
        timings,
        request.sheet,
    ))
}
