//! Native update policy only. No archive is downloaded, approved or installed here.
use serde::{Deserialize, Serialize};
const INVALID: &str =
    "Une signature exigée doit désigner l’empreinte SHA-256 du certificat d’éditeur approuvé.";
pub const HELP: &str = "Règle locale du client Rust pour ce site. L’installation reste désactivée. Saisissez oui puis l’empreinte SHA-256 de l’éditeur séparée par un point-virgule, ou non pour une signature facultative.";
#[derive(Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "PascalCase")]
pub struct Policy {
    pub require_signature: bool,
    pub trusted_publisher_sha256: String,
}
fn hash(s: &str) -> bool {
    s.len() == 64 && s.bytes().all(|b| b.is_ascii_hexdigit())
}
impl Policy {
    pub fn parse(line: &str) -> Result<Self, &'static str> {
        let (mode, value) = line.split_once(';').unwrap_or((line, ""));
        let required = match mode.trim() {
            "oui" => true,
            "non" => false,
            _ => return Err(HELP),
        };
        let p = Self {
            require_signature: required,
            trusted_publisher_sha256: value.trim().to_owned(),
        };
        p.validate()?;
        Ok(p)
    }
    pub fn validate(&self) -> Result<(), &'static str> {
        if (self.require_signature || !self.trusted_publisher_sha256.is_empty())
            && !hash(&self.trusted_publisher_sha256)
        {
            return Err(INVALID);
        }
        Ok(())
    }
    // Only a trusted OS verifier can supply status and certificate. Never expose
    // this as an authorization oracle for an archive or a web form.
    pub fn trust(&self, status: &str, certificate: &str) -> Result<(), String> {
        self.validate()?;
        if !matches!(status, "Valid" | "NotSigned" | "Unavailable")
            || status == "Valid" && !hash(certificate)
            || self.require_signature && status != "Valid"
            || !self.trusted_publisher_sha256.is_empty()
                && !self
                    .trusted_publisher_sha256
                    .eq_ignore_ascii_case(certificate)
        {
            return Err(format!(
                "La signature du pack ne correspond pas à la politique de confiance configurée : {status}."
            ));
        }
        Ok(())
    }
    pub fn description(&self) -> String {
        let mode = if self.require_signature {
            "obligatoire"
        } else {
            "facultative"
        };
        let publisher = if self.trusted_publisher_sha256.is_empty() {
            "non défini"
        } else {
            &self.trusted_publisher_sha256
        };
        let unsigned = if self.trust("NotSigned", "").is_err() {
            "refusé"
        } else {
            "non bloqué par cette règle"
        };
        format!(
            "Signature {mode}\r\nÉditeur • {publisher}\r\nPack non signé • {unsigned}\r\nAucun paquet préparé. Installation désactivée."
        )
    }
}
