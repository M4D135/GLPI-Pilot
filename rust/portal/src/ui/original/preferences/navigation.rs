//! Reconstruct the legacy group order before merging routes. Retain the
//! original order of first occurrences, including in the hidden tool list.
use super::*;

const GROUPS: &[(&str, &[&str])] = &[
    ("pinned", &[]),
    ("workspace", &["home", "day", "alerts"]),
    (
        "pilot",
        &[
            "pilot-weather",
            "pilot-summary",
            "pilot-groups",
            "pilot-categories",
            "pilot-oldest",
            "pilot-followup",
            "pilot-participants",
            "pilot-sites",
            "pilot-settings",
        ],
    ),
    (
        "collect",
        &["collect", "sources", "records", "quality", "mapping"],
    ),
    (
        "analyze",
        &["dashboard", "queries", "history", "populations", "language"],
    ),
    (
        "work",
        &[
            "tickets",
            "enrichment",
            "library",
            "technicians",
            "planning",
        ],
    ),
    (
        "terrain",
        &[
            "terrain-map",
            "terrain-reference",
            "terrain-review",
            "tours",
        ],
    ),
    (
        "admin",
        &["settings", "automation", "updates", "operations", "help"],
    ),
];

fn space(route: &str) -> &str {
    match route {
        "home" | "day" | "alerts" => "home",
        "records" | "tickets" => "records",
        "pilot" | "pilot-weather" | "pilot-summary" | "pilot-groups" | "pilot-categories"
        | "pilot-oldest" | "pilot-followup" | "pilot-participants" | "dashboard" | "queries"
        | "history" | "technicians" | "planning" | "language" => "pilot",
        "interventions" | "terrain-map" | "pilot-sites" | "terrain-reference"
        | "terrain-review" | "populations" | "tours" => "interventions",
        "assistant" | "relais" => route,
        "data" | "collect" | "sources" | "library" | "quality" | "mapping" | "enrichment" => "data",
        "settings" | "automation" | "updates" | "help" | "operations" | "pilot-settings" => {
            "settings"
        }
        _ => "",
    }
}
fn unique<'a>(items: impl IntoIterator<Item = &'a str>) -> Vec<&'a str> {
    let mut result = Vec::new();
    for x in items {
        if !result.contains(&x) {
            result.push(x)
        }
    }
    result
}
fn legacy_hidden<'a>(selected: &[&'a str]) -> Vec<&'a str> {
    let mut result: Vec<_> = selected
        .iter()
        .copied()
        .filter(|x| matches!(*x, "language" | "enrichment" | "populations"))
        .collect();
    for (name, core) in [
        (
            "pilot",
            &[
                "pilot-weather",
                "pilot-summary",
                "pilot-groups",
                "dashboard",
                "history",
            ][..],
        ),
        ("records", &["records", "tickets"][..]),
        (
            "terrain-map",
            &[
                "terrain-map",
                "pilot-sites",
                "terrain-reference",
                "terrain-review",
                "tours",
            ][..],
        ),
        (
            "data",
            &["collect", "sources", "library", "quality", "mapping"][..],
        ),
    ] {
        if matches!(name, "pilot" | "data") && selected.contains(&name)
            || core.iter().all(|k| selected.contains(k))
        {
            result.push(name);
        }
    }
    result
}
fn list(value: &Value) -> Local<Vec<&str>> {
    if value.is_null() {
        return Ok(vec![]);
    }
    value
        .as_array()
        .ok_or(INVALID)?
        .iter()
        .filter(|v| !v.is_null())
        .map(|v| v.as_str().ok_or(INVALID))
        .collect()
}
pub(super) fn set(input: &Value, out: &mut Value) -> Local<()> {
    let version = integer(input, "navigationDefaultsVersion", 0)?;
    let rename = |s| {
        if s == "assistant" && version < 4 {
            "language"
        } else {
            s
        }
    };
    let read = |k: &str| -> Local<Vec<&str>> {
        Ok(unique(
            list(&input[k])?
                .into_iter()
                .map(rename)
                .filter(|x| !space(x).is_empty()),
        ))
    };
    let mut order = read("navigationOrder")?;
    let pinned = read("pinnedNavigation")?;
    let mut hidden = read("hiddenNavigation")?;
    if version < 1 {
        hidden = unique(
            hidden
                .into_iter()
                .chain(["language", "enrichment", "populations"]),
        )
    }
    let group = |name: &&str| GROUPS.iter().any(|(s, _)| s == name);
    let mut groups = unique(
        list(&input["navigationGroupOrder"])?
            .into_iter()
            .filter(group),
    );
    let mut assign = std::collections::BTreeMap::new();
    if !input["navigationGroups"].is_null() {
        let pairs = input["navigationGroups"].as_object().ok_or(INVALID)?;
        for (page, id) in pairs {
            if id.is_null() {
                continue;
            }
            let name = id.as_str().ok_or(INVALID)?;
            if version < 4 && page == "language" && pairs.contains_key("assistant") {
                continue;
            }
            if name != "pinned" && group(&name) && !space(page).is_empty() {
                assign.insert(rename(page.as_str()), name);
            }
        }
    }
    if version < 2 {
        if !order.is_empty() || !groups.is_empty() || !assign.is_empty() {
            for (i, &(name, _)) in GROUPS.iter().enumerate() {
                if groups.contains(&name) {
                    continue;
                }
                let at = GROUPS[..i]
                    .iter()
                    .rev()
                    .find_map(|(prev, _)| groups.iter().position(|g| g == prev))
                    .map_or(0, |p| p + 1);
                groups.insert(at, name);
            }
            order = unique(
                order
                    .into_iter()
                    .chain(GROUPS.iter().flat_map(|(_, pages)| pages.iter().copied())),
            );
            order.sort_by_key(|page| {
                let name = if pinned.contains(page) {
                    "pinned"
                } else {
                    assign
                        .get(page)
                        .copied()
                        .or_else(|| {
                            GROUPS
                                .iter()
                                .find(|(_, pages)| pages.contains(page))
                                .map(|(g, _)| *g)
                        })
                        .unwrap_or("admin")
                };
                groups.iter().position(|g| *g == name)
            });
        }
        hidden = legacy_hidden(&hidden);
    }
    let split = |items: Vec<&str>| {
        let mut routes = vec![];
        for value in items {
            if version < 4 && value == "relais" {
                routes.push("assistant");
            }
            routes.push(value)
        }
        json!(routes)
    };
    out["navigationDefaultsVersion"] = json!(version.max(4));
    out["navigationOrder"] = split(unique(order.into_iter().map(space)));
    out["pinnedNavigation"] = json!(
        unique(pinned.into_iter().map(space))
            .into_iter()
            .map(|s| if s == "relais" && version < 4 {
                "assistant"
            } else {
                s
            })
            .collect::<Vec<_>>()
    );
    out["hiddenNavigation"] = split(unique(
        hidden
            .into_iter()
            .map(|s| {
                if s == "terrain-map" {
                    "interventions"
                } else {
                    s
                }
            })
            .filter(|s| {
                matches!(
                    *s,
                    "pilot"
                        | "records"
                        | "interventions"
                        | "assistant"
                        | "relais"
                        | "data"
                        | "language"
                        | "enrichment"
                        | "populations"
                )
            }),
    ));
    Ok(())
}
