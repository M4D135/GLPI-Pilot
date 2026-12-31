//! Installation checks for local action profiles only. Never open a URL.
use super::*;
use glpi_pilot::ticket::{normalize_id, parse_query};
use url::Url;

const ADDRESS: &str = "L’adresse du ticket doit être une adresse HTTP(S) absolue, sans identifiant ni caractère de contrôle.";
const PORTAL: &str = "La source GLPI doit être une adresse HTTP(S) absolue, sans identifiant ni caractère de contrôle.";
const ENCODED: &str = "L’adresse du ticket contient un chemin encodé ambigu qui ne peut pas être utilisé pour une lecture automatique.";
const ORIGIN: &str =
    "Le modèle de fiche doit utiliser la même origine HTTP(S) que la recherche GLPI.";
const DIFFERENT: &str = "La fiche et la recherche doivent appartenir à la même installation GLPI.";
const FORM: &str = "Le modèle doit viser une fiche GLPI /front/ticket.form.php en lecture, sans fragment ni route de script personnalisée.";
const PARAMETER: &str = "Le modèle contient un paramètre qui ne peut pas être prouvé en lecture seule. Seuls id, forcetab et _glpi_tab sont admis.";
const IDENTITY: &str = "L’adresse du ticket ne correspond pas à son identité.";
const QUERY: &str = "L’adresse contient des paramètres dupliqués, vides ou ambigus.";

pub(super) fn http(raw: &str) -> Option<Url> {
    if raw.encode_utf16().count() > 8192 || raw.contains('\\') || raw.chars().any(char::is_control)
    {
        return None;
    }
    let url = Url::parse(raw.trim()).ok()?;
    (matches!(url.scheme(), "http" | "https")
        && url.host().is_some()
        && url.username().is_empty()
        && url.password().is_none())
    .then_some(url)
}

fn ambiguous(path: &str) -> bool {
    let encoded = path.to_ascii_lowercase().replace("%25", "%");
    ["%2f", "%5c", "%00", "%2e"]
        .iter()
        .any(|needle| encoded.contains(needle))
}

pub(in crate::ui::original::records_cache::personal) fn id(value: &str) -> Local<String> {
    if value.trim().is_empty() || value.trim().encode_utf16().count() > 64 {
        return Err(
            "L’identifiant du ticket doit être un entier strictement positif, sans titre ni autre texte.",
        );
    }
    normalize_id(value).ok_or_else(||{
        let groups=value.trim().split([' ','\u{a0}','\u{202f}','\u{2007}']).filter(|v|!v.is_empty()).collect::<Vec<_>>();
        if groups.len()>1 && (groups[0].len()>3 || groups[1..].iter().any(|group|group.len()!=3)){
            "Les espaces dans l’identifiant doivent uniquement séparer des groupes de trois chiffres."
        }else{"L’identifiant du ticket doit contenir uniquement des chiffres et être strictement positif. Aucun numéro n’est déduit d’un titre."}
    })
}

pub(in crate::ui::original::records_cache::personal) fn installation(
    record: &Value,
    settings: &Value,
) -> Local<String> {
    let number = id(record["id"].as_str().ok_or(BAD)?)?;
    let target = http(record["url"].as_str().ok_or(BAD)?).ok_or(ADDRESS)?;
    if ambiguous(target.path()) {
        return Err(ENCODED);
    }
    let params = parse_query(target.query().unwrap_or_default()).ok_or(QUERY)?;
    let ticket = params.iter().find(|(key, _)| key == "id").ok_or(IDENTITY)?;
    if target.fragment().is_some() || id(&ticket.1)? != number {
        return Err(IDENTITY);
    }
    let portal = http(settings["portalUrl"].as_str().unwrap_or_default()).ok_or(PORTAL)?;
    if ambiguous(portal.path()) {
        return Err(
            "La source GLPI contient un chemin encodé ambigu qui ne peut pas être utilisé pour une lecture automatique.",
        );
    }
    if portal.origin() != target.origin() {
        return Err(ORIGIN);
    }
    let path = target
        .path()
        .strip_suffix("/front/ticket.form.php")
        .ok_or(FORM)?;
    let prefix = ["/front/", "/ajax/", "/plugins/", "/marketplace/"]
        .iter()
        .find_map(|marker| portal.path().split_once(marker).map(|p| p.0));
    if !prefix.map_or_else(
        || portal.path().starts_with(&format!("{path}/")),
        |prefix| prefix == path,
    ) {
        return Err(DIFFERENT);
    }
    for (name, value) in params {
        if name == "id" {
            continue;
        }
        if !matches!(name.as_str(), "forcetab" | "_glpi_tab")
            || value.is_empty()
            || value.len() > 128
            || !value
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || b"_$\\:.-".contains(&b))
        {
            return Err(PARAMETER);
        }
    }
    Ok(format!("{}{path}/", target.origin().ascii_serialization()))
}

// SnapshotStore.SourceKey uses the absolute path and the sorted original
// filter parameters, excluding the page start and authentication parameters.
pub(in crate::ui::original::records_cache::personal) fn source_key(
    value: &Value,
) -> Option<String> {
    let url = http(value.as_str()?)?;
    let mut params = Vec::new();
    for pair in url
        .query()
        .unwrap_or_default()
        .split('&')
        .filter(|s| !s.is_empty())
    {
        let (key, _) = url::form_urlencoded::parse(pair.as_bytes()).next()?;
        if !matches!(
            key.to_ascii_lowercase().as_str(),
            "start"
                | "code"
                | "state"
                | "session_state"
                | "access_token"
                | "id_token"
                | "refresh_token"
                | "samlresponse"
                | "samlrequest"
                | "relaystate"
                | "wresult"
                | "wctx"
                | "client_secret"
        ) {
            params.push(pair);
        }
    }
    params.sort_unstable();
    Some(crate::hash(format!(
        "{}{}?{}",
        url.origin().ascii_serialization(),
        url.path(),
        params.join("&")
    )))
}

pub(in crate::ui::original::records_cache::personal) fn can_write(
    work: &Work<'_>,
    session: &Value,
) -> bool {
    let Some(file) = work.file else {
        return false;
    };
    let proof = &session["provenance"];
    if file.cached
        || file.test_mode
        || file.browser.is_none()
        || session["historical"] == true
        || proof["searchVerified"] != true
        || proof["scopeVerified"] != true
        || matches!(
            proof["sourceKind"].as_str(),
            Some("demo" | "local" | "simulation" | "file")
        )
    {
        return false;
    }
    let Some(key) = source_key(&proof["requestedUrl"]) else {
        return false;
    };
    if source_key(&work.settings["portalUrl"]).as_ref() != Some(&key) {
        return false;
    }
    let Some(active) = work.settings["activeSourceId"]
        .as_str()
        .filter(|s| !s.is_empty())
    else {
        return true;
    };
    let mut profiles = work.settings["sources"]
        .as_array()
        .into_iter()
        .flatten()
        .filter(|p| p["id"] == active);
    profiles.next().and_then(|p| source_key(&p["url"])).as_ref() == Some(&key)
        && profiles.next().is_none()
}
