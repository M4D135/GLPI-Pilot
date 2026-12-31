//! Freshness of a ticket body. A later tab read may replace the displayed
//! detail without replacing evidence about when the main body was read.
use super::*;
use chrono::TimeDelta;
pub(super) mod source;
#[cfg(test)]
mod tests;

const UNAVAILABLE: &str = "La copie hors connexion n’a pas pu être vérifiée.";
const UNKNOWN: &str =
    "La version de cette copie ne peut pas être comparée de façon fiable au relevé courant.";
const CLOSE: &str = "Lecture récente, version à vérifier : la date de dernière modification est connue, mais cette lecture est trop proche de cette modification pour confirmer la version.";
const DATED: &str = "Lecture récente, version à vérifier : une date de dernière modification est disponible, mais elle ne suffit pas à confirmer la version de cette copie.";
const UNDATED: &str = "Lecture récente, version à vérifier : la date de dernière modification est absente ou ne peut pas être interprétée de façon fiable.";

pub(super) fn retained(
    work: &Work<'_>,
    record: &Value,
    old: &Value,
    library: &Value,
    merged: &Value,
) -> Local<Value> {
    let prior = if library["hasContent"] == true
        && instant(&library["readAt"]) == instant(&old["readAt"])
    {
        Entry::metadata(library)
    } else {
        Entry::detail(record, old)
    };
    panels::retained(
        prior.version,
        prior.library,
        &old["readAt"],
        &source::version(work, record)?,
        merged,
    )
}

fn precision(v: &Value) -> TimeDelta {
    if v["precision"] == "seconds" {
        TimeDelta::seconds(1)
    } else {
        TimeDelta::minutes(1)
    }
}
fn trusted_precision(v: &Value) -> bool {
    matches!(v["precision"].as_str(), Some("seconds" | "minutes"))
}
fn past_margin(v: &Value, read: DateTime<FixedOffset>) -> bool {
    instant(&v["modifiedAt"])
        .is_some_and(|modified| read - modified >= precision(v) + TimeDelta::minutes(2))
}

pub(super) fn observe(work: &Work<'_>, personal: &Value, detail: &Value) -> Local<Value> {
    let mut version = source::version(work, personal)?;
    if version.is_null()
        || detail["ticket"]["id"] != personal["id"]
        || detail["ticket"]["url"] != personal["url"]
    {
        return Ok(Value::Null);
    }
    let sections = detail["sections"].as_array().ok_or(BAD)?;
    let read = instant(&detail["readAt"]).ok_or(BAD)?;
    let reliable = version["reliable"] == true
        && instant(&version["observedAt"]).is_some_and(|t| t <= read)
        && past_margin(&version, read);
    version["reliable"] = json!(reliable);
    version["mainReadAt"] = detail["readAt"].clone();
    version["mainReadComplete"] =
        json!(!sections.is_empty() && sections.iter().all(|s| s["data"]["complete"] == true));
    Ok(version)
}

struct Entry<'a> {
    present: bool,
    library: bool,
    version: &'a Value,
    main: &'a Value,
}
impl<'a> Entry<'a> {
    fn metadata(raw: &'a Value) -> Self {
        let version = &raw["version"];
        let library = raw["fromLibrary"] == true;
        let main = if library && version["mainReadAt"].is_null() {
            &raw["readAt"]
        } else {
            &version["mainReadAt"]
        };
        Self {
            present: raw["hasContent"] == true,
            library,
            version,
            main,
        }
    }
    fn detail(personal: &'a Value, detail: &'a Value) -> Self {
        let read = instant(&detail["readAt"]);
        let version = if read.is_some() && read == instant(&personal["lastReadAt"]) {
            &personal["lastReadSource"]
        } else {
            &Value::Null
        };
        Self {
            present: read.is_some(),
            library: false,
            version,
            main: &version["mainReadAt"],
        }
    }
    fn same_context(&self, s: &Value) -> bool {
        !s.is_null()
            && !self.version.is_null()
            && self.version["ticketKey"] == s["ticketKey"]
            && (self.library || s["context"] == self.version["context"])
    }
    fn same_values(&self, s: &Value) -> bool {
        let v = self.version;
        s["modifiedRaw"] == v["modifiedRaw"]
            && instant(&s["modifiedAt"]) == instant(&v["modifiedAt"])
            && s["precision"] == v["precision"]
            && (self.library || s["rowFingerprint"] == v["rowFingerprint"])
    }
    fn current(&self, s: &Value) -> bool {
        self.same_context(s)
            && s["reliable"] == true
            && self.version["reliable"] == true
            && self.version["mainReadComplete"] == true
            && self.same_values(s)
    }
    fn status(
        &self,
        s: &Value,
        now: DateTime<FixedOffset>,
        unavailable: bool,
    ) -> (&'static str, &'static str) {
        if !self.present {
            return if unavailable {
                ("unknown", UNAVAILABLE)
            } else {
                (
                    "missing",
                    "Aucune copie de cette fiche n’est disponible dans les caches locaux.",
                )
            };
        }
        let v = self.version;
        if self.current(s) {
            return (
                "current",
                "La copie correspond à la même version que le relevé. Les onglets non lus restent à charger explicitement.",
            );
        }
        let comparable = self.same_context(s);
        let dated = !v["modifiedAt"].is_null();
        if comparable
            && s["reliable"] == true
            && dated
            && trusted_precision(v)
            && !self.same_values(s)
        {
            return (
                "stale",
                "Le repère de modification ou les valeurs du relevé ont changé depuis cette lecture.",
            );
        }
        if v["mainReadComplete"] == true
            && (comparable || s.is_null())
            && let Some(read) = instant(self.main)
            && now >= read
            && now - read <= TimeDelta::minutes(5)
        {
            let close = !self.library
                && comparable
                && s["reliable"] == true
                && v["reliable"] != true
                && dated
                && trusted_precision(v)
                && instant(&v["observedAt"]).is_some_and(|t| t <= read)
                && !past_margin(v, read);
            return (
                "recent",
                if close {
                    CLOSE
                } else if !s["modifiedAt"].is_null() || dated {
                    DATED
                } else {
                    UNDATED
                },
            );
        }
        (
            "unknown",
            if unavailable {
                UNAVAILABLE
            } else if v["mainReadComplete"] == false {
                "La lecture principale est incomplète ; une nouvelle lecture reste nécessaire."
            } else {
                UNKNOWN
            },
        )
    }
}

pub(super) fn prefer_library(
    work: &Work<'_>,
    personal: &Value,
    cached: &Value,
    library: &Value,
) -> Local<bool> {
    if work.role == Role::User {
        return Err(DENIED);
    }
    let offered = Entry::metadata(library);
    if !offered.present {
        return Ok(false);
    }
    let kept = if cached.get("hasContent").is_some() {
        Entry::metadata(cached)
    } else {
        Entry::detail(personal, cached)
    };
    if !kept.present {
        return Ok(true);
    }
    let (a, b) = (instant(kept.main), instant(offered.main));
    if let (Some(a), Some(b)) = (a, b) {
        return Ok(b > a);
    }
    // A legacy personal receipt with no known main-body date can only
    // be displaced by a verified, strictly newer source version.
    let old = kept.version;
    let new = offered.version;
    if a.is_some()
        || b.is_none()
        || old["reliable"] != true
        || new["reliable"] != true
        || !trusted_precision(old)
        || !trusted_precision(new)
        || old["modifiedRaw"] == new["modifiedRaw"]
    {
        return Ok(false);
    }
    let Some((before, after)) = instant(&old["modifiedAt"]).zip(instant(&new["modifiedAt"])) else {
        return Ok(false);
    };
    let source = source::version(work, personal)?;
    Ok(old["ticketKey"] == source["ticketKey"]
        && old["context"] == source["context"]
        && offered.current(&source)
        && after - before >= precision(old))
}

pub(super) fn describe(
    work: &Work<'_>,
    historical: bool,
    personal: &Value,
    detail: &Value,
    library: &Value,
    unavailable: bool,
) -> Local<Value> {
    let s = source::version(work, personal)?;
    let prior = instant(&library["readAt"]);
    let entry = if prior.is_some()
        && prior == instant(&detail["readAt"])
        && library["hasContent"] == true
    {
        Entry::metadata(library)
    } else {
        Entry::detail(personal, detail)
    };
    let (state, reason) = entry.status(&s, work.now, unavailable);
    let automatic = !historical
        && work
            .file
            .is_none_or(|f| !f.test_mode && !f.cached && f.browser.is_some())
        && !matches!(state, "recent" | "current");
    let v = entry.version;
    Ok(
        json!({"state":state,"hasContent":entry.present,"autoRead":automatic,"reason":reason,
        "readAt":entry.main,"sourceModifiedAt":s["modifiedAt"],"sourceModifiedRaw":s["modifiedRaw"].as_str().unwrap_or_default(),
        "cachedModifiedAt":v["modifiedAt"],"cachedModifiedRaw":v["modifiedRaw"].as_str().unwrap_or_default(),
        "sourceObservedAt":s["observedAt"],"sourceToken":source::token(&s)?}),
    )
}
