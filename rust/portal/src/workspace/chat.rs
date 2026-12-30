//! Two manual profiles with a shared context and a per-turn audience boundary. No transcript is persisted.
use super::*;
const INVALID_CHAT: &str = "Vérifiez le contexte commun (4 000 caractères), les noms (80), les contextes et les règles (3 000 chacun). N’indiquez aucun secret.";
const CHANGED: &str = "La configuration des chats a changé. Rechargez-le.";
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Chat {
    site: String,
    revision: u64,
    name: String,
    context: String,
    rules: String,
    #[serde(default)]
    main_context: String,
    #[serde(default)]
    user: ProfileText,
}
const TECH_RULES: &str = "Répondez à un technicien ou administrateur. Cherchez les cas pertinents, comparez les actions et résultats documentés, expliquez les vérifications et citez les sources. Distinguez une proposition, une action effectuée et une résolution confirmée.";
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct ProfileText {
    name: String,
    context: String,
    rules: String,
}
impl Default for ProfileText {
    fn default() -> Self {
        Self{name:"Assistance utilisateurs".into(),context:String::new(),rules:"Répondez avec des mots simples et des étapes courtes. Adaptez les explications à un utilisateur. Appuyez-vous sur les sources autorisées et signalez clairement quand le service informatique doit intervenir.".into()}
    }
}
impl ProfileText {
    fn normalized(&self) -> Result<Self> {
        let name = clean(&self.name, 80)?;
        if name.is_empty() || name.contains(['\n', '\t']) {
            return Err(INVALID_CHAT);
        }
        Ok(Self {
            name,
            context: clean(&self.context, 3000)?,
            rules: clean(&self.rules, 3000)?,
        })
    }
}
#[derive(Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct Configuration {
    revision: u64,
    main_context: String,
    technical: ProfileText,
    user: ProfileText,
}
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Snapshot {
    revision: u64,
    audience: &'static str,
    name: String,
    main_context: String,
    context: String,
    rules: String,
    strict_evidence: bool,
    fingerprint: String,
}
impl Snapshot {
    pub fn summary(&self) -> String {
        format!(
            "{} • {} • R{}\r\nContexte commun • {}\r\nContexte du chat • {}\r\nRègles • {}\r\nLes réponses restent limitées aux sources autorisées.",
            if self.audience == "user" {
                "Chat demandeur"
            } else {
                "Chat technique"
            },
            self.name,
            self.revision,
            self.main_context,
            self.context,
            self.rules
        )
    }
    pub fn enrich(&self, prompt: &mut Vec<u8>) -> Result<()> {
        let mut v: serde_json::Value = serde_json::from_slice(prompt).map_err(|_| INVALID_CHAT)?;
        if !v["fiche"].is_string() || !v["question"].is_string() || !v["titre"].is_string() {
            return Err(INVALID_CHAT);
        }
        v["préférences de rédaction"] = serde_json::json!({"nom":self.name,"public":self.audience,"commun":self.main_context,"contexte":self.context,"règles":self.rules,"sourcesObligatoires":true});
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
pub(crate) fn defaults(site: &str) -> Chat {
    Chat {
        site: site.to_owned(),
        revision: 1,
        name: "Chat technique".into(),
        context: String::new(),
        rules: TECH_RULES.into(),
        main_context: String::new(),
        user: ProfileText::default(),
    }
}
fn load_chat(root: &Path, site: &str) -> Result<Chat> {
    let p = root.join("chat-tech.v1");
    let value: Chat = if p.try_exists().map_err(|_| IO)? {
        decode(&p)?
    } else {
        defaults(site)
    };
    if value.site != site || value.normalized()? != value {
        return Err(INVALID_CHAT);
    }
    Ok(value)
}
/// Read just the active projection. A requester cannot open the technical workspace.
pub fn active(base: &Path, home: &str, role: Role) -> Result<Snapshot> {
    if home.is_empty() {
        return Err(INVALID_CHAT);
    }
    let site = format!("{:x}", Sha256::digest(home));
    let root = base.join(&site);
    if root.try_exists().map_err(|_| IO)? {
        team::directory(&root)?
    }
    load_chat(&root, &site)?.snapshot(role)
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
        if self.revision == 0
            || self.revision > i32::MAX as u64
            || name.is_empty()
            || name.contains(['\n', '\t'])
        {
            return Err(INVALID_CHAT);
        }
        Ok(Self {
            site: self.site.clone(),
            revision: self.revision,
            name,
            context: clean(&self.context, 3000)?,
            rules: clean(&self.rules, 3000)?,
            main_context: clean(&self.main_context, 4000)?,
            user: self.user.normalized()?,
        })
    }
    pub(crate) fn restored(&self, saved: &Self) -> Result<Self> {
        if self.site != saved.site || saved.normalized()? != *saved {
            return Err(CHANGED);
        }
        let mut config = saved.configuration();
        config.revision = self.revision;
        self.edit(&serde_json::to_string(&config).map_err(|_| INVALID_CHAT)?)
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
        // Old forms change the technical profile only, never the common or requester text.
        let config = match serde_json::from_str::<Configuration>(input) {
            Ok(c) => c,
            Err(_) => {
                let d: Draft = serde_json::from_str(input).map_err(|_| INVALID_CHAT)?;
                Configuration {
                    revision: d.revision,
                    main_context: self.main_context.clone(),
                    technical: ProfileText {
                        name: d.name,
                        context: d.context,
                        rules: d.rules,
                    },
                    user: self.user.clone(),
                }
            }
        };
        if config.revision != self.revision || config.revision >= i32::MAX as u64 {
            return Err(CHANGED);
        }
        let next = Self {
            site: self.site.clone(),
            revision: config.revision + 1,
            name: config.technical.name,
            context: config.technical.context,
            rules: config.technical.rules,
            main_context: config.main_context,
            user: config.user,
        }
        .normalized()?;
        if team::wire(&next.configuration(), false)?.len() > 128 * 1024 {
            return Err(INVALID_CHAT);
        }
        Ok(next)
    }
    fn configuration(&self) -> Configuration {
        Configuration {
            revision: self.revision,
            main_context: self.main_context.clone(),
            technical: ProfileText {
                name: self.name.clone(),
                context: self.context.clone(),
                rules: self.rules.clone(),
            },
            user: self.user.clone(),
        }
    }
    pub(crate) fn snapshot(&self, role: Role) -> Result<Snapshot> {
        let (audience, profile) = if role == Role::User {
            ("user", self.user.clone())
        } else {
            ("technical", self.configuration().technical)
        };
        let bytes = team::wire(
            &serde_json::json!({"Revision":self.revision,"Audience":audience,"Name":profile.name,"MainContext":self.main_context,"Context":profile.context,"Rules":profile.rules}),
            false,
        )?;
        Ok(Snapshot {
            revision: self.revision,
            audience,
            name: profile.name,
            main_context: self.main_context.clone(),
            context: profile.context,
            rules: profile.rules,
            strict_evidence: true,
            fingerprint: format!("{:x}", Sha256::digest(bytes)),
        })
    }
    pub fn form(&self) -> String {
        serde_json::to_string(&self.configuration()).expect("validated text profile")
    }
    pub fn summary(&self) -> String {
        format!(
            "Deux chats du site • R{}\r\nCommun aux deux profils • {}\r\n\r\nTechnique • {}\r\nContexte • {}\r\nRègles • {}\r\n\r\nDemandeur • {}\r\nContexte • {}\r\nRègles • {}\r\n\r\nLe contexte commun et le profil demandeur sont visibles par le demandeur.",
            self.revision,
            self.main_context,
            self.name,
            self.context,
            self.rules,
            self.user.name,
            self.user.context,
            self.user.rules
        )
    }
    pub fn configured(&self) -> bool {
        !self.context.is_empty()
            || self.rules != TECH_RULES
            || self.name != "Chat technique"
            || !self.main_context.is_empty()
            || self.user != ProfileText::default()
    }
    #[cfg(test)]
    pub fn enrich(&self, prompt: &mut Vec<u8>) -> Result<()> {
        self.snapshot(Role::Tech)?.enrich(prompt)
    }
}
impl Store {
    pub fn chat(&self, role: Role) -> Result<Chat> {
        require(role, false)?;
        load_chat(&self.root, &self.data.site)
    }
    pub fn save_chat(&self, role: Role, old: &Chat, next: &Chat) -> Result<()> {
        self.save_chat_if(role, old, next, || true)
    }
    pub(super) fn save_chat_if(
        &self,
        role: Role,
        old: &Chat,
        next: &Chat,
        guard: impl FnOnce() -> bool,
    ) -> Result<()> {
        if &self.chat(role)? != old
            || next.site != old.site
            || old.revision.checked_add(1) != Some(next.revision)
            || next.normalized()? != *next
        {
            return Err(CHANGED);
        }
        team::write_checked(
            &self.root.join("chat-tech.v1"),
            &sealed(next)?,
            true,
            || if guard() { Ok(()) } else { Err(CHANGED) },
        )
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

#[cfg(test)]
mod dual_profiles {
    use super::*;
    use serde_json::{Value, json};
    #[test]
    fn both_audiences_saved_reopened_and_fingerprinted_like_631() {
        let fixture: Value =
            serde_json::from_str(include_str!("../../../parity/profiles.json")).unwrap();
        let base = std::env::temp_dir().join(format!("glpi-context-{}", team::guid().unwrap()));
        let site = "https://sample.invalid/";
        let other = "https://elsewhere.invalid/";
        let read = || Store::open(&base, site, Role::Tech).unwrap();
        let initial = read().chat(Role::Admin).unwrap();
        assert_eq!(json!(initial.configuration()), fixture["initial"]);
        let previous = active(&base, site, Role::User).unwrap();
        for (i, c) in fixture["cases"].as_array().unwrap().iter().enumerate() {
            let store = read();
            let before = store.chat(Role::Tech).unwrap();
            let outcome = match before.edit(&c["input"].to_string()) {
                Err(CHANGED) => "stale",
                Err(_) => "invalid",
                Ok(next) => {
                    assert!(store.save_chat(Role::User, &before, &next).is_err());
                    store.save_chat(Role::Tech, &before, &next).unwrap();
                    assert!(store.save_chat(Role::Tech, &before, &next).is_err());
                    "saved"
                }
            };
            assert_eq!(outcome, c["outcome"], "step {i}");
            drop(store);
            assert_eq!(
                json!(read().chat(Role::Tech).unwrap().configuration()),
                c["after"],
                "state {i}"
            );
            for (who, role) in [
                ("user", Role::User),
                ("technical", Role::Admin),
                ("technical", Role::Tech),
            ] {
                let p = active(&base, site, role).unwrap();
                assert_eq!(json!(p), c[who], "audience {who} at {i}");
                if role == Role::User {
                    assert!(!p.summary().contains("Zone maintenance"));
                    let mut raw =
                        br#"{"titre":"Cas","question":"Essai","fiche":"Preuve"}"#.to_vec();
                    p.enrich(&mut raw).unwrap();
                    let view = String::from_utf8(raw).unwrap();
                    assert!(!view.contains("Zone maintenance") && !view.contains("Privé"));
                }
            }
        }
        assert_eq!(previous.revision, 1);
        assert!(active(&base, site, Role::User).unwrap().revision > previous.revision);
        assert_eq!(
            active(&base, other, Role::User).unwrap().fingerprint,
            previous.fingerprint
        );
        std::fs::remove_dir_all(base).unwrap()
    }
    #[test]
    fn older_technical_settings_survive_and_do_not_reach_requesters() {
        let base = std::env::temp_dir().join(format!("glpi-chat-{}", team::guid().unwrap()));
        let site = "https://migrate.invalid/";
        {
            let store = Store::open(&base, site, Role::Admin).unwrap();
            let old = json!({"site":store.data.site,"revision":88,"name":"Équipe","context":"Support confidentiel","rules":"Citer la source"});
            let path = store.root.join("chat-tech.v1");
            team::write(&path, &sealed(&old).unwrap(), false).unwrap();
            let a = store.chat(Role::Tech).unwrap();
            assert_eq!(a.context, "Support confidentiel");
            let mut input = json!(a.configuration());
            input["user"]["context"] = json!("Public");
            input["mainContext"] = json!("Commun");
            let b = a.edit(&input.to_string()).unwrap();
            store.save_chat(Role::Admin, &a, &b).unwrap();
            let legacy = b
                .edit(
                    r#"{"revision":89,"name":"Équipe","context":"Maintenance","rules":"Vérifier"}"#,
                )
                .unwrap();
            assert_eq!(legacy.user, b.user);
            assert_eq!(legacy.main_context, b.main_context);
            assert!(
                !std::fs::read(path)
                    .unwrap()
                    .windows(6)
                    .any(|s| s == b"Public")
            );
        }
        let public = active(&base, site, Role::User).unwrap().summary();
        assert!(
            public.contains("Public")
                && public.contains("Commun")
                && !public.contains("confidentiel")
        );
        std::fs::remove_dir_all(base).unwrap()
    }
}
