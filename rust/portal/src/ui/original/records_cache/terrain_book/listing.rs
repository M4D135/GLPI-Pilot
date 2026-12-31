use super::*;
use glpi_pilot::context::technician_display;
use std::collections::BTreeSet;

const NO_CITY: &str = "Commune non renseignée";
fn contains(raw: &str, needle: &str) -> bool {
    needle.is_empty() || raw.to_lowercase().contains(needle)
}
fn names<'a>(data: &'a Value, k: &str) -> Local<BTreeMap<&'a str, &'a str>> {
    Ok(rows(data, k)?
        .iter()
        .map(|r| (s(r, "id"), s(r, "name")))
        .collect())
}
fn listing(data: &Value, group: &str, search: &str) -> Local<Vec<Value>> {
    let cities = names(data, "cities")?;
    let sites = names(data, "sites")?;
    let mut list = Vec::new();
    for row in rows(data, group)? {
        let aliases = rows(row, "aliases")?
            .iter()
            .filter_map(Value::as_str)
            .collect::<Vec<_>>()
            .join(" ; ");
        let (parent, detail, count) = match group {
            "cities" => {
                let path = s(row, "territoryPath");
                let path = if path.is_empty() {
                    ["region", "department", "sector"]
                        .iter()
                        .map(|k| s(row, k))
                        .filter(|n| !n.is_empty())
                        .collect::<Vec<_>>()
                        .join(" / ")
                } else {
                    path.to_owned()
                };
                (path, s(row, "postalCode"), rows(row, "rules")?.len())
            }
            "sites" => (
                cities
                    .get(s(row, "cityId"))
                    .copied()
                    .unwrap_or(NO_CITY)
                    .to_owned(),
                s(row, "address"),
                rows(row, "openings")?.len(),
            ),
            _ => (
                sites
                    .get(s(row, "siteId"))
                    .copied()
                    .unwrap_or("")
                    .to_owned(),
                s(row, "floor"),
                0,
            ),
        };
        if [s(row, "name"), parent.as_str(), &aliases, detail]
            .iter()
            .any(|field| contains(field, search))
        {
            list.push(json!({"id":row["id"],"name":row["name"],"parent":parent,"aliases":aliases,"detail":detail,
                "rules":count,"latitude":row["latitude"],"longitude":row["longitude"]}))
        }
    }
    list.sort_by(|a, b| demo::vues::by_text(s(a, "name"), s(b, "name")));
    Ok(list)
}
fn technicians(file: &LocalFileState) -> Local<Vec<Value>> {
    let headers = native(file)?;
    let Some(&column) = file.mapping.indices(headers).get("assignee") else {
        return Ok(vec![]);
    };
    let mut workers = BTreeMap::<String, (String, usize)>::new();
    for row in file.table.rows() {
        let mut seen = BTreeSet::new();
        for entry in file.mapping.names("assignee", &row[column]) {
            let name = technician_display(&entry);
            let key = name.to_uppercase();
            if !name.is_empty() && seen.insert(key.clone()) {
                workers.entry(key).or_insert((name, 0)).1 += 1;
            }
        }
    }
    Ok(workers.into_iter().map(|(key,(label,count))|json!({"value":key,"label":label,"detail":format!("{count} lignes")})).collect())
}
fn choices(
    data: &Value,
    file: Option<&LocalFileState>,
    a: &Value,
    search: &str,
) -> Local<Vec<Value>> {
    let k = if a["kind"].is_null() {
        "city"
    } else {
        text(a, "kind", 20)?
    };
    let parent = text(a, "parent", 400)?;
    let mut result = vec![];
    match k {
        "city" | "site" | "place" => {
            let names = names(data, "cities")?;
            if k != "site" {
                for city in rows(data, "cities")? {
                    let id = s(city, "id");
                    let (key, detail) = if k == "place" {
                        (format!("city:{id}"), "Ville")
                    } else {
                        (id.to_owned(), s(city, "territoryPath"))
                    };
                    result.push(json!({"value":key,"label":city["name"],"detail":detail}));
                }
            }
            if k != "city" {
                for site in rows(data, "sites")? {
                    if k == "site" && !parent.is_empty() && site["cityId"] != parent {
                        continue;
                    }
                    let id = s(site, "id");
                    let key = if k == "place" {
                        format!("site:{id}")
                    } else {
                        id.to_owned()
                    };
                    let detail = names.get(s(site, "cityId")).copied().unwrap_or(NO_CITY);
                    result.push(json!({"value":key,"label":site["name"],"detail":detail}));
                }
            }
        }
        "header" => {
            if let Some(file) = file {
                result.extend(native(file)?.iter().map(
                    |header| json!({"value":header,"label":header,"detail":"Colonne du relevé"}),
                ))
            }
        }
        "technician" => {
            result =
                technicians(file.ok_or("Chargez un relevé pour consulter les localisations.")?)?
        }
        _ => return Err("Liste de choix inconnue."),
    }
    result.retain(|v| contains(s(v, "label"), search) || contains(s(v, "detail"), search));
    result.sort_by(|a, b| demo::vues::by_text(s(a, "label"), s(b, "label")));
    Ok(result)
}
pub(super) fn detail(d: &Value, a: &Value, rev: u64, version: u64) -> Local<Value> {
    let id = text(a, "id", 40)?;
    let kind = kind(a, false)?;
    let entry = rows(d, kind)?
        .iter()
        .find(|r| r["id"] == id)
        .ok_or(match kind {
            "cities" => "Ville absente du brouillon.",
            "sites" => "Site absent du brouillon.",
            _ => "Bâtiment absent du brouillon.",
        })?;
    Ok(json!({"revision":rev,"draftVersion":version,"entry":entry}))
}
pub(super) fn list(
    d: &Value,
    a: &Value,
    ctx: &Context<'_>,
    version: u64,
    lookup: bool,
) -> Local<Value> {
    let saved = lookup && flag(a, "saved", false)?;
    let _ = text(a, "kind", 20)?;
    let search = text(a, "search", 120)?.trim().to_lowercase();
    if lookup {
        text(a, "parent", 400)?;
    }
    let (offset, limit) = page(a)?;
    let result = if lookup {
        choices(if saved { ctx.effective } else { d }, ctx.file, a, &search)?
    } else {
        listing(d, kind(a, true)?, &search)?
    };
    let total = result.len();
    let mut answer = json!({"total":total,"offset":offset,"limit":limit,
        "items":result.into_iter().skip(offset).take(limit).collect::<Vec<_>>()});
    if !lookup {
        answer["revision"] = json!(ctx.revision);
        answer["draftVersion"] = json!(version);
    }
    Ok(answer)
}
