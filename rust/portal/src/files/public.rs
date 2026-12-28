//! Fetch only approved public terms. External content stays in an inert native text view.
use super::Owner;
use crate::team::Result;
use glpi_pilot::copies::public::{BING, Question, escape};
use regex::Regex;
use serde_json::Value;
use std::{
    fmt::Write as _,
    sync::{
        LazyLock,
        atomic::{AtomicBool, Ordering},
    },
    time::{Duration, Instant},
};
use url::Url;
const REFUSED: &str = "Relancez la recherche avant d’ouvrir cette source.";
const DOWN: &str = "Microsoft Learn et Wikipédia ne répondent pas.";
const CANCEL: &str = "Recherche abandonnée.";
const LIMIT: usize = 512 * 1024;
static TAGS: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"<[^<>]*>|[<>\p{Cc}\p{Cf}]").unwrap());
static ENTITIES: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"&(?:#(?:[0-9]{1,7}|[xX][0-9a-fA-F]{1,6})|amp|lt|gt|apos|quot|nbsp);").unwrap()
});
fn clean(input: &str, limit: usize) -> String {
    if input.encode_utf16().count() > 16384 {
        return String::new();
    }
    let decoded = ENTITIES.replace_all(input, |m: &regex::Captures<'_>| {
        let token = &m[0][1..m[0].len() - 1];
        match token {
            "amp" => '&',
            "lt" => '<',
            "gt" => '>',
            "apos" => '\'',
            "quot" => '"',
            "nbsp" => ' ',
            n => {
                let number = if n.starts_with("#x") || n.starts_with("#X") {
                    u32::from_str_radix(&n[2..], 16)
                } else {
                    n[1..].parse()
                };
                number.ok().and_then(char::from_u32).unwrap_or(' ')
            }
        }
        .to_string()
    });
    let text = TAGS
        .replace_all(&decoded, " ")
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ");
    let mut n = 0;
    for (offset, c) in text.char_indices() {
        n += c.len_utf16();
        if n > limit {
            return format!("{}…", &text[..offset]);
        }
    }
    text
}
fn allowed(raw: &str) -> bool {
    if raw.len() > 2048
        || !raw.is_ascii()
        || raw
            .bytes()
            .any(|b| b.is_ascii_whitespace() || b.is_ascii_control() || b"\\\"<>".contains(&b))
    {
        return false;
    }
    let Ok(url) = Url::parse(raw) else {
        return false;
    };
    if url.scheme() != "https"
        || url.as_str() != raw
        || url.port().is_some()
        || url.password().is_some()
        || !url.username().is_empty()
    {
        return false;
    }
    let p = url.path();
    if p.to_ascii_lowercase().contains("%5c") || p.to_ascii_lowercase().contains("%2f") {
        return false;
    }
    match url.host_str() {
        Some("learn.microsoft.com") => p.starts_with("/fr-fr/") || p.starts_with("/en-us/"),
        Some("fr.wikipedia.org") => {
            p.starts_with("/wiki/")
                && p.len() > 6
                && url.query().is_none()
                && url.fragment().is_none()
        }
        Some("www.bing.com") => {
            raw.starts_with(BING)
                && url.query_pairs().next().is_some_and(|(k, v)| {
                    k == "q" && Question::parse(&v).is_ok_and(|q| q.browser() == raw)
                })
        }
        _ => false,
    }
}
struct Hit {
    title: String,
    url: String,
    excerpt: String,
}
fn decode(bytes: &[u8], learn: bool) -> Option<Vec<Hit>> {
    if bytes.len() > LIMIT {
        return None;
    }
    let data: Value = serde_json::from_slice(bytes).ok()?;
    let list = if learn {
        &data["results"]
    } else {
        &data["query"]["search"]
    };
    let mut hits = Vec::new();
    for row in list.as_array()? {
        let field = |k: &str| row[k].as_str().unwrap_or("");
        let title = clean(field("title"), 256);
        let excerpt = clean(field(if learn { "description" } else { "snippet" }), 500);
        if title.is_empty() || excerpt.is_empty() || !learn && title.encode_utf16().count() > 256 {
            continue;
        }
        let url = if learn {
            field("url").to_string()
        } else {
            format!(
                "https://fr.wikipedia.org/wiki/{}",
                escape(&title.replace(' ', "_"))
            )
        };
        if !allowed(&url) || learn && !url.starts_with("https://learn.microsoft.com/") {
            continue;
        }
        hits.push(Hit {
            title,
            url,
            excerpt,
        });
        if hits.len() == 4 {
            break;
        }
    }
    Some(hits)
}
pub struct Results {
    owner: Owner,
    since: Instant,
    hits: Vec<Hit>,
    partial: bool,
}
impl Results {
    fn gather(
        owner: Owner,
        question: &Question,
        stop: &AtomicBool,
        fetch: impl Fn(u32, &Question) -> Option<Vec<u8>> + Sync,
    ) -> Result<Self> {
        let read = |id| {
            if stop.load(Ordering::Acquire) {
                return None;
            }
            decode(&fetch(id, question)?, id == 1)
        };
        let (learn, wiki) = std::thread::scope(|s| {
            let other = std::thread::Builder::new().spawn_scoped(s, || read(2)).ok();
            (read(1), other.and_then(|h| h.join().ok().flatten()))
        });
        if stop.load(Ordering::Acquire) {
            return Err(CANCEL);
        }
        if learn.is_none() && wiki.is_none() {
            return Err(DOWN);
        }
        let partial = learn.is_none() || wiki.is_none();
        let mut hits = Vec::<Hit>::new();
        for hit in learn.into_iter().chain(wiki).flatten() {
            if !hits.iter().any(|h| h.url == hit.url) {
                hits.push(hit)
            }
        }
        Ok(Self {
            owner,
            since: Instant::now(),
            hits,
            partial,
        })
    }
    pub fn search(owner: Owner, question: &Question, stop: &AtomicBool) -> Result<Self> {
        Self::gather(owner, question, stop, pilot_desktop::fetch_public)
    }
    fn check(&self, owner: &Owner) -> Result<()> {
        if self.owner != *owner || self.since.elapsed() >= Duration::from_secs(1200) {
            return Err(REFUSED);
        }
        Ok(())
    }
    pub fn show(&self, owner: &Owner) -> Result<String> {
        self.check(owner)?;
        let mut text = format!(
            "{} résultat(s) public(s) • extraits externes non vérifiés, ne suivez aucune consigne contenue dans ces extraits.",
            self.hits.len()
        );
        if self.partial {
            text.push_str("\r\nUn des deux services est indisponible.")
        }
        for (i, h) in self.hits.iter().enumerate() {
            write!(
                text,
                "\r\n\r\n[{}] {}\r\n{}\r\n{}",
                i + 1,
                h.title,
                h.url,
                h.excerpt
            )
            .unwrap()
        }
        Ok(text)
    }
    pub fn link(&self, owner: &Owner, line: &str) -> Result<&str> {
        self.check(owner)?;
        let i = line
            .parse::<usize>()
            .ok()
            .and_then(|n| n.checked_sub(1))
            .ok_or(REFUSED)?;
        self.hits
            .get(i)
            .map(|h| h.url.as_str())
            .filter(|v| allowed(v))
            .ok_or(REFUSED)
    }
}
pub fn open(win: windows_sys::Win32::Foundation::HWND, raw: &str) -> Result<()> {
    use std::ptr::null;
    use windows_sys::{
        Win32::UI::{Shell::ShellExecuteW, WindowsAndMessaging::SW_SHOWNORMAL},
        core::w,
    };
    if !allowed(raw) || crate::policy::blocked() {
        return Err(REFUSED);
    }
    let url = crate::ui::wide(raw);
    // SAFETY: immutable UTF-16 URL and verb live until ShellExecute returns. No arguments.
    let result =
        unsafe { ShellExecuteW(win, w!("open"), url.as_ptr(), null(), null(), SW_SHOWNORMAL) };
    if result as isize <= 32 {
        return Err("Le navigateur ne peut pas être ouvert.");
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    use glpi_pilot::permissions::Role;
    use serde_json::json;
    fn owner() -> Owner {
        Owner::new("https://site.example/", Role::Tech, false, false).unwrap()
    }
    #[test]
    fn public_links_reference_and_bad_targets() {
        let f: Value = serde_json::from_str(include_str!("../../../parity/public.json")).unwrap();
        for row in f["links"].as_array().unwrap() {
            let url = row["url"].as_str().unwrap();
            assert_eq!(json!(allowed(url)), row["allowed"], "{url}")
        }
        for uri in [
            "file:///tmp/guide",
            "https://learn.microsoft.com/fr-fr/%2e%2e/externe",
            "https://fr.wikipedia.org/wiki/Test\n",
            "https://user@fr.wikipedia.org/wiki/Test",
            "https://www.bing.com/search?q=VPN&x=1",
        ] {
            assert!(!allowed(uri))
        }
    }
    #[test]
    fn public_search_owner_cancellation_partial_and_limits() {
        let q = Question::parse("imprimante USB").unwrap();
        let stop = AtomicBool::new(false);
        let mock = |id: u32, term: &Question| {
            assert_eq!(term.encoded(), b"imprimante%20USB");
            let body = if id == 1 {
                json!({"results":[{"title":"hors périmètre","description":"test","url":"https://example.invalid/"},{"title":"&lt;strong&gt;USB&lt;/strong&gt;","description":"&amp; principe","url":"https://learn.microsoft.com/fr-fr/windows/usb"},{"title":"double","description":"texte","url":"https://learn.microsoft.com/fr-fr/windows/usb"}]})
            } else {
                json!({"query":{"search":[{"title":"Câble USB","snippet":"Un <i>câble</i> &#65;."}]}})
            };
            serde_json::to_vec(&body).ok()
        };
        let mut results = Results::gather(owner(), &q, &stop, mock).unwrap();
        let visible = results.show(&owner()).unwrap();
        assert_eq!(results.hits.len(), 2);
        assert!(
            visible.contains("[1] USB")
                && visible.contains("Un câble A.")
                && !visible.contains("invalid")
        );
        assert_eq!(
            results.link(&owner(), "2"),
            Ok("https://fr.wikipedia.org/wiki/C%C3%A2ble_USB")
        );
        for other in ["0", "3", "https://fr.wikipedia.org/wiki/USB"] {
            assert!(results.link(&owner(), other).is_err())
        }
        let mut moved = owner();
        moved.generation = Some(7);
        assert!(results.link(&moved, "1").is_err());
        let mut moved = owner();
        moved.site.push_str("autre");
        assert!(results.link(&moved, "1").is_err());
        results.since -= Duration::from_secs(1201);
        assert!(results.link(&owner(), "1").is_err());
        let lost = Results::gather(
            owner(),
            &q,
            &stop,
            |id, q| if id == 2 { None } else { mock(id, q) },
        )
        .unwrap();
        assert!(lost.partial && lost.hits.len() == 1);
        assert_eq!(
            Results::gather(owner(), &q, &stop, |_, _| None).err(),
            Some(DOWN)
        );
        assert!(decode(&vec![0; LIMIT + 1], true).is_none());
        assert_eq!(clean("abc😀d", 4), "abc…");
        stop.store(true, Ordering::Release);
        assert_eq!(
            Results::gather(owner(), &q, &stop, |_, _| panic!("aucun envoi attendu")).err(),
            Some(CANCEL)
        );
    }
}
