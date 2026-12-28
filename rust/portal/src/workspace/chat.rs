//! Manually edited, site-bound technical profile. No transcript is persisted.
use super::*;
const INVALID_CHAT: &str = "Vérifiez le nom (80 caractères), le contexte (3 000) et les règles (3 000). N’indiquez aucun secret.";
const CHANGED: &str = "Le profil technique a changé. Rechargez-le.";
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Chat {
    site: String,
    revision: u64,
    name: String,
    context: String,
    rules: String,
}
pub(super) fn clean(s: &str, limit: usize) -> Result<String> {
    let s = s
        .replace("\r\n", "\n")
        .replace(['\r', '\u{85}', '\u{2028}', '\u{2029}'], "\n");
    let s = s.trim();
    let normalized = glpi_pilot::context::plain(s);
    if s.encode_utf16().count() > limit
        || s.chars().any(|c| {
            c.is_control() && !matches!(c, '\n' | '\t')
                || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}')
        })
        || [
            "password=",
            "mot de passe :",
            "bearer ",
            "api_key",
            "api-key",
            "-----begin ",
            "token=",
            "jeton=",
        ]
        .iter()
        .any(|v| normalized.contains(v))
    {
        return Err(INVALID_CHAT);
    }
    Ok(s.into())
}
impl Chat {
    fn normalized(&self) -> Result<Self> {
        let name = clean(&self.name, 80)?;
        if self.revision == 0 || name.is_empty() || name.contains(['\n', '\t']) {
            return Err(INVALID_CHAT);
        }
        Ok(Self {
            site: self.site.clone(),
            revision: self.revision,
            name,
            context: clean(&self.context, 3000)?,
            rules: clean(&self.rules, 3000)?,
        })
    }
    pub fn edit(&self, input: &str) -> Result<Self> {
        #[derive(Deserialize)]
        #[serde(deny_unknown_fields)]
        struct Draft {
            revision: u64,
            name: String,
            context: String,
            rules: String,
        }
        let d: Draft = serde_json::from_str(input).map_err(|_| INVALID_CHAT)?;
        if d.revision != self.revision {
            return Err(CHANGED);
        }
        let next = Self {
            site: self.site.clone(),
            revision: self.revision.checked_add(1).ok_or(CHANGED)?,
            name: d.name,
            context: d.context,
            rules: d.rules,
        }
        .normalized()?;
        if (&next.name, &next.context, &next.rules) == (&self.name, &self.context, &self.rules) {
            return Err("Profil inchangé.");
        }
        Ok(next)
    }
    pub fn form(&self) -> String {
        serde_json::json!({"revision":self.revision,"name":self.name,"context":self.context,"rules":self.rules}).to_string()
    }
    pub fn summary(&self) -> String {
        format!(
            "Chat technique • {} • R{}\r\nContexte • {}\r\nRègles • {}\r\nAppliqué uniquement à la génération locale sur fiche, pour ce site et cet utilisateur Windows.",
            self.name, self.revision, self.context, self.rules
        )
    }
    pub fn configured(&self) -> bool {
        !self.context.is_empty() || !self.rules.is_empty() || self.name != "Chat technique"
    }
    pub fn enrich(&self, prompt: &mut Vec<u8>) -> Result<()> {
        if !self.configured() {
            return Ok(());
        }
        let mut v: serde_json::Value = serde_json::from_slice(prompt).map_err(|_| INVALID_CHAT)?;
        if !v["fiche"].is_string() || !v["question"].is_string() || !v["titre"].is_string() {
            return Err(INVALID_CHAT);
        }
        v["préférences de rédaction"] =
            serde_json::json!({"nom":self.name,"contexte":self.context,"règles":self.rules});
        let data = v
            .to_string()
            .replace('<', "\\u003c")
            .replace('>', "\\u003e");
        if data.len() > 8192 {
            return Err(
                "Ensemble fiche, question et préférences trop long. Raccourcissez le contexte ou la question.",
            );
        }
        *prompt = data.into_bytes();
        Ok(())
    }
}
impl Store {
    pub fn chat(&self, role: Role) -> Result<Chat> {
        require(role, false)?;
        let p = self.root.join("chat-tech.v1");
        let value: Chat = if p.try_exists().map_err(|_| IO)? {
            decode(&p)?
        } else {
            Chat {
                site: self.data.site.clone(),
                revision: 1,
                name: "Chat technique".into(),
                context: String::new(),
                rules: String::new(),
            }
        };
        if value.site != self.data.site || value.normalized()? != value {
            return Err(INVALID_CHAT);
        }
        Ok(value)
    }
    pub fn save_chat(&self, role: Role, old: &Chat, next: &Chat) -> Result<()> {
        if &self.chat(role)? != old
            || next.site != old.site
            || old.revision.checked_add(1) != Some(next.revision)
            || next.normalized()? != *next
        {
            return Err(CHANGED);
        }
        team::write(&self.root.join("chat-tech.v1"), &sealed(next)?, true)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn technical_profile_never_crosses_user_or_site_and_preserves_the_evidence() {
        let fixture: serde_json::Value =
            serde_json::from_str(include_str!("../../../parity/conversation.json")).unwrap();
        let cases = fixture["chat"].as_array().unwrap();
        assert_eq!(cases.len(), 7);
        let root = std::env::temp_dir().join(format!("GLPI chat {}", team::guid().unwrap()));
        std::fs::create_dir(&root).unwrap();
        {
            let store = Store::open(&root, "https://one.example/", Role::Tech).unwrap();
            let old = store.chat(Role::Tech).unwrap();
            let mut first = None;
            for sample in cases {
                let input = serde_json::json!({"revision":1,"name":sample["name"],"context":sample["context"],"rules":sample["rules"]});
                let result = old.edit(&input.to_string());
                assert_eq!(result.is_ok(), sample["valid"].as_bool().unwrap());
                if let Ok(p) = result {
                    let e = &sample["expected"];
                    assert_eq!(p.name, e["Name"]);
                    assert_eq!(p.context, e["Context"]);
                    assert_eq!(p.rules, e["Rules"]);
                    first.get_or_insert(p);
                }
            }
            let p = first.unwrap();
            assert!(store.save_chat(Role::User, &old, &p).is_err());
            store.save_chat(Role::Tech, &old, &p).unwrap();
            assert_eq!(store.chat(Role::Tech).unwrap(), p);
            assert!(store.save_chat(Role::Admin, &old, &p).is_err());
            assert!(store.chat(Role::User).is_err());
            let other = Store::open(&root, "https://two.example/", Role::Tech).unwrap();
            assert!(other.save_chat(Role::Tech, &old, &p).is_err());
            let mut raw = br#"{"titre":"Cas","question":"Essai","fiche":"Preuve"}"#.to_vec();
            p.enrich(&mut raw).unwrap();
            let v: serde_json::Value = serde_json::from_slice(&raw).unwrap();
            assert_eq!(v["fiche"], "Preuve");
            assert_eq!(v["question"], "Essai");
            assert_eq!(v["préférences de rédaction"]["nom"], p.name);
            let mut huge = p.clone();
            huge.rules = "œ".repeat(3001);
            assert!(huge.normalized().is_err());
            huge.rules = "😄".repeat(1400);
            huge.context = huge.rules.clone();
            assert!(huge.enrich(&mut raw).is_err());
        }
        std::fs::remove_dir_all(root).unwrap()
    }
}
