//! Read only a bounded, checksum-verified observation. No URL is fetched.
use super::{BAD, Result, Value, json, sha};
use base64::{Engine as _, engine::general_purpose::STANDARD};
use flate2::{Compression, bufread::GzDecoder, write::GzEncoder};
use glpi_pilot::copies::lists::List;
use serde::Deserialize;
use std::io::{Read, Write};

const MAX: usize = 64 * 1024 * 1024;
const COMPRESSED: usize = 12 * 1024 * 1024;
const LIMIT: &str = "Le relevé partagé dépasse les limites ou ses métadonnées sont invalides.";
const CORRUPT: &str = "L’empreinte du relevé partagé ne correspond pas à son contenu.";
const MISMATCH: &str = "Le tableau ne correspond pas aux métadonnées du relevé partagé.";
const INVALID: &str = "Le tableau commun, ses lignes ou ses correspondances sont invalides.";
const GZIP: &str = "Le relevé partagé n’est pas un document compressé valide.";
const LARGE: &str = "Le relevé décompressé dépasse la taille annoncée.";

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Table {
    headers: Vec<String>,
    rows: Vec<Vec<String>>,
    source_url: String,
    provenance: Value,
    title: String,
    scope: String,
    warnings: Vec<String>,
}
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Content {
    table: Table,
    column_mappings: std::collections::BTreeMap<String, String>,
}

fn text(v: &Value, max: usize) -> Result<&str> {
    v.as_str()
        .filter(|s| s.encode_utf16().count() <= max)
        .ok_or(INVALID)
}
fn keys(raw: &str, p: &Value) -> Result<(String, String)> {
    let url = url::Url::parse(raw).map_err(|_| INVALID)?;
    if url.as_str() != raw
        || !matches!(url.scheme(), "http" | "https")
        || url.host_str().is_none()
        || !url.username().is_empty()
        || url.password().is_some()
        || url.fragment().is_some()
    {
        return Err(INVALID);
    }
    let blocked = "code state session_state access_token id_token refresh_token samlresponse samlrequest relaystate wresult wctx client_secret password passwd pwd username login authorization cookie cookies token auth_token api_key apikey secret credential credentials phpsessid jsessionid sessionid session_id csrf csrftoken csrf_token _glpi_csrf_token glpi_csrf_token start";
    if url.query_pairs().any(|(key, _)| {
        blocked
            .split_whitespace()
            .any(|b| key.eq_ignore_ascii_case(b))
    }) {
        return Err(INVALID);
    }
    let mut params: Vec<_> = url
        .query()
        .unwrap_or("")
        .split('&')
        .filter(|x| !x.is_empty())
        .collect();
    params.sort_unstable();
    let root = &url[..url::Position::AfterPath];
    let query = params.join("&");
    if raw
        != if query.is_empty() {
            root.to_owned()
        } else {
            format!("{root}?{query}")
        }
    {
        return Err(INVALID);
    }
    let url_key = sha(format!("{root}?{query}")).to_ascii_uppercase();
    let id = text(&p["runId"], 200)?;
    let fingerprint = text(&p["scopeFingerprint"], 2000)?;
    if id.is_empty() || p["method"] != "shared-records" || p["sourceKind"] != "local" {
        return Err(INVALID);
    }
    let binding =
        if p["searchVerified"] == true && p["scopeVerified"] == true && !fingerprint.is_empty() {
            format!("scope:{fingerprint}")
        } else {
            format!("observation:{id}")
        };
    Ok((sha(format!("{url_key}\n{binding}")), url_key))
}
pub(super) fn metadata(d: &Value, key: &str) -> Result<()> {
    if d["sourceKey"] != key
        || ["sourceKey", "urlKey", "sha256"].iter().any(|k| {
            d[k].as_str()
                .is_none_or(|s| s.len() != 64 || !s.bytes().all(|c| c.is_ascii_hexdigit()))
        })
        || !matches!(d["rows"].as_u64(), Some(0..=1_000_000))
        || !matches!(d["columns"].as_u64(), Some(1..=512))
        || !matches!(d["expandedBytes"].as_u64(), Some(1..=67_108_864))
        || d["gzipBase64"]
            .as_str()
            .is_none_or(|s| s.len() < 4 || s.len() > COMPRESSED / 3 * 4 + 4)
        || text(&d["title"], 300).is_err()
        || chrono::DateTime::parse_from_rfc3339(d["observedAt"].as_str().ok_or(LIMIT)?).is_err()
    {
        return Err(LIMIT);
    }
    Ok(())
}
pub(super) fn open(d: &Value, key: &str) -> Result<List> {
    metadata(d, key)?;
    let n = d["expandedBytes"].as_u64().ok_or(LIMIT)? as usize;
    let input = STANDARD
        .decode(d["gzipBase64"].as_str().ok_or(GZIP)?)
        .map_err(|_| GZIP)?;
    if input.len() > COMPRESSED {
        return Err(LIMIT);
    }
    let mut decoder = GzDecoder::new(input.as_slice());
    let mut bytes = Vec::new();
    decoder
        .by_ref()
        .take((n + 1) as u64)
        .read_to_end(&mut bytes)
        .map_err(|_| GZIP)?;
    if bytes.len() > n {
        return Err(LARGE);
    }
    if !decoder.into_inner().is_empty()
        || bytes.len() != n
        || !sha(&bytes).eq_ignore_ascii_case(d["sha256"].as_str().ok_or(LIMIT)?)
    {
        return Err(CORRUPT);
    }
    let Content {
        table: t,
        column_mappings: m,
    } = serde_json::from_slice(&bytes).map_err(|_| INVALID)?;
    if t.headers.is_empty()
        || t.headers.len() > 512
        || t.headers.iter().any(|s| s.encode_utf16().count() > 2000)
        || t.rows.len() > 1_000_000
        || t.rows.iter().any(|r| {
            r.len() != t.headers.len() || r.iter().any(|s| s.encode_utf16().count() > 4_000_000)
        })
        || t.scope.encode_utf16().count() > 10000
        || t.title.encode_utf16().count() > 300
        || t.warnings.len() > 10000
        || t.warnings.iter().any(|s| s.encode_utf16().count() > 10000)
        || m.len() > 100
        || m.iter()
            .any(|(k, v)| k.encode_utf16().count() > 100 || v.encode_utf16().count() > 2000)
    {
        return Err(INVALID);
    }
    let (source, url) = keys(&t.source_url, &t.provenance)?;
    if source != key
        || d["urlKey"] != url
        || d["rows"] != t.rows.len()
        || d["columns"] != t.headers.len()
    {
        return Err(MISMATCH);
    }
    List::from_snapshot(t.headers, t.rows)
}
pub(super) fn exercise(table: &List, observed: &str) -> Result<Value> {
    let url = "https://simulation.glpi-pilot.invalid/front/ticket.php";
    let p = json!({"runId":"exercice","method":"shared-records","sourceKind":"local","requestedUrl":url,"scopeFingerprint":"tickets-simulation","searchVerified":true,"scopeVerified":true,"startedAt":observed,"finishedAt":observed});
    let (source, url_key) = keys(url, &p)?;
    let title = "Tickets de démonstration · relevé de l’équipe";
    let content = json!({"table":{"headers":table.headers,"rows":table.rows(),"title":title,"sourceUrl":url,"scope":"Tous les tickets fictifs","complete":true,"warnings":[],"extractedAt":observed,"pages":1,"expectedTotal":table.rows().len(),"provenance":p},"columnMappings":{}});
    let raw = serde_json::to_vec(&content).map_err(|_| BAD)?;
    if raw.len() > MAX {
        return Err(LIMIT);
    }
    let mut out = GzEncoder::new(Vec::new(), Compression::fast());
    out.write_all(&raw).map_err(|_| GZIP)?;
    let zipped = out.finish().map_err(|_| GZIP)?;
    if zipped.len() > COMPRESSED {
        return Err(LIMIT);
    }
    Ok(
        json!({"sourceKey":source,"urlKey":url_key,"title":title,"observedAt":observed,"rows":table.rows().len(),"columns":table.headers.len(),"expandedBytes":raw.len(),"sha256":sha(&raw),"gzipBase64":STANDARD.encode(zipped)}),
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn business_dataset_opens_pinned_and_rejects_tampering() {
        let r: Value =
            serde_json::from_str(include_str!("../../../../parity/business.json")).unwrap();
        let data = &r["shared"]["payload"]["data"];
        let key = data["sourceKey"].as_str().unwrap();
        let list = open(data, key).unwrap();
        assert_eq!(json!(list.headers), r["opened"]["table"]["headers"]);
        assert_eq!(json!(list.rows()), r["opened"]["table"]["rows"]);
        let mut bad = data.clone();
        bad["sha256"] = json!("a".repeat(64));
        assert_eq!(r["mismatch"], open(&bad, key).err().unwrap());
        for (k, v) in [
            ("rows", json!(6)),
            ("expandedBytes", json!(1)),
            ("urlKey", json!("f".repeat(64))),
            ("gzipBase64", json!("1234")),
        ] {
            let mut bad = data.clone();
            bad[k] = v;
            assert!(open(&bad, key).is_err());
        }
        let p = &r["opened"]["table"]["provenance"];
        for url in [
            "https://example.invalid/?%73tart=8",
            "https://example.invalid/?z=3&a=1",
            "file:///notes",
            "https://example.invalid/#home",
        ] {
            assert!(keys(url, p).is_err())
        }
    }
}
