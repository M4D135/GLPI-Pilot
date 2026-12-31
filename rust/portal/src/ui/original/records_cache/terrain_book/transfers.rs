//! The host supplies the chosen file. Never accept a path, override a
//! parent link or mutate the working reference from a CSV preview.
use super::*;

pub(super) struct Import {
    token: String,
    version: u64,
    name: String,
    next: Value,
    changes: Vec<Value>,
}
impl Import {
    fn page(&self, a: &Value) -> Local<Value> {
        let mut v = paged(&self.changes, a)?;
        v["token"] = json!(self.token);
        v["draftVersion"] = json!(self.version);
        v["fileName"] = json!(self.name);
        for (field, kind) in [
            ("additions", "Ajout"),
            ("modifications", "Modification"),
            ("identical", "Identique"),
        ] {
            v[field] = json!(
                self.changes
                    .iter()
                    .filter(|row| row["kind"] == kind)
                    .count()
            );
        }
        Ok(v)
    }
}
fn export(data: &Value) -> Local<List> {
    entries::validate(data)?;
    let mut list = reference::table(data)?;
    let skip = rows(data, "cities")?.len();
    for (row, site) in list.iter_mut().skip(skip).zip(rows(data, "sites")?) {
        let slots = rows(site, "openings")?
            .iter()
            .map(|hour| {
                json!({
                    "Day":hour["day"],"From":hour["from"],"Until":hour["until"]
                })
            })
            .collect::<Vec<_>>();
        row[17] = serde_json::to_string(&slots).map_err(|_| INVALID)?;
    }
    List::from_snapshot(reference::CSV_COLUMNS.map(String::from).to_vec(), list)
}
impl Book {
    pub(super) fn transfer(
        &mut self,
        ctx: &Context<'_>,
        op: &str,
        a: &Value,
        io: &mut impl LocalIo,
    ) -> Local<Value> {
        match op {
            "export" => {
                self.check(a)?;
                io.export(export(&self.draft)?)
            }
            "import" => {
                self.check(a)?;
                let Some((name, csv)) = io.select()? else {
                    return Ok(json!({"cancelled":true}));
                };
                if csv.rows().len() > 8000 || csv.headers.len() > 22 {
                    return Err(
                        "Le référentiel dépasse 1 000 villes, 2 000 sites, 5 000 bâtiments ou le nombre de colonnes prévu.",
                    );
                }
                let (candidate, changes) = reference::merge::proposed(
                    &self.draft,
                    &csv.headers,
                    csv.rows(),
                    &mut team::guid,
                )?;
                let next = entries::normalize(candidate)?;
                let preview = Import {
                    token: io.token()?,
                    version: self.version,
                    name,
                    next,
                    changes,
                };
                let answer = preview.page(&Value::Null)?;
                self.import = Some(preview);
                Ok(answer)
            }
            "importPage" | "importApply" => {
                let preview = self
                    .import
                    .as_ref()
                    .ok_or("Choisissez le fichier CSV à comparer.")?;
                if text(a, "token", 40)? != preview.token || preview.version != self.version {
                    return Err(
                        "Le brouillon a changé depuis ce comparatif d’import. Reprenez le fichier.",
                    );
                }
                if op == "importPage" {
                    return preview.page(a);
                }
                if !flag(a, "confirmed", false)? {
                    return Err("Confirmez la fusion proposée dans le brouillon.");
                }
                self.replace(preview.next.clone(), false)?;
                self.state(ctx)
            }
            _ => Err(UNAVAILABLE),
        }
    }
}
