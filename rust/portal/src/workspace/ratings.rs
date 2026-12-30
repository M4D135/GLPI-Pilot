//! Explicit feedback on a single, verified public solution. Never store text
//! from a question or solution. The decision applies only to that revision.
use super::*;
use crate::{document::hash, library::resolution::Evidence};
use glpi_pilot::context::memory_key;
use std::collections::BTreeMap;
const INVALID_RATING: &str = "Indiquez un ticket et une question de 1 à 600 caractères.";
const FULL: &str = "Limite de 500 avis locaux atteinte. Retirez un avis avant de poursuivre.";
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Ratings {
    site: String,
    version: u64,
    values: BTreeMap<String, bool>,
}
fn identity(site: &str, e: &Evidence, question: &str) -> Result<String> {
    if e.number == 0
        || e.revision < 1
        || e.solution.trim().is_empty()
        || question.encode_utf16().count() > 600
    {
        return Err(INVALID_RATING);
    }
    let folded = memory_key(question);
    if folded.is_empty() {
        return Err(INVALID_RATING);
    }
    let key = serde_json::to_vec(&(site, e.number, e.revision, &e.title, &e.solution, folded))
        .map_err(|_| INVALID)?;
    Ok(hash(key))
}
fn label(v: Option<bool>) -> &'static str {
    match v {
        Some(true) => "utile",
        Some(false) => "sans effet",
        None => "aucun avis",
    }
}
impl Ratings {
    pub(crate) fn reference(&self, e: &Evidence, question: &str) -> Result<String> {
        Ok(format!("avis-{}", identity(&self.site, e, question)?))
    }
    pub(crate) fn value(&self, reference: &str) -> Option<bool> {
        self.values.get(reference.strip_prefix("avis-")?).copied()
    }
    pub(crate) fn withdraw(&mut self, reference: &str) -> Result<()> {
        let id = reference.strip_prefix("avis-").ok_or(INVALID_RATING)?;
        let version = self.version.checked_add(1).ok_or(INVALID)?;
        self.values.remove(id).ok_or(INVALID_RATING)?;
        self.version = version;
        Ok(())
    }
    fn check(&self, site: &str) -> Result<()> {
        if self.site != site
            || self.values.len() > 500
            || self
                .values
                .keys()
                .any(|k| k.len() != 64 || !k.bytes().all(|c| c.is_ascii_hexdigit()))
        {
            return Err(INVALID);
        }
        Ok(())
    }
    pub fn status(&self, e: &Evidence, question: &str) -> Result<String> {
        let id = identity(&self.site, e, question)?;
        Ok(format!(
            "Retour local pour cette question et cette révision • {}.",
            label(self.values.get(&id).copied())
        ))
    }
    pub fn rate(&mut self, e: &Evidence, question: &str, value: Option<bool>) -> Result<bool> {
        let id = identity(&self.site, e, question)?;
        let old = self.values.get(&id).copied();
        if old == value {
            return Ok(false);
        }
        if self.values.len() == 500 && old.is_none() {
            return Err(FULL);
        }
        let next = self.version.checked_add(1).ok_or(INVALID)?;
        if let Some(v) = value {
            self.values.insert(id, v);
        } else {
            self.values.remove(&id);
        }
        self.version = next;
        Ok(true)
    }
}
impl Store {
    pub fn ratings(&self, role: Role) -> Result<Ratings> {
        require(role, false)?;
        let p = self.root.join("retours-solutions.v1");
        let v = if p.try_exists().map_err(|_| IO)? {
            decode(&p)?
        } else {
            Ratings {
                site: self.data.site.clone(),
                version: 0,
                values: BTreeMap::new(),
            }
        };
        v.check(&self.data.site)?;
        Ok(v)
    }
    pub fn save_ratings(&self, role: Role, old: &Ratings, new: &Ratings) -> Result<()> {
        if self.ratings(role)? != *old || old.version.checked_add(1) != Some(new.version) {
            return Err(crate::analytics::STALE);
        }
        new.check(&self.data.site)?;
        team::write(&self.root.join("retours-solutions.v1"), &sealed(new)?, true)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn source(n: u64) -> Evidence {
        Evidence {
            number: n,
            revision: 1,
            title: "Imprimante privée".into(),
            solution: "Solution fictive".into(),
        }
    }
    #[test]
    fn only_a_current_solution_rating_can_be_withdrawn() {
        let mut r = Ratings {
            site: "fixture".into(),
            version: 0,
            values: BTreeMap::new(),
        };
        let e = source(7);
        let id = r.reference(&e, "Imprimante").unwrap();
        assert!(r.rate(&e, "Imprimante", Some(true)).unwrap());
        assert_eq!(r.value(&id), Some(true));
        assert!(!r.rate(&e, "Imprimante", Some(true)).unwrap());
        assert!(r.rate(&e, "Imprimante", Some(false)).unwrap());
        assert_eq!(r.value(&id), Some(false));
        assert!(r.withdraw("avis-inconnu").is_err());
        r.withdraw(&id).unwrap();
        assert_eq!(r.value(&id), None);
        assert!(r.withdraw(&id).is_err());
        assert_eq!(r.version, 3);
    }
    #[test]
    fn reference_631_unicode_keys_and_manual_reversals() {
        let j: serde_json::Value =
            serde_json::from_str(include_str!("../../../parity/feedback.json")).unwrap();
        let mut r = Ratings {
            site: "installation".into(),
            version: 0,
            values: BTreeMap::new(),
        };
        for c in j["cases"].as_array().unwrap() {
            let q = c["q"].as_str().unwrap();
            assert_eq!(memory_key(q), c["fold"]);
            assert_eq!(identity(&r.site, &source(1), q).is_ok(), c["accepted"]);
        }
        for row in j["steps"].as_array().unwrap() {
            let s = source(if row["target"] == "T1" { 1 } else { 2 });
            let changed = r
                .rate(
                    &s,
                    row["question"].as_str().unwrap(),
                    row["works"].as_bool(),
                )
                .unwrap();
            assert_eq!(!changed, row["known"]);
            assert_eq!(r.values.len(), row["total"]);
            assert_eq!(r.values.values().filter(|v| **v).count(), row["positive"])
        }
    }
    #[test]
    fn no_text_persisted_stale_reversal_and_different_source_are_refused() {
        let root = std::env::temp_dir().join(format!("glpi-ratings-{}", team::guid().unwrap()));
        let store = Store::open(&root, "fixture", Role::Tech).unwrap();
        let a = store.ratings(Role::Tech).unwrap();
        let mut b = a.clone();
        let mut e = source(42);
        let q = "Question fictive";
        b.rate(&e, q, Some(true)).unwrap();
        let raw = serde_json::to_string(&b).unwrap();
        for field in [q, &e.solution, &e.title] {
            assert!(!raw.contains(field))
        }
        assert!(store.save_ratings(Role::User, &a, &b).is_err());
        store.save_ratings(Role::Tech, &a, &b).unwrap();
        assert_eq!(store.ratings(Role::Tech).unwrap(), b);
        assert!(store.save_ratings(Role::Tech, &a, &b).is_err());
        assert!(
            b.status(&e, "question FICTIVE !")
                .unwrap()
                .contains("utile")
        );
        e.revision += 1;
        assert!(b.status(&e, q).unwrap().contains("aucun"));
        e.revision -= 1;
        e.solution.push('x');
        assert!(b.status(&e, q).unwrap().contains("aucun"));
        e.solution.pop();
        let mut clean = b.clone();
        assert!(clean.rate(&e, q, None).unwrap());
        store.save_ratings(Role::Tech, &b, &clean).unwrap();
        assert!(store.ratings(Role::Tech).unwrap().values.is_empty());
        drop(store);
        fs::remove_dir_all(root).unwrap()
    }
}
