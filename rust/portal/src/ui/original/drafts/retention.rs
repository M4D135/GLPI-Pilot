//! Only the prefix of superseded versions is eligible. The latest version
//! always survives, as do all entries outside the current authorized list.
use super::*;

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Selection {
    visibility: String,
    days: u64,
    receipt: Option<String>,
    observed: Option<u64>,
}

#[derive(Default, Serialize)]
struct Size {
    count: usize,
    bytes: usize,
    oldest: Option<u64>,
}
impl Size {
    fn add(&mut self, version: &Draft) {
        self.count += 1;
        self.bytes += version.text.len();
        self.oldest = Some(
            self.oldest
                .map_or(version.modified, |v| v.min(version.modified)),
        );
    }
}

pub(in crate::ui::original) fn storage(
    root: &Path,
    scope: &str,
    action: &str,
    payload: &Value,
    allowed: impl Fn(u64) -> bool,
) -> Result<Value> {
    storage_at(root, scope, action, payload, allowed, now()?)
}

fn storage_at(
    root: &Path,
    scope: &str,
    action: &str,
    payload: &Value,
    allowed: impl Fn(u64) -> bool,
    at: u64,
) -> Result<Value> {
    let p: Selection = decode(payload)?;
    visibility(&p.visibility)?;
    if !matches!(p.days, 7 | 30 | 90 | 180 | 365) {
        return Err(INVALID);
    }
    let observed = match (action, p.observed, p.receipt.as_deref()) {
        ("retention.preview", None, None) => at,
        ("retention.apply", Some(t), Some(_)) if t <= at && at - t <= 600 => t,
        _ => return Err(STALE),
    };
    let cutoff = observed.saturating_sub(p.days * 86400);
    let lock = Locked::open(root, scope)?;
    let mut bucket = lock.read(&p.visibility)?;
    let (mut current, mut older, mut eligible) =
        (Size::default(), Size::default(), Size::default());
    let mut plan = BTreeMap::new();
    for (&id, h) in &bucket.data.entries {
        let Some((latest, previous)) = h.versions.split_last() else {
            continue;
        };
        if !allowed(id) {
            continue;
        }
        current.add(latest);
        for old in previous {
            older.add(old);
        }
        let count = previous
            .iter()
            .take_while(|d| d.modified < cutoff)
            .inspect(|d| eligible.add(d))
            .count();
        // Keep the remaining version chain contiguous even after clock rollback.
        plan.insert(id, count);
    }
    let stamp = crate::hash(
        serde_json::to_vec(&(
            &lock.hash,
            &bucket.source,
            &p.visibility,
            observed,
            p.days,
            &plan,
        ))
        .map_err(|_| FAILED)?,
    );
    let apply = action == "retention.apply";
    if apply {
        if p.receipt.as_deref() != Some(&stamp) || eligible.count == 0 {
            return Err(STALE);
        }
        for (id, count) in plan {
            let history = bucket.data.entries.get_mut(&id).ok_or(STALE)?;
            history.versions.drain(..count);
        }
        bucket.persist(&lock, &p.visibility)?;
    }
    check(lock.epoch)?;
    Ok(
        json!({"current":current,"older":older,"eligible":eligible,"observed":observed,"receipt":stamp,"applied":apply}),
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn retention_requires_an_unchanged_preview_and_keeps_each_current_draft() {
        let dir = std::env::temp_dir().join(format!("glpi-versions-{}", team::guid().unwrap()));
        let later = now().unwrap() + 100 * 86400;
        let save = |scope: &str, id, kind: &str, n| {
            call(
                &dir,
                scope,
                "save",
                &json!({"ticket":id,"visibility":kind,"start":0,"end":0,"text":"é","expected":n}),
            )
            .unwrap();
        };
        for (s, id, v) in [
            ("A", 1, "private"),
            ("A", 2, "private"),
            ("B", 1, "private"),
            ("A", 1, "public"),
        ] {
            for n in 0..3 {
                save(s, id, v, n)
            }
        }
        let preview = || {
            storage_at(
                &dir,
                "A",
                "retention.preview",
                &json!({"visibility":"private","days":30}),
                |i| i == 1,
                later,
            )
            .unwrap()
        };
        let confirm = |v: &Value, t, wide| {
            storage_at(
                &dir,
                "A",
                "retention.apply",
                &json!({"visibility":"private","days":30,"receipt":v["receipt"],"observed":v["observed"]}),
                |id| wide || id == 1,
                t,
            )
        };
        let first = preview();
        assert_eq!(first["current"]["count"], 1);
        assert_eq!(first["older"]["bytes"], 4);
        assert_eq!(first["eligible"]["count"], 2);
        assert!(confirm(&first, later, true).is_err());
        assert!(confirm(&first, later + 601, false).is_err());
        save("A", 1, "private", 3);
        assert!(confirm(&first, later, false).is_err());
        let next = preview();
        assert_eq!(confirm(&next, later, false).unwrap()["applied"], true);
        assert!(confirm(&next, later, false).is_err());
        assert_eq!(preview()["eligible"]["count"], 0);
        for (scope, id, kind, size) in [
            ("A", 1, "private", 1),
            ("A", 2, "private", 3),
            ("B", 1, "private", 3),
            ("A", 1, "public", 3),
        ] {
            let rows = call(
                &dir,
                scope,
                "versions",
                &json!({"ticket":id,"visibility":kind}),
            )
            .unwrap();
            assert_eq!(rows["versions"].as_array().unwrap().len(), size);
        }
        save("A", 1, "private", 4);
        std::fs::remove_dir_all(dir).unwrap();
    }
}
