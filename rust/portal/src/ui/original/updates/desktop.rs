// The state shown in WebView belongs to this workstation's encrypted scope.
// A distribution manifest confers no permission to prepare, run or replace code.
use super::*;

pub(super) const MISSING: &str = "Choisissez l’archive depuis le sélecteur de fichiers.";
pub(super) const FAILED_REF: &str = "Indiquez l’empreinte SHA-256 de l’archive, lue dans la publication de confiance. Le commit est facultatif ; il compte 40 caractères.";
pub(super) const PROGRESS: &str =
    "Vérification du ZIP et du programme installé. Cela peut prendre quelques minutes…";
pub(super) const COPY: &str = "Copie du pack partagé, puis vérification du pack et du programme installé. Cela peut prendre quelques minutes…";
pub(super) const CHANGED: &str = "Politique modifiée. Actualisez l’écran.";
pub(super) const ADMIN: &str = "La consultation et le contrôle des mises à jour de ce poste nécessitent le profil Administrateur.";

pub(super) fn profile(role: Role) -> Local<()> {
    match role {
        Role::Admin => Ok(()),
        Role::User => Err("Cette opération nécessite le profil Technicien ou Administrateur."),
        Role::Tech => Err(ADMIN),
    }
}
pub(super) fn policy_arg(args: &Value) -> Local<Policy> {
    const BAD: &str = "Données absentes ou trop volumineuses : policy";
    const HASH: &str =
        "Une signature exigée doit désigner l’empreinte SHA-256 du certificat d’éditeur approuvé.";
    let obj = args["policy"].as_object().ok_or(BAD)?;
    if args["policy"].to_string().encode_utf16().count() > 2000
        || obj
            .keys()
            .any(|k| !matches!(k.as_str(), "requireSignature" | "trustedPublisherSha256"))
    {
        return Err(BAD);
    }
    let next = Policy {
        require_signature: match obj.get("requireSignature") {
            None => false,
            Some(v) => v.as_bool().ok_or(BAD)?,
        },
        trusted_publisher_sha256: match obj.get("trustedPublisherSha256") {
            None => String::new(),
            Some(v) => v.as_str().ok_or(HASH)?.to_owned(),
        },
    };
    next.validate()?;
    Ok(next)
}
pub(super) fn set_policy(
    db: &Store,
    previous: &Policy,
    policy: &Policy,
    guard: impl FnOnce() -> Local<()>,
) -> Local<()> {
    if db.update_policy(Role::Admin)? != *previous {
        return Err(CHANGED);
    }
    db.set_update_policy_checked(Role::Admin, policy, guard)
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(super) enum Edition {
    Full,
    Light,
    Public,
}
impl Edition {
    pub(super) fn read(dir: &Path) -> Local<Self> {
        team::directory(dir)?;
        let wad = dir.join("wad");
        match wad.symlink_metadata() {
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(Self::Full),
            _ => team::directory(&wad)?,
        }
        let manifest = wad.join("version.json");
        if let Err(e) = manifest.symlink_metadata()
            && e.kind() == std::io::ErrorKind::NotFound
        {
            return Ok(Self::Full);
        }
        let raw = team::read(&manifest, 32768)?;
        let meta = bridge::configuration_document(
            std::str::from_utf8(&raw)
                .map_err(|_| INVALID)?
                .trim_start_matches('\u{feff}'),
        )
        .filter(Value::is_object)
        .ok_or(INVALID)?;
        Ok(if meta["webview2_loader"] == "evergreen-installed" {
            Self::Light
        } else if meta["publication_scope"] == "public" {
            Self::Public
        } else {
            Self::Full
        })
    }
    pub(super) fn candidates(self) -> &'static [&'static str] {
        match self {
            Self::Full => &["PROD", "PROD-LIGHT"],
            Self::Light => &["PROD-LIGHT"],
            Self::Public => &["correctif", "PROD", "PROD-LIGHT"],
        }
    }
}

pub(super) fn state(
    db: &Store,
    dir: &Path,
    selection: Option<&Selection>,
    site: &str,
    epoch: i64,
) -> Local<Value> {
    let role = Role::Admin;
    let policy = db.update_policy(role)?;
    let edition = if Edition::read(dir)? == Edition::Light {
        "PROD-LIGHT"
    } else {
        "PROD"
    };
    let archive = selection
        .filter(|s| s.site == site && s.epoch == epoch)
        .map(|s| json!({"name":s.name}));
    Ok(
        json!({"version":env!("CARGO_PKG_VERSION"),"windows":cfg!(windows),"administration":true,"installRoot":dir,
        "sharedFolder":db.distribution(role)?,"installedEdition":edition,"automatic":false,
        "policy":{"requireSignature":policy.require_signature,"trustedPublisherSha256":policy.trusted_publisher_sha256},
        "archive":archive,"prepared":null,"outcome":null}),
    )
}

pub(super) fn flag(args: &Value, key: &str) -> Local<bool> {
    match args.get(key) {
        None => Ok(false),
        Some(v) => v.as_bool().ok_or(match key {
            "consent" => "Choix invalide : consent",
            _ => "Choix invalide : confirmed",
        }),
    }
}
pub(super) fn field<'a>(args: &'a Value, key: &str, max: usize) -> Local<&'a str> {
    match args.get(key) {
        None | Some(Value::Null) => Ok(""),
        Some(v) => v
            .as_str()
            .filter(|s| s.encode_utf16().count() <= max)
            .ok_or(match key {
                "sha256" => "Champ texte invalide : sha256",
                "commit" => "Champ texte invalide : commit",
                "token" => "Champ texte invalide : token",
                _ => "Champ texte invalide : folder",
            }),
    }
}
pub(super) fn refs(args: &Value) -> Local<(&str, &str)> {
    Ok((
        field(args, "sha256", 64)?.trim(),
        field(args, "commit", 40)?.trim(),
    ))
}
pub(super) fn denied(op: &str, args: &Value) -> Local<Value> {
    if op == "update.install" {
        return Err("Vérifiez un pack avant de lancer son installation.");
    }
    if op != "update.prepareRollback" {
        return Err(INVALID);
    }
    if !flag(args, "confirmed")? {
        return Err("Confirmez la préparation de la version antérieure conservée.");
    }
    // This client has no restorable transactions and never inspects the legacy
    // updater's backups. Do not claim to have checked their contents.
    Err("Aucune version antérieure vérifiée n’est conservée pour cette installation.")
}
