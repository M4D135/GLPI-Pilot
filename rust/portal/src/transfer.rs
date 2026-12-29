//! Fetch from the authenticated tab without exposing its cookies. A private
//! JS closure owns the stream. Rust accepts only bounded chunks and publishes
//! the result with a same-directory, no-replace move after the final check.
use crate::{read::Reference, site::Site};
use base64::{Engine as _, engine::general_purpose::STANDARD};
use glpi_pilot::{
    observations,
    session::{self, MAX_DOCUMENT},
};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    cell::RefCell,
    fs::{self, File},
    io::Write,
    os::windows::{ffi::OsStrExt, fs::OpenOptionsExt},
    path::{Path, PathBuf},
    rc::Rc,
    time::{Duration, Instant},
};
use webview2_com::{
    CallDevToolsProtocolMethodCompletedHandler, Microsoft::Web::WebView2::Win32::ICoreWebView2,
};
use windows::core::HSTRING;
mod archive;
pub(crate) use archive::pin;
pub use archive::{Batch, Step};

type Result<T> = std::result::Result<T, &'static str>;
const FAILED: &str = "Transfert refusé ou interrompu. Aucun fichier publié.";
const FILE: &str =
    "Choisissez un nouveau nom dans un dossier accessible, sans changer l’extension.";
pub const SAVED: &str = "Document enregistré.";
const LIMIT: &str = "Document trop volumineux. La limite est de 50 Mio.";
const BLOCK: usize = 256 * 1024;

impl Reference {
    pub fn extension(&self) -> String {
        let suffix = self.filename.rsplit_once('.').map_or("", |(_, ext)| ext);
        observations::extension(&format!(".{}", suffix.to_ascii_lowercase())).to_string()
    }
    pub fn suggested(&self) -> String {
        format!(
            "ticket-{}-document-{}{}",
            self.ticket,
            self.identity,
            self.extension()
        )
    }
    pub fn current_script(&self, site: &Site) -> String {
        let arg = json!({"id":self.ticket.to_string(),"origin":site.origin(),"ticketPath":format!("{}front/ticket.form.php", &site.home()[site.origin().len()..])});
        let target = json!(self.target);
        let source = json!(site.ticket(self.ticket));
        let adapter = include_str!("../../../src/GlpiPilot/BrowserScripts/ticket-details.js");
        format!(
            r#"(()=>{{
const arg={arg}, target={target};
if(location.href!=={source}) return null;
{adapter}
const api=window.__glpiPilotTicket, info=api.inspect(arg);
if(!info.ready||info.authentication||info.busy||!info.identityConfirmed||info.wrongId) return null;
if(!info.sections.some(s=>api.observe({{...arg,selector:s.selector}}).some(o=>o.url===target))) return null;
return target;
}})()"#
        )
    }
}

// One reader, one in-flight request. Never follow a redirect, even when it
// appears to lead to the same file. The portal may have switched accounts.
fn start_script(reference: &Reference, site: &Site) -> String {
    let check = reference.current_script(site);
    format!(
        r#"(async()=>{{
const target={check};
if(!target)return null;
const controller=new AbortController();
const response=await fetch(target,{{method:'GET',mode:'same-origin',credentials:'same-origin',cache:'no-store',redirect:'error',signal:controller.signal}});
if(response.status!==200||response.url!==target||!response.body){{controller.abort();return null}}
const length=response.headers.get('Content-Length'), type=response.headers.get('Content-Type')||'';
if(/html|xml|javascript/i.test(type)||Number(length)>{MAX_DOCUMENT}){{controller.abort();return null}}
const reader=response.body.getReader();
let part,offset=0,total=0;
return async function(stop){{
    if(stop){{controller.abort();return null}}
    const bytes=new Uint8Array({BLOCK});
    let size=0,done=false;
    while(size<bytes.length){{
        if(!part || offset===part.length){{
            const next=await reader.read();
            if(next.done){{done=true;break}}
            part=next.value;offset=0;
        }}
        const count=Math.min(part.length-offset,bytes.length-size);
        total+=count;
        if(total>{MAX_DOCUMENT}){{controller.abort();return null}}
        bytes.set(part.subarray(offset,offset+count),size);
        offset+=count;size+=count;
    }}
    let binary='';
    for(let i=0;i<size;i+=8192)binary+=String.fromCharCode(...bytes.subarray(i,Math.min(i+8192,size)));
    return {{data:btoa(binary),done,total}};
}};
}})()"#
    )
}

struct Staging {
    current: Option<File>,
    #[cfg(test)]
    temporary: PathBuf,
    archive: Option<archive::Destination>,
    hash: Sha256,
    target: PathBuf,
    length: i64,
    prefix: Vec<u8>,
}
fn wide(p: &Path) -> Vec<u16> {
    p.as_os_str().encode_wide().chain([0]).collect()
}
impl Staging {
    fn new(target: PathBuf, suffix: &str) -> Result<Self> {
        if !target.is_absolute()
            || target.try_exists().map_err(|_| FILE)?
            || !target
                .file_name()
                .and_then(|n| n.to_str())
                .is_some_and(|s| !s.contains(':') && s.to_ascii_lowercase().ends_with(suffix))
        {
            return Err(FILE);
        }
        let stamp = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map_err(|_| FILE)?
            .as_nanos();
        let temporary =
            target.with_file_name(format!(".glpi-{}-{stamp}.partial", std::process::id()));
        let current = File::options()
            .write(true)
            .access_mode(
                windows_sys::Win32::Storage::FileSystem::FILE_GENERIC_WRITE
                    | windows_sys::Win32::Storage::FileSystem::DELETE,
            )
            .create_new(true)
            .share_mode(0)
            .open(&temporary)
            .map_err(|_| FILE)?;
        Ok(Self {
            current: Some(current),
            target,
            #[cfg(test)]
            temporary,
            archive: None,
            hash: Sha256::new(),
            length: 0,
            prefix: vec![],
        })
    }
    fn append(&mut self, chunk: &Value) -> Result<bool> {
        let data = chunk["data"].as_str().ok_or(FAILED)?;
        if data.len() > BLOCK.div_ceil(3) * 4 {
            return Err(LIMIT);
        }
        let bytes = STANDARD.decode(data).map_err(|_| FAILED)?;
        let done = chunk["done"].as_bool().ok_or(FAILED)?;
        if bytes.len() > BLOCK || (!done && bytes.len() != BLOCK) {
            return Err(FAILED);
        }
        self.length += bytes.len() as i64;
        if self.length > MAX_DOCUMENT {
            return Err(LIMIT);
        }
        if chunk["total"].as_i64() != Some(self.length) {
            return Err(FAILED);
        }
        if self.prefix.len() < 1024 {
            self.prefix
                .extend(bytes.iter().take(1024 - self.prefix.len()));
            let start = String::from_utf8_lossy(&self.prefix)
                .trim_start_matches(['\u{feff}', ' ', '\t', '\r', '\n'])
                .to_ascii_lowercase();
            let html = [
                "<!doctype html",
                "<html",
                "<script",
                "<head",
                "<body",
                "<form",
                "<?xml",
                "<svg",
            ]
            .iter()
            .any(|tag| start.starts_with(tag));
            if session::download(200, 0, false, html, Some(self.length)) != "body" {
                return Err(FAILED);
            }
        }
        self.current
            .as_mut()
            .ok_or(FILE)?
            .write_all(&bytes)
            .map_err(|_| FILE)?;
        self.hash.update(&bytes);
        Ok(done)
    }
    fn publish(&mut self) -> Result<()> {
        if self.length == 0 {
            return Err(FAILED);
        }
        if let Some(a) = &self.archive {
            self.target = a.path(&format!("{:X}", self.hash.clone().finalize()))?;
        }
        let file = self.current.as_ref().ok_or(FILE)?;
        file.sync_all().map_err(|_| FILE)?;
        archive::publish(file, &self.target)?;
        self.current.take();
        Ok(())
    }
}
impl Drop for Staging {
    fn drop(&mut self) {
        if let Some(f) = &self.current {
            archive::discard(f)
        }
    }
}

pub struct Transfer {
    web: ICoreWebView2,
    generation: u64,
    started: Instant,
    response: Rc<RefCell<Option<Result<Value>>>>,
    reader: Option<String>,
    file: Staging,
    batch: Option<Batch>,
}
impl Transfer {
    pub fn start(
        web: &ICoreWebView2,
        site: &Site,
        generation: u64,
        item: &Reference,
        target: PathBuf,
    ) -> Result<Self> {
        Self::begin(
            web,
            site,
            generation,
            item,
            Staging::new(target, &item.extension())?,
        )
    }
    fn begin(
        web: &ICoreWebView2,
        site: &Site,
        generation: u64,
        item: &Reference,
        file: Staging,
    ) -> Result<Self> {
        let t = Self {
            web: web.clone(),
            generation,
            started: Instant::now(),
            response: Rc::default(),
            reader: None,
            file,
            batch: None,
        };
        t.request("Runtime.evaluate",json!({"expression":start_script(item,site),"awaitPromise":true,"returnByValue":false,"silent":true}))?;
        Ok(t)
    }
    fn request(&self, method: &str, params: Value) -> Result<()> {
        let response = self.response.clone();
        let callback =
            CallDevToolsProtocolMethodCompletedHandler::create(Box::new(move |result, raw| {
                let value = if result.is_err() || raw.len() > 2 * BLOCK {
                    Err(FAILED)
                } else {
                    serde_json::from_str::<Value>(&raw)
                        .ok()
                        .filter(|v| v.get("exceptionDetails").is_none())
                        .and_then(|mut v| v.get_mut("result").map(Value::take))
                        .ok_or(FAILED)
                };
                response.replace(Some(value));
                Ok(())
            }));
        unsafe {
            self.web.CallDevToolsProtocolMethod(
                &HSTRING::from(method),
                &HSTRING::from(params.to_string()),
                &callback,
            )
        }
        .map_err(|_| FAILED)
    }
    pub fn poll(&mut self, current: Option<u64>) -> Result<bool> {
        if current != Some(self.generation) || self.started.elapsed() > Duration::from_secs(120) {
            return Err(FAILED);
        }
        let Some(value) = self.response.take() else {
            return Ok(false);
        };
        let value = value?;
        if self.reader.is_none() {
            if value["type"] != "function" {
                return Err(FAILED);
            }
            self.reader = Some(value["objectId"].as_str().ok_or(FAILED)?.to_owned());
        } else if self.file.append(&value["value"])? {
            self.file.publish()?;
            return Ok(true);
        }
        self.request(
            "Runtime.callFunctionOn",
            json!({"objectId":self.reader,"functionDeclaration":"function(){return this(false)}",
            "returnByValue":true,"awaitPromise":true,"silent":true}),
        )?;
        Ok(false)
    }
}
impl Drop for Transfer {
    fn drop(&mut self) {
        if let Some(id) = self.reader.take() {
            let _ = self.request(
                "Runtime.callFunctionOn",
                json!({"objectId":id,"functionDeclaration":"function(){this(true)}","silent":true}),
            );
            let _ = self.request("Runtime.releaseObject", json!({"objectId":id}));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    pub(super) fn dir(suffix: &str) -> PathBuf {
        let folder =
            std::env::temp_dir().join(format!("glpi-portal-{suffix}-{}", std::process::id()));
        fs::create_dir(&folder).unwrap();
        folder
    }
    fn chunk(s: &[u8]) -> Value {
        json!({"data":STANDARD.encode(s),"total":s.len(),"done":true})
    }
    #[test]
    fn refuse_overwrite_even_after_download() {
        let folder = dir("race");
        let p = folder.join("note.txt");
        {
            let mut file = Staging::new(p.clone(), ".txt").unwrap();
            assert!(file.append(&chunk(b"test")).unwrap());
            fs::write(&p, b"existing").unwrap();
            assert!(file.publish().is_err());
        }
        assert_eq!(fs::read(&p).unwrap(), b"existing");
        fs::remove_file(p).unwrap();
        fs::remove_dir(folder).unwrap();
    }
    #[test]
    fn no_partial_on_html_overflow_or_cancel() {
        let folder = dir("size");
        let p = folder.join("case.txt");
        assert!(Staging::new(p.clone(), ".pdf").is_err());
        assert!(
            Staging::new(p.clone(), ".txt")
                .unwrap()
                .append(&chunk(b"  <HTML>"))
                .is_err()
        );
        {
            let mut file = Staging::new(p.clone(), ".txt").unwrap();
            file.length = MAX_DOCUMENT;
            assert_eq!(file.append(&chunk(b"x")), Err(LIMIT));
        }
        fs::remove_dir(folder).unwrap();
    }
}
