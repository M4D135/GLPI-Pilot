//! Only the address typed in the native window may establish an installation.
//! Navigation within it never implicitly changes the root or the requested id.
use glpi_pilot::connector::{self, Criterion, SearchMode};
use url::Url;

#[derive(Clone, Debug)]
pub struct Site(Url);

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Page {
    List,
    Ticket(u64),
    Portal,
}

fn raw_safe(value: &str) -> bool {
    !value.is_empty()
        && value.len() <= 8192
        && !value
            .chars()
            .any(|c| c.is_control() || c.is_whitespace() || c == '\\')
        && !value
            .split(['?', '#'])
            .next()
            .unwrap_or_default()
            .contains('@')
}
fn path_safe(value: &str) -> bool {
    !value.contains("//")
        && value.split('/').all(|segment| {
            !matches!(segment, "." | "..")
                && segment
                    .bytes()
                    .all(|c| c.is_ascii_alphanumeric() || b"-_.".contains(&c))
        })
}
impl Site {
    pub fn parse(raw: &str) -> Option<Self> {
        let raw = raw.trim();
        let authority = raw.strip_prefix("https://")?;
        if !raw_safe(raw) || authority.starts_with('/') || raw.contains(['?', '#', '%']) {
            return None;
        }
        let path = authority.split_once('/').map_or("", |(_, p)| p);
        if path.starts_with('/') || !path_safe(path) {
            return None;
        }
        let mut url = Url::parse(raw).ok()?;
        if url.host_str().is_none() || !url.username().is_empty() || url.password().is_some() {
            return None;
        }
        if !url.path().ends_with('/') {
            url.path_segments_mut().ok()?.push("");
        }
        Some(Self(url))
    }
    pub fn home(&self) -> &str {
        self.0.as_str()
    }
    pub fn origin(&self) -> String {
        self.0.origin().ascii_serialization()
    }
    pub fn list(&self, query: &str) -> String {
        let criteria = if query.trim().is_empty() {
            vec![]
        } else {
            vec![Criterion {
                field: "1".into(),
                operator: "contains".into(),
                value: query.trim().into(),
                link: "AND".into(),
                group: 0,
            }]
        };
        format!(
            "{}front/ticket.php?{}",
            self.home(),
            connector::search_pairs(SearchMode::Recent, 0, &criteria).join("&")
        )
    }
    #[cfg(windows)]
    pub fn create(&self) -> String {
        format!("{}front/ticket.form.php", self.home())
    }
    pub fn ticket(&self, id: u64) -> String {
        format!("{}front/ticket.form.php?id={id}", self.home())
    }
    pub fn classify(&self, raw: &str) -> Option<Page> {
        if !raw_safe(raw) || !raw.starts_with(self.home()) {
            return None;
        }
        let path = raw.split(['?', '#']).next()?;
        if !path_safe(path.strip_prefix(self.home())?)
            || path.starts_with(&format!("{}/", self.home()))
        {
            return None;
        }
        let url = Url::parse(raw).ok()?;
        if url.origin() != self.0.origin() {
            return None;
        }
        Some(match url.path().strip_prefix(self.0.path())? {
            "front/ticket.php" => Page::List,
            "front/ticket.form.php" => {
                let mut pairs = url.query_pairs();
                let Some((key, value)) = pairs.next() else {
                    return Some(Page::Portal);
                };
                if key != "id"
                    || pairs.next().is_some()
                    || !value.bytes().all(|c| c.is_ascii_digit())
                    || value.starts_with('0')
                {
                    return Some(Page::Portal);
                }
                Page::Ticket(connector::read_id(&value).ok()?)
            }
            _ => Page::Portal,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn root_is_a_directory() {
        let s = Site::parse("https://ExAmple.org:443/glpi").unwrap();
        assert_eq!(s.home(), "https://example.org/glpi/");
        assert_eq!(s.classify(&s.ticket(73)), Some(Page::Ticket(73)));
        assert_eq!(s.classify(&s.list("été &x=y")), Some(Page::List));
        assert!(s.list("été &x=y").ends_with("%C3%A9t%C3%A9%20%26x%3Dy"));
    }
    #[test]
    fn reject_ambiguous_installations() {
        for value in [
            "http://a",
            "https://a?x",
            "https://a/f#x",
            "https://a/p/../g",
            "https://a/g%2f",
            "https://u@a/",
            "https://a\\b",
            "https:///x",
            "https://a//x",
            "file:///",
        ] {
            assert!(Site::parse(value).is_none(), "{value}");
        }
    }
    #[test]
    fn no_scope_drift() {
        let s = Site::parse("https://a/g/").unwrap();
        for url in [
            "https://a/g",
            "https://a/g2/",
            "https://a:444/g/",
            "https://a.example/g/",
            "https://a/g/../x",
            "https://a/g/%2f",
            "https://a/g//x",
            "https://a/g/./front/ticket.php",
            "https://a@g/g/",
        ] {
            assert!(s.classify(url).is_none(), "{url}");
        }
    }
    #[test]
    fn refuse_ambiguous_identity() {
        let s = Site::parse("https://a/").unwrap();
        for arg in [
            "id=01",
            "id=0",
            "id=1&id=2",
            "id=1&action=delete",
            "id=-1",
            "id=1+2",
            "iD=3",
            "id=18446744073709551616",
        ] {
            assert!(!matches!(
                s.classify(&format!("{}front/ticket.form.php?{arg}", s.home())),
                Some(Page::Ticket(_))
            ));
        }
    }
}
