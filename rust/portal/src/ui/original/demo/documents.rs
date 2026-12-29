//! Exports are prepared from the active exercise. Only the native host may choose and write a file.
use super::{BAD, Demo, List, Local, Value, json};
pub(in crate::ui::original) const OPS: &[&str] = &[
    "records.export",
    "history.export",
    "populations.export",
    "queries.export",
    "queries.results.export",
    "objects.export",
    "field.export",
    "terrain.reference.export",
    "calendar.conflicts.export",
];
pub(in crate::ui::original) struct File {
    pub name: &'static str,
    pub ext: &'static str,
    pub data: Vec<u8>,
    pub count: usize,
    pub marker: Option<Value>,
    pub hierarchy: bool,
}
impl File {
    pub(in crate::ui::original) fn new(
        name: &'static str,
        ext: &'static str,
        data: Vec<u8>,
        count: usize,
    ) -> Self {
        Self {
            name,
            ext,
            data,
            count,
            marker: None,
            hierarchy: false,
        }
    }
    pub(super) fn table(title: &'static str, table: List, a: &Value) -> Local<Self> {
        let format = match a.get("format").map(Value::as_str) {
            None | Some(Some("xlsx")) => "xlsx",
            Some(Some("csv")) => "csv",
            _ => return Err("Format d’export inconnu."),
        };
        let n = table.rows().len();
        let data = table.export(&(0..n).collect::<Vec<_>>(), format)?;
        Ok(Self::new(title, format, data, n))
    }
}
impl Demo {
    fn visible_table(&mut self, a: &Value, rev: u64) -> Local<List> {
        if a["revision"] != rev {
            return Err("La révision du relevé a changé.");
        }
        if !a
            .get("view")
            .map_or(Some(false), Value::as_bool)
            .ok_or(BAD)?
        {
            return List::from_snapshot(self.table.headers.clone(), self.table.rows().to_vec());
        }
        let mut query = a.clone();
        query["limit"] = json!(500);
        query["offset"] = json!(0);
        let session = self.describe(json!({"revision":rev}));
        let page = self.read("records.list", &query, &session, &Value::Null, rev)?;
        let mut columns = page["columns"]
            .as_array()
            .ok_or(BAD)?
            .iter()
            .filter(|c| c["visible"] == true)
            .collect::<Vec<_>>();
        columns.sort_by_key(|c| c["displayIndex"].as_u64());
        let project = |row: &[String]| {
            columns
                .iter()
                .map(|c| {
                    row.get(c["sourceIndex"].as_u64().ok_or(BAD)? as usize)
                        .cloned()
                        .ok_or(BAD)
                })
                .collect::<Local<Vec<_>>>()
        };
        let rows = page["rows"].as_array().ok_or(BAD)?;
        if page["total"] != rows.len() {
            return Err("Vue incomplète. Réduisez la sélection.");
        }
        let values = rows
            .iter()
            .map(|r| {
                project(
                    self.table
                        .rows()
                        .get(r["index"].as_u64().ok_or(BAD)? as usize)
                        .ok_or(BAD)?,
                )
            })
            .collect::<Local<Vec<_>>>()?;
        List::from_snapshot(project(&self.table.headers)?, values)
    }
    pub(in crate::ui::original) fn documents(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<File> {
        match op {
            "records.export" => File::table("Tickets", self.visible_table(a, rev)?, a),
            "history.export" => File::table("Archive", self.archive_rows(a)?, a),
            "queries.results.export" => {
                let mut file = File::table("Resultats", self.query_export(a, rev)?, a)?;
                file.hierarchy = a["hierarchy"] == true;
                Ok(file)
            }
            "queries.export" => {
                let (data, n) = self.query_pack(a)?;
                Ok(File::new("Requetes", "json", data, n))
            }
            "populations.export" => {
                let (data, n) = self.inventory_data()?;
                Ok(File::new("Effectifs", "json", data, n))
            }
            "objects.export" => {
                let (data, n) = self.object_archive(a)?;
                Ok(File::new("Objets", "jsonl", data, n))
            }
            "field.export" => {
                let r = self.materiel("field.report", a, rev)?;
                let mut f = File::new(
                    "Preparation",
                    "html",
                    r["html"].as_str().ok_or(BAD)?.as_bytes().to_vec(),
                    1,
                );
                f.marker = Some(r["token"].clone());
                Ok(f)
            }
            "terrain.reference.export" => File::table(
                "Referentiel",
                self.ref_table(a, rev)?,
                &json!({"format":"csv"}),
            ),
            "calendar.conflicts.export" => {
                let report = self.export_versions(a, rev)?;
                Ok(File::new(
                    "Conflit-calendrier",
                    "json",
                    serde_json::to_vec_pretty(&report).map_err(|_| BAD)?,
                    1,
                ))
            }
            _ => Err(BAD),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn filtered_excel_roundtrip_keeps_visible_column_order_and_sorted_data() {
        let mut d = Demo::at(Value::Null, super::super::time("01/03/2024 08:00").unwrap()).unwrap();
        let s = d.describe(json!({"revision":8}));
        let columns = json!([{"sourceIndex":0,"displayIndex":3},{"sourceIndex":2,"visible":false}]);
        d.columns(&json!({"columns":columns,"revision":8}), &s, 8)
            .unwrap();
        let a = json!({"view":true,"format":"xlsx","revision":8,"transform":{"filters":[{"column":0,"operator":"gt","value":"55"}],"sorts":[{"column":0,"type":"number","descending":true}]}});
        let file = d.documents("records.export", &a, 8).unwrap();
        let reopened = List::excel(&file.data).unwrap();
        assert_eq!(file.count, 5);
        assert_eq!(reopened.headers.len(), 22);
        assert_eq!(reopened.headers[0], "Titre");
        assert_eq!(reopened.rows()[0][1], "60");
        assert_eq!(reopened.rows()[4][1], "56");
        assert!(d.documents("records.export", &a, 9).is_err());
        assert!(
            d.documents("records.export", &json!({"revision":8,"format":"exe"}), 8)
                .is_err()
        );
        assert!(
            d.documents("history.export", &json!({"id":"absent"}), 8)
                .is_err()
        );
        assert!(
            d.documents(
                "queries.results.export",
                &json!({"revision":8,"runId":"absent"}),
                8
            )
            .is_err()
        );
    }
}
