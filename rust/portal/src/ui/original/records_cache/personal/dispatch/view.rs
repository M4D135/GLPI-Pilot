use super::*;
use crate::browser::Browser;
use sha2::Digest;
const INSPECT: &str = include_str!("../../../../../inspect.js");
const PROJECT: &str = include_str!("../inspection/project.js");
const STAMP: &str = include_str!("stamp.js");
const PROJECT_FOR_SEND: &str = include_str!("forms.js");

fn args(b: &Binding) -> Value {
    json!({"id":b.ticket.to_string(),"installation":b.installation,"url":format!("{}front/ticket.form.php?id={}",b.installation,b.ticket)})
}
pub(in crate::ui::original::records_cache::personal) fn observe(
    browser: &Browser,
) -> Local<(Binding, Vec<Value>)> {
    let binding = browser.binding().ok_or(CLOSED)?;
    let ticket = args(&binding);
    let response = browser
        .evaluate(format!(
            "({PROJECT_FOR_SEND})({ticket},\n{INSPECT},\n{PROJECT},\n{STAMP}\n)"
        ))
        .ok_or(CHANGED)?;
    let rows = response
        .as_array()
        .filter(|v| v.len() <= 100)
        .ok_or(CHANGED)?;
    if browser.binding().as_ref() != Some(&binding)
        || rows.iter().any(|r| {
            r["fingerprint"]
                .as_str()
                .is_none_or(|s| s.len() != 64 || !s.bytes().all(|c| c.is_ascii_hexdigit()))
        })
    {
        return Err(CHANGED);
    }
    Ok((binding, rows.clone()))
}

pub(super) fn one(b: &Binding, adapter: &Value, fields: Vec<Value>) -> Local<(Form, String)> {
    let mut matched = fields.into_iter().filter(|f| {
        f["kind"] == adapter["kind"]
            && f["actionPath"] == adapter["actionPath"]
            && f["selector"] == adapter["formSelector"]
            && f["fieldName"] == adapter["fieldName"]
            && f["submitName"] == adapter["submitName"]
            && f["submitValue"] == adapter["submitValue"]
            && f["structure"]
                .as_str()
                .is_some_and(|s| crate::hash(s).to_ascii_uppercase() == adapter["structureHash"])
    });
    let mut selected = matched.next().ok_or(CHANGED)?;
    if matched.next().is_some() {
        return Err(CHANGED);
    }
    let visibility = match selected["visibility"].as_str() {
        Some("private") => Visibility::Private,
        Some("public") => Visibility::Requester,
        _ => Visibility::Unknown,
    };
    let mut digest = [0; 32];
    if let Some(hash) = selected["fingerprint"].as_str() {
        if hash.len() != 64 || !hash.bytes().all(|c| c.is_ascii_hexdigit()) {
            return Err(CHANGED);
        }
        for (i, dst) in digest.iter_mut().enumerate() {
            *dst = u8::from_str_radix(&hash[2 * i..2 * i + 2], 16).map_err(|_| CHANGED)?;
        }
    } else if !cfg!(test) {
        return Err(CHANGED);
    }
    let obj = selected.as_object_mut().ok_or(CHANGED)?;
    obj.remove("visibility");
    obj.remove("fingerprint");
    let item: inspection::Observed =
        serde_json::from_value(selected.clone()).map_err(|_| CHANGED)?;
    let kind = item.kind()?;
    item.validate(b, kind)?;
    let value = |k: &str| selected[k].as_str().map(String::from).ok_or(CHANGED);
    let choices = selected["choices"]
        .as_array()
        .ok_or(CHANGED)?
        .iter()
        .map(|row| {
            Ok((
                row["value"].as_str().ok_or(CHANGED)?.into(),
                row["label"].as_str().ok_or(CHANGED)?.into(),
            ))
        })
        .collect::<Local<Vec<_>>>()?;
    let form = Form {
        kind,
        visibility,
        choices,
        target: value("destination")?,
        field: value("fieldName")?,
        button: value("submitName")?,
        current: value("current")?,
        structure: sha2::Sha256::digest(value("structure")?).into(),
        snapshot: digest,
    };
    Ok((form, value("otherFields")?))
}

const FRESH: &str = include_str!("confirmed.js");
fn hex(snapshot: &[u8; 32]) -> String {
    snapshot.iter().map(|n| format!("{n:02x}")).collect()
}

impl Pending {
    // No submission code and no draft text are injected during this GET.
    // The full check still runs again at confirmation, under the write guard.
    pub(in crate::ui::original::records_cache::personal) fn reread(
        &mut self,
        browser: &Browser,
    ) -> Local<()> {
        if self.response.get("verifiedVisibility").is_none() {
            return Ok(());
        }
        if browser.binding().as_ref() != Some(&self.binding) {
            return Err(CHANGED);
        }
        let result = browser
            .evaluate(format!(
                "({FRESH})({},\n{INSPECT},null,\n{STAMP},\n{})",
                args(&self.binding),
                json!(hex(&self.snapshot))
            ))
            .ok_or(CHANGED)?;
        if browser.binding().as_ref() != Some(&self.binding) || self.epoch != policy::generation() {
            return Err(CHANGED);
        }
        if result != "ready" {
            return Err(receipt::refusal(result.as_str().unwrap_or("unreadable")));
        }
        let now = host::local_now()?;
        if now >= self.expires || Instant::now() >= self.deadline {
            return Err(EXPIRED);
        }
        self.response["verifiedReadAt"] = json!(now.to_utc().to_rfc3339());
        Ok(())
    }
}

pub(super) fn submit(
    browser: &Browser,
    b: &Binding,
    form: &Form,
    value: &str,
    reference: &str,
    expires: std::time::SystemTime,
    deadline: Instant,
) -> &'static str {
    if matches!(
        form.kind,
        glpi_pilot::ticket::actions::Kind::Followup | glpi_pilot::ticket::actions::Kind::Task
    ) && form.visibility == Visibility::Unknown
    {
        return "visibility";
    }
    const SUBMIT: &str = include_str!("../../../../../submit.js");
    let hash = hex(&form.snapshot);
    browser.confirmed_action(b, &form.target, expires, deadline, |tag| {
        format!(
            "({FRESH})({},\n{INSPECT},\n{SUBMIT},\n{STAMP},\n{},{},{},{})",
            args(b),
            json!(hash),
            json!(value),
            json!(reference),
            json!(tag)
        )
    })
}
