//! The secondary controller is always read-only. Query fields originate in
//! the native GLPI search form. No navigation target is accepted from the UI.
use super::*;
const ACCOUNT: &str = r#"(()=>{
 if(document.readyState!=='complete'||document.querySelector('input[type=password],input[autocomplete=one-time-code]'))return null;
 const chrome=e=>!e.closest('main,#itil-form,#tabsbody,.timeline-item,.h_item,.rich_text_container,.search-results');
 const menus=[...document.querySelectorAll('#header_top,.user-menu,.user-dropdown,[data-testid=user-menu]')].filter(e=>chrome(e)&&e.getClientRects().length);
 const ids=menus.flatMap(e=>[e,...e.querySelectorAll('.user-name,.dropdown-header,[data-testid=user-name]')].filter(chrome))
    .flatMap(e=>[e.dataset.userId,e.dataset.usersId]).filter(Boolean);
 const recursive=[...document.querySelectorAll('input[name=active_entity_recursive],select[name=active_entity_recursive]')]
    .filter(chrome).filter(e=>!['checkbox','radio'].includes(e.type)||e.checked).map(e=>e.value).sort();
 if(ids.length>30||recursive.length>8||ids.some(i=>!/^[1-9]\d{0,19}$/.test(i))||recursive.some(r=>!/^[01]$/.test(r)))return null;
 return [[...new Set(ids)],recursive];
})()"#;
pub(super) fn account(browser: &Browser) -> Local<(String, bool)> {
    let v = browser.read_objects(ACCOUNT.into()).ok_or(LOST)?;
    let ids = v[0].as_array().filter(|v| v.len() <= 1).ok_or(LOST)?;
    if !v[1].is_array() {
        return Err(LOST);
    }
    Ok((hash(v.to_string()), !ids.is_empty()))
}
fn same(browser: &Browser, b: &Binding) -> bool {
    browser.site.home() == b.home
        && account(browser).is_ok_and(|(key, durable)| key == b.account && durable == b.durable)
}
// A missing, ambiguous or unsupported native search is never replayed.
// Retain at most the ordinary search controls until this private GET ends.
const PREVIOUS: &str = r#"(()=>{
 if(document.readyState!=='complete'||!location.pathname.endsWith('/front/ticket.php'))return null;
 const forms=[...document.querySelectorAll('form[name="searchformticket"],form[name="searchformTicket"],form.search-form-container')].filter(f=>{
    const u=new URL(f.getAttribute('action')||location.href,document.baseURI);
    return f.method.toLowerCase()==='get'&&u.origin===location.origin&&u.pathname===location.pathname&&!u.hash&&!u.username&&!u.password;
 });
 if(forms.length!==1)return null;
 const form=forms[0];
 const reset=[...form.querySelectorAll('a.search-reset[href],a.reset-search[href]')].filter(a=>{
    const u=new URL(a.href);
    return u.origin===location.origin&&u.pathname===location.pathname&&u.search==='?reset=reset'&&!u.hash;
 });
 if(reset.length!==1)return null;
 const fields=[],seen=new Set(),allowed=k=>/^(?:criteria\[\d{1,3}\]\[(?:field|searchtype|value|link)\](?:\[\])?|is_deleted|as_map|browse|savedsearches_id|start|sort(?:\[\d{1,3}\])?|order(?:\[\d{1,3}\])?|nodefault)$/.test(k);
 for(const e of form.elements){
    const k=e.name;
    if(!k||['button','submit','reset','password','file'].includes(e.type)||(['radio','checkbox'].includes(e.type)&&!e.checked))continue;
    if(!allowed(k)){
        if(/^(?:meta)?criteria\[/.test(k))return null;
        continue;
    }
    const values=e instanceof HTMLSelectElement?[...e.selectedOptions].map(o=>o.value):[e.value];
    for(const v of values)fields.push([k,v]);
    seen.add(k);
 }
 for(const [k,v] of new URL(location.href).searchParams)if(!seen.has(k)&&allowed(k))fields.push([k,v]);
 if(fields.length>500||!fields.some(([k])=>k==='criteria[0][field]')||fields.some(([,v])=>v.length>1024))return null;
 return fields;
})()"#;
fn allowed(name: &str) -> bool {
    if matches!(
        name,
        "is_deleted"
            | "as_map"
            | "browse"
            | "savedsearches_id"
            | "start"
            | "sort"
            | "order"
            | "nodefault"
    ) {
        return true;
    }
    let Some((head, rest)) = name.split_once('[') else {
        return false;
    };
    let Some((number, tail)) = rest.split_once(']') else {
        return false;
    };
    if !(1..=3).contains(&number.len()) || !number.bytes().all(|i| i.is_ascii_digit()) {
        return false;
    }
    match head {
        "sort" | "order" => tail.is_empty(),
        "criteria" => matches!(
            tail,
            "[field]" | "[value]" | "[value][]" | "[searchtype]" | "[link]"
        ),
        _ => false,
    }
}
type Fields = Vec<[String; 2]>;
fn previous(browser: &Browser) -> Option<Fields> {
    let fields: Fields = serde_json::from_value(browser.read_objects(PREVIOUS.into())?).ok()?;
    if fields.len() > 500
        || !fields.iter().any(|[key, _]| key == "criteria[0][field]")
        || fields
            .iter()
            .any(|[key, v]| !allowed(key) || v.len() > 4096 || v.chars().any(char::is_control))
    {
        return None;
    }
    Some(fields)
}
fn target(site: &Site, fields: &Fields) -> Option<String> {
    let mut query = url::form_urlencoded::Serializer::new(String::new());
    query.append_pair("reset", "reset");
    for [key, v] in fields {
        if !allowed(key) {
            return None;
        }
        query.append_pair(key, v);
    }
    let url = format!("{}front/ticket.php?{}", site.home(), query.finish());
    (url.len() <= 8192 && site.classify(&url) == Some(crate::site::Page::List)).then_some(url)
}
pub(super) struct Restore {
    browser: Browser,
    expected: Fields,
    address: String,
    deadline: Instant,
}
impl Restore {
    fn begin(c: &Connection, expected: Fields) -> Option<Self> {
        let address = target(&c.browser.site, &expected)?;
        let browser = c.browser.ticket_view(Parent(c.frame.0)).ok()?;
        browser.go(&address).ok()?;
        Some(Self {
            browser,
            expected,
            address,
            deadline: Instant::now() + Duration::from_secs(8),
        })
    }
    fn advance(&self, b: &Binding) -> Option<bool> {
        if Instant::now() >= self.deadline {
            return Some(false);
        }
        let _ = self.browser.take();
        if !self.browser.at(&self.address) {
            return None;
        }
        Some(same(&self.browser, b) && previous(&self.browser).as_ref() == Some(&self.expected))
    }
}
impl Connection {
    pub(super) fn begin_total(&mut self, id: &str, binding: Binding) -> Local<()> {
        if self.request.is_some()
            || self.ticket.is_some()
            || self.capture.is_some()
            || self.counting.is_some()
            || !self.ticket_ready()
        {
            return Err(LOST);
        }
        let prior = previous(&self.browser);
        let private = self
            .browser
            .ticket_view(Parent(self.frame.0))
            .map_err(|_| FAILED)?;
        if !self.ticket_ready()
            || !same(&self.browser, &binding)
            || self.reader.identity(&self.browser)? != binding.scope
        {
            return Err(CHANGED);
        }
        let scan = self.reader.index_read(private)?;
        self.counting = Some(Box::new(Counting {
            binding,
            scan: Some(scan),
            prior,
            restore: None,
            outcome: None,
        }));
        self.request = Some(id.into());
        self.idle = Instant::now();
        Ok(())
    }
    pub(in super::super) fn advance_total(&mut self) -> Local<Option<Value>> {
        let mut state = self.counting.take().ok_or(LOST)?;
        let result = state.advance(self);
        self.counting = Some(state);
        self.idle = Instant::now();
        result
    }
}
impl Counting {
    fn advance(&mut self, c: &Connection) -> Local<Option<Value>> {
        if self.binding.epoch != policy::generation()
            || self.binding.revision != c.revision
            || c.browser.current() != c.active
            || !c.reader.valid()
        {
            return Err(CHANGED);
        }
        if let Some(scan) = &mut self.scan {
            let Some(total) = scan.first_count(&c.reader, |page| same(page, &self.binding))? else {
                return Ok(None);
            };
            self.scan = None;
            if !c.ticket_ready()
                || !same(&c.browser, &self.binding)
                || c.reader.identity(&c.browser)? != self.binding.scope
            {
                return Err(CHANGED);
            }
            self.outcome = Some((
                self.binding
                    .observe(c.browser.site.home(), true, false, Some(total), now())
                    .ok_or(UNKNOWN)?,
                false,
            ));
            if let Some(before) = self.prior.take()
                && previous(&c.browser).as_ref() == Some(&before)
                && let Some(view) = Restore::begin(c, before)
            {
                self.restore = Some(view);
                return Ok(None);
            }
        } else if let Some(restore) = &self.restore {
            let Some(restored) = restore.advance(&self.binding) else {
                return Ok(None);
            };
            self.outcome.as_mut().ok_or(UNKNOWN)?.1 = restored;
            self.restore = None;
        } else {
            return Err(LOST);
        }
        // A private completion sentinel consumed by live_tick. No browser
        // response is ever handed to the application page.
        Ok(Some(Value::Null))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn library_total_restores_only_search_fields_on_the_same_installation() {
        let site = Site::parse("https://glpi.invalid/support").unwrap();
        let data = vec![
            ["criteria[0][field]".into(), "12".into()],
            ["criteria[0][value]".into(), "x&add=1#test".into()],
        ];
        let url = target(&site, &data).unwrap();
        assert!(url.starts_with("https://glpi.invalid/support/front/ticket.php?reset=reset&"));
        assert!(!url.contains("&add="));
        for name in [
            "_glpi_csrf_token",
            "action",
            "add",
            "update",
            "sort[]",
            "criteria[0][redirect]",
            "criteria[0099][field]",
            "url",
        ] {
            assert!(target(&site, &vec![[name.into(), String::new()]]).is_none());
        }
    }
}
