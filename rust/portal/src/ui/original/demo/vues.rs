//! Shared view rules. The demo and test imports keep their own temporary state.
use super::{BAD, Demo, Local, Value, grid, json, team};
use crate::ui::lists::{display_columns, structural_key};

pub(in crate::ui::original) const OPS: &[&str] = &["records.saveView", "records.removeView"];
const INVALID: &str = "Une vue nommée est invalide.";
#[derive(Default)]
pub(in crate::ui::original) struct State {
    named: Vec<Value>,
    pub(in crate::ui::original) columns: Vec<Value>,
    scope: Option<String>,
}

pub(in crate::ui::original) mod store;

fn validated(a: &Value, key: &str, count: usize) -> Local<Value> {
    let id = match a.get("id") {
        None => team::guid()?,
        Some(v) => v
            .as_str()
            .filter(|s| s.len() == 32 && s.bytes().all(|c| c.is_ascii_hexdigit()))
            .ok_or(INVALID)?
            .to_string(),
    };
    let name = a
        .get("name")
        .map_or(Some("Vue"), Value::as_str)
        .filter(|s| !s.trim().is_empty() && s.encode_utf16().count() <= 120)
        .ok_or(INVALID)?;
    let search = a
        .get("search")
        .map_or(Some(""), Value::as_str)
        .filter(|s| s.encode_utf16().count() <= 2000)
        .ok_or(INVALID)?;
    let empty = json!([]);
    let raw = a.get("columns").unwrap_or(&empty);
    if raw
        .as_array()
        .is_none_or(|v| v.len() > count || v.iter().any(Value::is_null))
        || a.get("transform").is_some_and(Value::is_null)
    {
        return Err(INVALID);
    }
    let columns = crate::ui::lists::named_columns(raw)?;
    let transform = grid::transform(a, count)?;
    Ok(
        json!({"name":name,"id":id,"headerFingerprint":key,"columnsCount":count,"search":search,"transform":transform,"columns":columns}),
    )
}

fn by_name(left: &Value, right: &Value) -> std::cmp::Ordering {
    by_text(
        left["name"].as_str().unwrap_or_default(),
        right["name"].as_str().unwrap_or_default(),
    )
}
pub(in crate::ui::original) fn by_text(left: &str, right: &str) -> std::cmp::Ordering {
    use windows_sys::Win32::Globalization::{
        CSTR_EQUAL, CSTR_GREATER_THAN, CSTR_LESS_THAN, CompareStringW, LOCALE_USER_DEFAULT,
        NORM_IGNORECASE,
    };
    let a = left.encode_utf16().collect::<Vec<_>>();
    let b = right.encode_utf16().collect::<Vec<_>>();
    // SAFETY: the two UTF-16 buffers live for this call, with explicit counts
    // bounded by the validated view or identity length.
    match unsafe {
        CompareStringW(
            LOCALE_USER_DEFAULT,
            NORM_IGNORECASE,
            a.as_ptr(),
            a.len() as i32,
            b.as_ptr(),
            b.len() as i32,
        )
    } {
        CSTR_LESS_THAN => std::cmp::Ordering::Less,
        CSTR_EQUAL => std::cmp::Ordering::Equal,
        CSTR_GREATER_THAN => std::cmp::Ordering::Greater,
        _ => a.cmp(&b),
    }
}
impl Demo {
    pub(in crate::ui::original) fn vues(&mut self, op: &str, a: &Value, rev: u64) -> Local<Value> {
        self.vues.named_view(&self.table, op, a, rev)
    }
    pub(super) fn columns(&mut self, a: &Value, session: &Value, rev: u64) -> Local<Value> {
        self.vues.columns(&mut self.table, a, session, rev)
    }
}

impl State {
    pub(in crate::ui::original) fn has_columns(&self, headers: &[String]) -> bool {
        self.scope
            .as_ref()
            .is_some_and(|key| key == &structural_key(headers))
    }
    fn set_columns(&mut self, headers: &[String], columns: Vec<Value>) {
        self.scope = Some(structural_key(headers));
        self.columns = columns;
    }

    pub(in crate::ui::original) fn named_view(
        &mut self,
        table: &super::List,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        self.for_headers(&table.headers, op, a, rev)
    }
    fn for_headers(&mut self, headers: &[String], op: &str, a: &Value, rev: u64) -> Local<Value> {
        let key = structural_key(headers);
        let count = headers.len();
        match op {
            "records.views" => Ok(json!(
                self.named
                    .iter()
                    .filter(|v| v["headerFingerprint"] == key)
                    .collect::<Vec<_>>()
            )),
            "records.removeView" => {
                let id = match a.get("id") {
                    None | Some(Value::Null) => "",
                    Some(v) => v
                        .as_str()
                        .filter(|s| s.encode_utf16().count() <= 80)
                        .ok_or("Champ texte invalide : id")?,
                };
                self.named.retain(|v| v["id"] != id);
                Ok(json!({"removed":true}))
            }
            "records.saveView" => {
                if a["revision"] != rev {
                    return Err(grid::REVISION);
                }
                let item = validated(a, &key, count)?;
                let mut all = self.named.clone();
                if let Some(pos) = all.iter().position(|v| v["id"] == item["id"]) {
                    all[pos] = item.clone();
                } else if all.len() >= 64 {
                    return Err("Conservez au maximum 64 vues nommées sur ce poste.");
                } else {
                    all.push(item.clone());
                }
                all.sort_by(by_name);
                if serde_json::to_vec(&all).map_err(|_| BAD)?.len() > 2 * 1024 * 1024 {
                    return Err("Les vues dépassent 2 Mio.");
                }
                self.named = all;
                Ok(item)
            }
            _ => Err(BAD),
        }
    }

    pub(in crate::ui::original) fn columns(
        &mut self,
        table: &mut super::List,
        a: &Value,
        session: &Value,
        rev: u64,
    ) -> Local<Value> {
        if !a.is_object() {
            return Err(BAD);
        }
        let columns = a.get("columns");
        if columns.is_some() && a["revision"] != rev {
            return Err(grid::REVISION);
        }
        let mut result = grid::call(table, session, "records.columns", &json!({}))?;
        if let Some(raw) = columns {
            self.set_columns(&table.headers, display_columns(raw, table.headers.len())?);
        }
        if self.has_columns(&table.headers) {
            result["columns"] = json!(self.columns)
        }
        Ok(result)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn sample() -> (Demo, Value, Value) {
        let d = Demo::at(Value::Null, super::super::time("01/03/2024 08:00").unwrap()).unwrap();
        let s = d.describe(json!({"revision":7}));
        (
            d,
            s,
            serde_json::from_str(include_str!("../../../../../parity/views-gui.json")).unwrap(),
        )
    }
    #[test]
    fn columns_and_ten_filters_match_631() {
        let (mut d, s, v) = sample();
        let mut cols = v["columns"].as_array().unwrap().clone();
        cols.extend([
            json!({"sourceIndex":1,"width":333}),
            json!({"sourceIndex":-2}),
        ]);
        let result = d
            .columns(&json!({"revision":7,"columns":cols}), &s, 7)
            .unwrap();
        for (i, c) in result["columns"].as_array().unwrap().iter().enumerate() {
            let mut reference = v["normalized"][i].clone();
            reference["width"] = json!(reference["width"].as_f64().unwrap());
            assert_eq!(c, &reference)
        }
        assert!(
            d.columns(&json!({"revision":6,"columns":[]}), &s, 7)
                .is_err()
        );
        for case in v["cases"].as_array().unwrap() {
            let result = d
                .read(
                    "records.list",
                    &json!({"revision":7,"transform":case["transform"]}),
                    &s,
                    &Value::Null,
                    7,
                )
                .unwrap();
            assert_eq!(
                result["columns"],
                d.columns(&json!({}), &s, 7).unwrap()["columns"]
            );
            let indices = result["rows"]
                .as_array()
                .unwrap()
                .iter()
                .map(|r| &r["index"])
                .collect::<Vec<_>>();
            assert_eq!(json!(indices), case["rows"], "{}", case["transform"])
        }
    }
    #[test]
    fn named_views_match_631_and_reject_stale_writes() {
        let (mut d, _, v) = sample();
        let mut a = json!({"revision":7,"name":"Zulu","id":"a".repeat(32),"columns":v["columns"],"search":"réseau"});
        let names = |d: &mut Demo| {
            json!(
                d.vues("records.views", &json!({}), 7)
                    .unwrap()
                    .as_array()
                    .unwrap()
                    .iter()
                    .map(|x| &x["name"])
                    .collect::<Vec<_>>()
            )
        };
        let first = d.vues("records.saveView", &a, 7).unwrap();
        assert_eq!(first["headerFingerprint"], v["fingerprint"]);
        assert_eq!(first["columnsCount"], v["n"]);
        d.vues(
            "records.saveView",
            &json!({"revision":7,"id":"b".repeat(32),"name":"Bravo"}),
            7,
        )
        .unwrap();
        assert_eq!(names(&mut d), v["initial"]);
        a["name"] = json!("Alpha");
        d.vues("records.saveView", &a, 7).unwrap();
        assert_eq!(names(&mut d), v["replaced"]);
        for (i, (k, value)) in [
            ("id", json!("bad")),
            ("name", json!(" ")),
            ("search", json!("x".repeat(2001))),
            ("transform", json!({"sorts":[{"column":0},{"column":0}]})),
        ]
        .into_iter()
        .enumerate()
        {
            let mut input = a.clone();
            input[k] = value;
            assert_eq!(
                v["errors"][i],
                d.vues("records.saveView", &input, 7).unwrap_err()
            );
        }
        assert!(d.vues("records.saveView", &a, 8).is_err());
        assert_eq!(names(&mut d), v["replaced"]);
        for _ in 0..2 {
            d.vues("records.removeView", &a, 7).unwrap();
        }
        assert_eq!(names(&mut d), v["remaining"]);
        d.table.headers.swap(0, 1);
        assert_eq!(json!(names(&mut d).as_array().unwrap().len()), v["hidden"]);
    }
}
