//! Reconstruct the reference receipt from a unique, verified browser row.
//! A CSV ID, an ambiguous number or a different installation is no evidence.
use super::*;
use chrono::TimeZone;
use glpi_pilot::copies::lists::mapping::norm;
use regex::Regex;
use std::sync::LazyLock;

fn row(file: &LocalFileState, settings: &Value, p: &Value) -> Option<usize> {
    let id = p["id"].as_str()?;
    let configured = settings["ticketDetails"]["idColumn"]
        .as_str()
        .unwrap_or_default();
    let mut ids = file.table.headers.iter().enumerate().filter(|(_, name)| {
        if configured.is_empty() {
            matches!(norm(name).as_str(), "id" | "identifiant" | "ticket id")
        } else {
            name.as_str() == configured
        }
    });
    let (column, _) = ids.next()?;
    if ids.next().is_some() {
        return None;
    }
    let mut matches =
        file.table.rows().iter().enumerate().filter(|(_, row)| {
            glpi_pilot::ticket::normalize_id(&row[column]).as_deref() == Some(id)
        });
    let (i, _) = matches.next()?;
    if matches.next().is_some() {
        return None;
    }
    let reference = queue::resolve(file, settings, i).ok()?;
    (reference["key"] == p["key"] && reference["id"] == p["id"]).then_some(i)
}

// Fingerprint property names and order belong to the default C# serializer,
// distinct from the camelCase names exposed to the WebView.
fn context(installation: &str, s: &Value, mapping: &Value) -> Local<String> {
    let details = &s["ticketDetails"];
    let sections = details["sections"]
        .as_array()
        .into_iter()
        .flatten()
        .map(|section| {
            json!({
                "Name":section["name"].as_str().unwrap_or_default(),
                "Selector":section["selector"].as_str().unwrap_or_default(),
                "Kind":section["kind"].as_str().unwrap_or("table"),
                "TabSelector":section["tabSelector"].as_str().unwrap_or_default()
            })
        })
        .collect::<Vec<_>>();
    let data = json!({
        "installation":installation.trim_end_matches('/'),"SourceKind":"browser",
        "BrowserChannel":s["browserChannel"].as_str().unwrap_or("msedge"),
        "DateCulture":mapping["dateCulture"],"SourceTimeZone":mapping["sourceTimeZone"],
        "TicketDetails":{
            "AutoLoadOnSelection":details["autoLoadOnSelection"]!=false,
            "IdColumn":details["idColumn"].as_str().unwrap_or_default(),
            "UrlTemplate":details["urlTemplate"].as_str().unwrap_or_default(),
            "IncludeAutoDetected":details["includeAutoDetected"]!=false,
            "AutoReadTreatment":details["autoReadTreatment"]!=false,
            "MaxRowsPerSection":details["maxRowsPerSection"].as_i64().unwrap_or(5000),
            "Sections":sections
        }
    });
    Ok(crate::hash(team::wire(&data, false)?))
}

pub(super) fn version(work: &Work<'_>, p: &Value) -> Local<Value> {
    if work.role == Role::User {
        return Err(DENIED);
    }
    let Some(file) = work.file.filter(|f| !f.test_mode && !f.cached) else {
        return Ok(Value::Null);
    };
    let Some(home) = file.browser.as_deref() else {
        return Ok(Value::Null);
    };
    let settings = file.settings(work.settings);
    let Some(i) = row(file, settings, p) else {
        return Ok(Value::Null);
    };
    let observed = DateTime::parse_from_rfc3339(file.workload_date()).map_err(|_| BAD)?;
    let offset = *observed.offset();
    let headers = &file.table.headers;
    let values = &file.table.rows()[i];
    let raw = file
        .mapping
        .indices(headers)
        .get("updated")
        .map_or("", |&col| values[col].as_str());
    let modified = file
        .mapping
        .date_at(raw, offset)
        .and_then(|time| offset.from_local_datetime(&time).single());
    static CLOCK: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"[ T]\d{2}:\d{2}(:\d{2})?(?:Z|[+-]\d{2}:?\d{2})?$").unwrap());
    let precision = CLOCK.captures(raw.trim()).map_or("unknown", |m| {
        if m.get(1).is_some() {
            "seconds"
        } else {
            "minutes"
        }
    });
    let bounded = raw.encode_utf16().count() <= 1000;
    let reliable = bounded && precision != "unknown" && modified.is_some_and(|t| t <= observed);
    let fingerprint = crate::hash(team::wire(
        &json!({"Headers":headers,"values":values}),
        false,
    )?);
    let context = context(home, settings, &file.mapping.interpretation())?;
    Ok(
        json!({"ticketKey":p["key"],"context":context,"modifiedRaw":if bounded{raw}else{""},
        "modifiedAt":modified.map(stamp),"precision":precision,"reliable":reliable,
        "observedAt":stamp(observed),"rowFingerprint":fingerprint,"mainReadComplete":false,"mainReadAt":null}),
    )
}

pub(in crate::ui::original::records_cache::personal) fn stamp(
    time: DateTime<FixedOffset>,
) -> String {
    let mut date = time.format("%Y-%m-%dT%H:%M:%S").to_string();
    let ticks = time.timestamp_subsec_nanos() / 100;
    if ticks != 0 {
        date.push('.');
        date.push_str(format!("{ticks:07}").trim_end_matches('0'));
    }
    date.push_str(&time.offset().to_string());
    date
}

pub(super) fn token(source: &Value) -> Local<String> {
    if source.is_null() {
        return Ok(String::new());
    }
    let fields = json!({"TicketKey":source["ticketKey"],"Context":source["context"],
        "ModifiedRaw":source["modifiedRaw"],"ModifiedAt":source["modifiedAt"],
        "Precision":source["precision"],"Reliable":source["reliable"],"RowFingerprint":source["rowFingerprint"]});
    let mut wire = String::from_utf8(team::wire(&fields, false)?).map_err(|_| BAD)?;
    // System.Text.Json emits an unescaped plus only in a typed DateTimeOffset.
    if let Some(at) = source["modifiedAt"].as_str() {
        let text = format!("\"ModifiedAt\":\"{at}\"");
        wire = wire.replace(&text.replace('+', "\\u002B"), &text);
    }
    Ok(crate::hash(wire))
}
