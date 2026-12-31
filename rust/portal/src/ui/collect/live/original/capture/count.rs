//! Single-page all-status reader. Only the private WebView can supply the
//! count. The visible table, the local replica and the caller never supply it.
use super::*;

const UNKNOWN: &str = "GLPI n’a pas confirmé le total de ce périmètre.";
// Check the owner again on the same document. A count inferred by the generic
// grid reader from the visible row count alone is not authoritative.
const OWNER: &str = r#"(()=>{
 const forms=document.querySelectorAll('form[data-search-itemtype="Ticket"][data-count][data-start]');
 if(forms.length!==1||document.readyState!=='complete'||new URL(location.href).searchParams.get('start')!=='0')return null;
 const f=forms[0];
 return f.dataset.start==='0'&&/^\d{1,10}$/.test(f.dataset.count)?Number(f.dataset.count):null;
})()"#;

impl Reader {
    pub(in crate::ui) fn verified_titles(&self) -> &[Entry] {
        self.session.run.entries()
    }
}
fn validate(rows: usize, total: Option<usize>, more: bool, owner: Option<u64>) -> Result<u32> {
    let total = total.filter(|n| *n <= i32::MAX as usize).ok_or(UNKNOWN)?;
    if owner != Some(total as u64)
        || rows > total
        || more != (rows < total)
        || rows == 0 && total > 0
    {
        return Err(UNKNOWN);
    }
    Ok(total as u32)
}
impl IndexRead {
    pub(in crate::ui) fn first_count(
        &mut self,
        reader: &Reader,
        account: impl FnOnce(&Browser) -> bool,
    ) -> Result<Option<u32>> {
        if self.epoch != reader.epoch
            || !reader.valid()
            || self.run.scope != reader.session.scope
            || self.run.run.step() != Step::Index(0)
        {
            return Err(LOST);
        }
        let address = self.run.address(&self.browser.site);
        let Some((phase, scan)) = self.run.next_scan(&self.browser, &address)? else {
            return Ok(None);
        };
        let Scan::Page {
            view,
            total,
            more,
            limited: false,
            treatment: false,
            scope,
            detail: None,
        } = scan
        else {
            if matches!(scan, Scan::Busy) {
                self.run.accept(phase, Scan::Busy)?;
                return Ok(None);
            }
            return Err(UNKNOWN);
        };
        if phase != "landing" || Some(&scope) != self.run.scope.as_ref() {
            return Err(LOST);
        }
        let rows = view.table.as_ref().ok_or(UNKNOWN)?.rows.len();
        let owner = self
            .browser
            .read_objects(OWNER.into())
            .and_then(|v| v.as_u64());
        let count = validate(rows, total, more, owner)?;
        if let Some(limits) = self.run.limits {
            limits.check(1, rows, total, more)?;
        }
        if self.browser.read_objects(SCOPE.into()) != Some(json!(scope))
            || !account(&self.browser)
            || !reader.valid()
            || !self.browser.at(&address)
            || self.browser.current() != self.run.revision
        {
            return Err(LOST);
        }
        Ok(Some(count))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn library_total_requires_a_native_count_and_consistent_first_page() {
        assert_eq!(validate(0, Some(0), false, Some(0)), Ok(0));
        assert_eq!(validate(2, Some(95), true, Some(95)), Ok(95));
        assert_eq!(validate(2, Some(2), false, Some(2)), Ok(2));
        for (rows, n, more, owner) in [
            (0, None, false, None),
            (0, Some(1), true, Some(1)),
            (2, Some(1), false, Some(1)),
            (2, Some(3), false, Some(3)),
            (2, Some(2), true, Some(2)),
            (1, Some(1), false, None),
            (1, Some(1), false, Some(4)),
            (1, Some(2147483648), true, Some(2147483648)),
        ] {
            assert_eq!(validate(rows, n, more, owner), Err(UNKNOWN));
        }
    }
}
