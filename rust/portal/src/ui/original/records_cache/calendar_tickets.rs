//! Active calendar.tickets. Source rows, identities and bookings are obtained
//! locally. A calendar reference never promotes a file row into a GLPI URL.
use super::*;
use crate::{hash, signals};
use glpi_pilot::{
    context::{plain, technician_display},
    ticket::{self, treatment::contains},
};
use std::collections::{BTreeSet, HashMap};

const STALE: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const NO_SOURCE: &str = "Chargez un relevé ou la démonstration pour ouvrir cet espace.";
const SEARCH: &str = "Recherche de tickets invalide.";
const SUBSET: &str = "La sélection ne correspond plus à la recherche. Revenez à la liste.";
const SEARCH_SELECTION: &str = "La sélection de recherche n’existe plus. Revenez à la recherche.";
const SELECT: &str = "Choisissez au maximum 2 000 tickets à planifier.";
const ROW: &str = "Une ligne sélectionnée n’existe plus dans le relevé.";
const SCOPE: &str = "Une sélection de la carte est invalide. Rechargez les choix.";
const INVALID: &str = "Le catalogue des tickets est incomplet. Actualisez le relevé.";

fn selected(
    raw: &Value,
    size: usize,
    max: usize,
    too_many: &'static str,
    invalid: &'static str,
) -> Local<BTreeSet<usize>> {
    raw.as_array()
        .filter(|v| v.len() <= max)
        .ok_or(too_many)?
        .iter()
        .map(|n| {
            n.as_u64()
                .and_then(|n| usize::try_from(n).ok())
                .filter(|i| *i < size)
                .ok_or(invalid)
        })
        .collect()
}

// The shared search is over all matching source indices, before either list
// is paged. An explicit empty selection must not restore the whole catalogue.
pub(super) fn search_rows(
    file: Option<&LocalFileState>,
    settings: &Value,
    args: &Value,
    rev: u64,
) -> Local<Option<BTreeSet<usize>>> {
    let Some(q) = args.get("ticketSearch") else {
        return Ok(None);
    };
    if !q.is_object() {
        return Err(SEARCH);
    }
    if q["revision"] != rev {
        return Err(STALE);
    }
    let file = file.ok_or(NO_SOURCE)?;
    let len = file.table.rows().len();
    if let Some(raw) = q.get("indices") {
        selected(raw, len, 1_000_000, SEARCH_SELECTION, SEARCH_SELECTION)?;
    }
    if q.get("basketOnly").is_some_and(|v| !v.is_boolean()) {
        return Err("Choix invalide : basketOnly");
    }
    let mut scoped = file.scoped(q, settings, rev)?.unwrap_or_else(|| q.clone());
    if let Some(s) = scoped.get("search") {
        if s.is_null() {
            scoped["search"] = json!("");
        } else if s.as_str().is_none_or(|s| s.encode_utf16().count() > 4000) {
            return Err("Champ texte invalide : search");
        }
    }
    let rows = grid::selected_rows(&file.table, &scoped, &file.mapping)?
        .into_iter()
        .collect::<BTreeSet<_>>();
    let Some(raw) = q.get("selectedRows") else {
        return Ok(Some(rows));
    };
    let subset = selected(raw, len, 1_000_000, SUBSET, SUBSET)?;
    if !subset.is_subset(&rows) {
        return Err(SUBSET);
    }
    Ok(Some(subset))
}

fn text<'a>(v: &'a Value, max: usize, err: &'static str) -> Local<&'a str> {
    if v.is_null() {
        return Ok("");
    }
    v.as_str()
        .filter(|s| s.encode_utf16().count() <= max)
        .ok_or(err)
}
fn keys<'a>(
    a: &'a Value,
    field: &str,
    maximum: usize,
    width: usize,
    err: &'static str,
) -> Local<BTreeSet<&'a str>> {
    let Some(raw) = a.get(field) else {
        return Ok(BTreeSet::new());
    };
    raw.as_array()
        .filter(|v| v.len() <= maximum)
        .ok_or(err)?
        .iter()
        .map(|v| {
            v.as_str()
                .filter(|s| !s.trim().is_empty() && s.encode_utf16().count() <= width)
                .ok_or(SCOPE)
        })
        .collect()
}

fn number(
    v: Option<&Value>,
    default: usize,
    min: usize,
    max: usize,
    err: &'static str,
) -> Local<usize> {
    let Some(v) = v else { return Ok(default) };
    v.as_u64()
        .and_then(|n| usize::try_from(n).ok())
        .filter(|n| (min..=max).contains(n))
        .ok_or(err)
}

struct Filter<'a> {
    key: &'a str,
    search: &'a str,
    rows: Option<BTreeSet<usize>>,
    people: BTreeSet<&'a str>,
    teams: BTreeSet<&'a str>,
    unplanned: bool,
}

impl<'a> Filter<'a> {
    fn parse(a: &'a Value, size: usize, personal: &'a str) -> Local<Self> {
        let key = text(&a["ticketKey"], 300, "Champ texte invalide : ticketKey")?;
        let search = text(&a["search"], 300, "Champ texte invalide : search")?;
        let mut rows = a
            .get("indices")
            .map(|v| selected(v, size, 2000, SELECT, ROW))
            .transpose()?;
        if a.get("rowIndex").is_some() {
            rows.get_or_insert_with(BTreeSet::new).insert(number(
                a.get("rowIndex"),
                0,
                0,
                size.saturating_sub(1),
                "Valeur numérique hors limites : rowIndex",
            )?);
        }
        let mut people = keys(
            a,
            "technicians",
            200,
            400,
            "La sélection technicians accepte au maximum 200 éléments.",
        )?;
        let teams = keys(
            a,
            "teams",
            100,
            1200,
            "La sélection teams accepte au maximum 100 éléments.",
        )?;
        if text(&a["scope"], 20, "Champ texte invalide : scope")? == "mine" {
            people = BTreeSet::from([personal]);
        }
        let unplanned = a
            .get("unplanned")
            .map_or(Some(false), Value::as_bool)
            .ok_or("Choix invalide : unplanned")?;
        Ok(Self {
            key,
            search,
            rows,
            people,
            teams,
            unplanned,
        })
    }
    fn matches(&self, row: &Value, booked: &BTreeSet<String>) -> bool {
        let intersects = |field: &str, selected: &BTreeSet<&str>| {
            selected.is_empty()
                || row[field].as_array().is_some_and(|values| {
                    values
                        .iter()
                        .filter_map(Value::as_str)
                        .any(|s| selected.contains(s))
                })
        };
        let get = |k: &str| row[k].as_str().unwrap_or_default();
        (self.key.is_empty() || row["key"] == self.key)
            && (!self.unplanned || row["active"] == true && !booked.contains(get("key")))
            && (intersects("participantKeys", &self.people)
                || self.people.contains("@unassigned")
                    && row["participantKeys"].as_array().is_some_and(Vec::is_empty))
            && intersects("teamKeys", &self.teams)
            && (self.search.is_empty()
                || contains(
                    &format!("{} {} {}", get("id"), get("title"), get("location")),
                    self.search,
                ))
    }
}

type TeamIndex = HashMap<String, Vec<(usize, String)>>;

impl LocalFileState {
    pub(in crate::ui::original) fn calendar_teams(&self, settings: &Value) -> Local<Vec<Value>> {
        let file = self;
        // Reuse the dashboard's observed groups, custom weather rules and stable
        // team identifiers. Only one team per set of groups appears in 6.4.
        let b = demo::tableaux::weather::bootstrap(settings, 0, Some(&file.weather_source()))?;
        let mut teams = Vec::new();
        let mut seen = BTreeSet::new();
        for rule in b["focus"].as_array().ok_or(INVALID)? {
            let groups = rule["groups"]
                .as_array()
                .ok_or(INVALID)?
                .iter()
                .filter_map(Value::as_str)
                .map(str::to_uppercase)
                .collect::<BTreeSet<_>>();
            if !groups.is_empty() && seen.insert(groups.clone()) {
                teams.push(rule.clone());
            }
        }
        for g in b["groups"]
            .as_array()
            .ok_or(INVALID)?
            .iter()
            .filter_map(Value::as_str)
        {
            let groups = BTreeSet::from([g.to_uppercase()]);
            if seen.insert(groups.clone()) {
                teams.push(json!({"key":format!("group:{g}"),"label":g,"groups":[g]}));
            }
        }
        Ok(teams)
    }
}
fn teams(file: &LocalFileState, settings: &Value) -> Local<TeamIndex> {
    let teams = file
        .calendar_teams(settings)?
        .into_iter()
        .map(|team| {
            let key = team["key"].as_str().ok_or(INVALID)?.to_owned();
            let groups = team["groups"]
                .as_array()
                .ok_or(INVALID)?
                .iter()
                .filter_map(Value::as_str)
                .map(str::to_uppercase)
                .collect::<BTreeSet<_>>();
            Ok((key, groups))
        })
        .collect::<Local<Vec<_>>>()?;
    let mut index = TeamIndex::new();
    for (position, (key, groups)) in teams.into_iter().enumerate() {
        for group in groups {
            index
                .entry(group)
                .or_default()
                .push((position, key.clone()));
        }
    }
    Ok(index)
}

// Never infer a ticket URL from free text or accept a custom action, origin,
// deployment or route. An unprovable template leaves a local snapshot.
pub(super) fn ticket_pattern(site: &Site, template: &str) -> Option<String> {
    let path = format!("{}front/ticket.form.php", site.home());
    if template.is_empty() {
        return Some(format!("{path}?id={{id}}"));
    }
    if template.encode_utf16().count() > 8192
        || template.matches("{id}").count() != 1
        || template.contains(['#', '\\'])
        || template.chars().any(char::is_control)
    {
        return None;
    }
    let query = template.strip_prefix(&path)?.strip_prefix('?')?;
    let mut params = Vec::new();
    let mut valid = false;
    for (name, value) in ticket::parse_query(query)? {
        match name.as_str() {
            "id" if value == "{id}" => {
                params.push("id={id}".to_owned());
                valid = true;
            }
            "forcetab" | "_glpi_tab"
                if (1..=128).contains(&value.len())
                    && value
                        .bytes()
                        .all(|b| b.is_ascii_alphanumeric() || b"_$\\:.-".contains(&b)) =>
            {
                let encoded =
                    url::form_urlencoded::byte_serialize(value.as_bytes()).collect::<String>();
                params.push(format!("{name}={encoded}"));
            }
            _ => return None,
        }
    }
    valid.then(|| format!("{path}?{}", params.join("&")))
}

fn ticket_title(raw: &str) -> String {
    // Limit by UTF-16 code units, like the source client. The boundary can
    // bisect a surrogate pair, serialized as the Unicode replacement character.
    String::from_utf16_lossy(&raw.encode_utf16().take(2000).collect::<Vec<_>>())
}

fn file_key(s: &str) -> bool {
    s.strip_prefix("file:").is_some_and(|s| {
        s.len() == 64
            && s.bytes()
                .all(|b| b.is_ascii_digit() || matches!(b, b'a'..=b'f'))
    })
}

impl LocalFileState {
    pub(super) fn calendar_site(&self, settings: &Value) -> Local<Option<Site>> {
        let Some(home) = self
            .browser
            .as_deref()
            .filter(|_| !self.cached && !self.test_mode)
        else {
            return Ok(None);
        };
        let site = Site::parse(home).ok_or(INVALID)?;
        if archives::site(settings)? != site.home().trim_end_matches('/') {
            return Err(STALE);
        }
        Ok(Some(site))
    }

    fn local_installation(&self) -> String {
        if let Some(key) = self.fingerprint.as_deref().filter(|s| file_key(s)) {
            return key.to_owned();
        }
        let source = self.describe(json!({}), false);
        if let Some(run) = source["provenance"]["runId"]
            .as_str()
            .filter(|s| !s.is_empty())
        {
            return format!("local:{}", hash(run));
        }
        // Older local snapshots have no run UUID. Bind them to this observation
        // only, without deriving a GLPI address from the user's preferences.
        format!(
            "local:{}",
            hash(format!(
                "{}\n{}\n{}",
                self.name,
                self.loaded_at,
                self.fingerprint.as_deref().unwrap_or_default()
            ))
        )
    }

    pub(in crate::ui::original) fn calendar_catalog(&self, settings: &Value) -> Local<Vec<Value>> {
        let mut rows = vec![];
        self.each_ticket(settings, false, |_| true, |row| rows.push(row))?;
        Ok(rows)
    }

    pub(in crate::ui::original) fn dispatch_catalog(&self, settings: &Value) -> Local<Vec<Value>> {
        let mut rows = vec![];
        self.each_ticket(settings, true, |_| true, |row| rows.push(row))?;
        Ok(rows)
    }

    fn each_ticket(
        &self,
        settings: &Value,
        dispatch: bool,
        wanted: impl Fn(usize) -> bool,
        mut visit: impl FnMut(Value),
    ) -> Local<()> {
        use demo::terrain::reference::{self, detect::Matcher};
        let site = self.calendar_site(settings)?;
        let local = self.local_installation();
        let data = self.table.rows();
        let settings = self.settings(settings);
        let mapping = &self.mapping;
        let columns = mapping.indices(&self.table.headers);
        let Some(&id_col) = columns.get("id") else {
            return Ok(());
        };
        let conf = &settings["ticketDetails"];
        let headers = self
            .table
            .headers
            .iter()
            .map(String::as_str)
            .collect::<Vec<_>>();
        let teams = teams(self, settings)?;
        let mut places = settings["cities"].clone();
        let enabled = places["enabled"] == true
            && ["sites", "cities"]
                .iter()
                .any(|k| places[*k].as_array().is_some_and(|v| !v.is_empty()));
        if enabled {
            places["configuration"] = json!({"enabled":true, "locationColumn":places["locationColumn"],
                "titleColumn":places["titleColumn"],"sourcePriority":places["sourcePriority"]});
        }
        let matcher = enabled.then(|| Matcher::new(&places)).transpose()?;
        let title_column = places["titleColumn"]
            .as_str()
            .filter(|s| !s.is_empty())
            .map(|column| headers.iter().position(|v| *v == column))
            .unwrap_or_else(|| columns.get("title").copied());
        let details_column = conf["idColumn"].as_str().unwrap_or_default();
        let template = site.as_ref().and_then(|site| {
            ticket_pattern(site, conf["urlTemplate"].as_str().unwrap_or_default())
        });
        // Track the position of each key before any filtering: selecting only
        // one of two ambiguous rows must not re-enable a link. The dictionary
        // in 6.4 reuses the most recently freed slot after removing a duplicate.
        let mut slots = Vec::new();
        let mut free = Vec::new();
        let mut keys: HashMap<String, Option<usize>> = HashMap::new();
        for (i, row) in data.iter().enumerate() {
            let raw = mapping.normalize("id", row[id_col].trim());
            if raw.is_empty() {
                continue;
            }
            let number = template.as_ref().and_then(|_| {
                let row = row.iter().map(String::as_str).collect::<Vec<_>>();
                ticket::row_id(&headers, &row, details_column)?
                    .parse::<u64>()
                    .ok()
            });
            let key = if let (Some(site), Some(n)) = (&site, number) {
                team::ticket_key(site, n)?
            } else {
                hash(format!("{local}\n{raw}"))
            };
            use std::collections::hash_map::Entry;
            match keys.entry(key.clone()) {
                Entry::Vacant(entry) => {
                    let slot = free.pop().unwrap_or_else(|| {
                        slots.push(None);
                        slots.len() - 1
                    });
                    entry.insert(Some(slot));
                    slots[slot] = Some((i, key, number));
                }
                Entry::Occupied(mut entry) => {
                    if let Some(first) = entry.get_mut().take() {
                        slots[first] = None;
                        free.push(first);
                    }
                }
            }
        }
        drop(keys);
        for (i, key, number) in slots.into_iter().flatten() {
            if !wanted(i) {
                continue;
            }
            let row = &data[i];
            let cell = |role: &str| {
                columns
                    .get(role)
                    .map_or("", |&col| mapping.normalize(role, row[col].trim()))
            };
            let (id, url) = if let (Some(n), Some(pattern)) = (number, &template) {
                let id = n.to_string();
                let url = pattern.replace("{id}", &id);
                (id, url)
            } else {
                (cell("id").to_owned(), String::new())
            };
            let names = |role: &str| {
                columns
                    .get(role)
                    .map_or_else(Vec::new, |&col| mapping.names(role, row[col].trim()))
            };
            let mut owners = names("assignee")
                .iter()
                .map(|name| technician_display(name).to_uppercase())
                .collect::<Vec<_>>();
            owners.sort_by_cached_key(|s| plain(s));
            owners.dedup();
            let groups = names("group")
                .iter()
                .filter_map(|g| teams.get(&g.to_uppercase()))
                .flatten()
                .collect::<BTreeSet<_>>();
            let memberships = groups.into_iter().map(|(_, key)| key).collect::<Vec<_>>();
            let status = cell("status");
            let mut site_id = "";
            let mut address = "";
            let mut location = cell("location");
            let place;
            if let Some(matcher) = &matcher {
                let context: Value = headers
                    .iter()
                    .zip(row)
                    .map(|(&header, value)| (header.to_owned(), json!(value)))
                    .collect();
                let title = title_column.map_or("", |k| row[k].as_str());
                place = reference::decision(&places, matcher, title, &context, None)?;
                if place["siteState"] != "ambiguous" {
                    site_id = place["siteId"].as_str().unwrap_or_default();
                }
                if dispatch {
                    // Planning territories are cities, not named buildings.
                    location = place["cityName"]
                        .as_str()
                        .filter(|s| !s.is_empty())
                        .unwrap_or(location);
                } else if let Some(s) = places["sites"]
                    .as_array()
                    .into_iter()
                    .flatten()
                    .find(|s| !site_id.is_empty() && s["id"] == site_id)
                {
                    location = s["name"].as_str().unwrap_or(location);
                    address = s["address"].as_str().unwrap_or_default();
                } else if let Some(city) = place["cityName"].as_str().filter(|s| !s.is_empty()) {
                    location = city;
                }
            }
            let installation = site
                .as_ref()
                .filter(|_| !url.is_empty())
                .map_or(local.as_str(), |s| s.home().trim_end_matches('/'));
            visit(
                json!({"key":key,"installation":installation,"id":id,"url":url,"title":ticket_title(cell("title")),
                "rowIndex":i,"status":status,"type":cell("type"),"active":signals::status(status)<5,
                "siteId":site_id,"location":location,"address":address,"participantKeys":owners,"teamKeys":memberships,"due":cell("due")}),
            );
        }
        Ok(())
    }
}

fn authorize(role: Role, args: &Value, rev: u64) -> Local<()> {
    if role == Role::User {
        return Err(PROFILE);
    }
    if args.get("revision").is_some_and(|v| v != rev) {
        return Err(STALE);
    }
    Ok(())
}

fn page(
    file: Option<&LocalFileState>,
    settings: &Value,
    a: &Value,
    rev: u64,
    search: Option<&BTreeSet<usize>>,
    booked: impl FnOnce() -> Local<BTreeSet<String>>,
    cached: impl FnOnce(&str) -> Local<Option<Value>>,
) -> Local<Value> {
    let identity = match file.filter(|f| f.test_mode) {
        Some(file) => file.simulated_roster.personal().unwrap_or_default(),
        None => settings["dashboard"]["personalTechnician"]
            .as_str()
            .unwrap_or_default(),
    };
    let filter = Filter::parse(a, file.map_or(0, |f| f.table.rows().len()), identity)?;
    let taken = if filter.unplanned {
        booked()?
    } else {
        BTreeSet::new()
    };
    let default = filter
        .rows
        .as_ref()
        .map(BTreeSet::len)
        .filter(|n| *n > 0)
        .map_or(50, |n| n.min(2000));
    let offset = number(
        a.get("offset"),
        0,
        0,
        1_000_000,
        "Valeur numérique hors limites : offset",
    )?;
    let limit = number(
        a.get("limit"),
        default,
        1,
        2000,
        "Valeur numérique hors limites : limit",
    )?;
    let mut total = 0usize;
    let mut rows = Vec::new();
    if let Some(file) = file {
        file.each_ticket(
            settings,
            false,
            |i| {
                search.is_none_or(|s| s.contains(&i))
                    && filter.rows.as_ref().is_none_or(|s| s.contains(&i))
            },
            |row| {
                if filter.matches(&row, &taken) {
                    if total >= offset && rows.len() < limit {
                        rows.push(row);
                    }
                    total += 1;
                }
            },
        )?;
    }
    // A cached title can only be looked up by exact identity, never to
    // broaden an empty selection or a search in the current source.
    if total == 0
        && search.is_none()
        && !filter.key.is_empty()
        && filter.rows.is_none()
        && filter.search.is_empty()
        && filter.people.is_empty()
        && filter.teams.is_empty()
        && !filter.unplanned
        && let Some(row) = cached(filter.key)?
    {
        total = 1;
        if offset == 0 {
            rows.push(row);
        }
    }
    Ok(
        json!({"rows":rows,"tickets":rows,"total":total,"offset":offset,"limit":limit,
        "revision":rev,"sourceRevision":rev}),
    )
}

impl Host {
    pub(in crate::ui::original) fn calendar_search_rows(
        &mut self,
        args: &Value,
    ) -> Local<Option<BTreeSet<usize>>> {
        let role = self.profile.active();
        if role == Role::User || self.demo.is_some() {
            return Err(PROFILE);
        }
        let q = &args["ticketSearch"];
        if q["basketOnly"] == true
            && q["revision"] == self.revision
            && self.records_cache.live()
            && !self.records_cache.testing()
        {
            let profile = self.profile;
            let epoch = policy::generation();
            let valid = || {
                !policy::blocked() && policy::profile() == profile && policy::generation() == epoch
            };
            if !valid() {
                return Err(PROFILE);
            }
            let file = self.records_cache.file.as_mut().ok_or(NO_SOURCE)?;
            file.calendar_site(&self.settings.value)?;
            file.history_command(
                &work::local(self.check)?,
                role,
                valid,
                "records.list",
                q,
                self.revision,
            )?;
        }
        search_rows(
            self.records_cache.file.as_ref(),
            &self.settings.value,
            args,
            self.revision,
        )
    }

    pub(in crate::ui::original) fn active_calendar_tickets(
        &mut self,
        web: &Original,
        args: &Value,
    ) -> Local<Value> {
        let profile = self.profile;
        let epoch = policy::generation();
        let valid = || {
            !policy::blocked()
                && policy::profile() == profile
                && policy::generation() == epoch
                && web.local_source().is_some()
        };
        if !valid() || self.demo.is_some() {
            return Err(PROFILE);
        }
        authorize(profile.active(), args, self.revision)?;
        let search = self.calendar_search_rows(args)?;
        let file = self.records_cache.file.as_ref();
        let result = page(
            file,
            &self.settings.value,
            args,
            self.revision,
            search.as_ref(),
            || self.calendar_booked(web, args),
            |key| {
                if self.check
                    || self.records_cache.testing()
                    || key.len() != 64
                    || !key
                        .bytes()
                        .all(|b| b.is_ascii_digit() || matches!(b, b'a'..=b'f'))
                {
                    return Ok(None);
                }
                let site = match file {
                    Some(f) => f.calendar_site(&self.settings.value)?,
                    None => archives::site(&self.settings.value)
                        .ok()
                        .and_then(|s| Site::parse(&s)),
                };
                let Some(site) = site else { return Ok(None) };
                if !valid() {
                    return Err(PROFILE);
                }
                let base = work::local(self.check)?;
                let _guard = team::exclusive(&base.join("source-bibliotheque.lock"))?;
                if archives::read(&base)? != self.archives.source {
                    return Err(STALE);
                }
                if !valid() {
                    return Err(PROFILE);
                }
                let mut found = None;
                crate::desk::library(site.home(), self.check, None, |rows| {
                    for r in rows {
                        let (id, title) = r.calendar_reference();
                        if team::ticket_key(&site, id).as_deref() == Ok(key) {
                            found = Some(
                                json!({"key":key,"id":id.to_string(),"installation":site.home().trim_end_matches('/'),"url":site.ticket(id),
                            "title":title,"rowIndex":-1,"status":"Absent du relevé","type":"","active":false,"siteId":"","location":"","address":"","participantKeys":[],"teamKeys":[],"due":""}),
                            );
                            break;
                        }
                    }
                    String::new()
                })?;
                Ok(found)
            },
        );
        if !valid() {
            return Err(PROFILE);
        }
        result
    }
}

#[cfg(test)]
pub(in crate::ui::original) mod tests {
    use super::*;

    fn cases() -> Vec<Value> {
        serde_json::from_str(include_str!(
            "../../../../../parity/calendartickets-session.json"
        ))
        .unwrap()
    }

    pub(in crate::ui::original) fn source(case: &Value) -> Option<LocalFileState> {
        if case["source"] == "none" {
            return None;
        }
        let mut f = LocalFileState::new(
            "source".into(),
            List::from_snapshot(
                serde_json::from_value(case["headers"].clone()).unwrap(),
                serde_json::from_value(case["rows"].clone()).unwrap(),
            )
            .unwrap(),
            false,
        );
        f.mapping =
            demo::correspondance::State::restored(&json!({"columnMappings":case["columns"]}))
                .unwrap();
        f.fingerprint = case["fingerprint"].as_str().map(str::to_owned);
        if case["source"] == "browser" {
            f.browser = case["home"].as_str().map(str::to_owned);
        }
        Some(f)
    }

    pub(in crate::ui::original) fn settings(case: &Value) -> Value {
        let mut s = preferences::defaults();
        s["portalUrl"] = case["home"].clone();
        s
    }

    pub(in crate::ui::original) fn with_calendar(
        file: &LocalFileState,
        settings: &Value,
        role: Role,
        rev: u64,
        a: &Value,
        bookings: impl FnOnce() -> Local<BTreeSet<String>>,
    ) -> Local<Value> {
        authorize(role, a, rev)?;
        let rows = search_rows(Some(file), settings, a, rev)?;
        page(
            Some(file),
            settings,
            a,
            rev,
            rows.as_ref(),
            bookings,
            |_| Ok(None),
        )
    }

    fn query(file: Option<&LocalFileState>, s: &Value, rev: u64, a: &Value) -> Local<Value> {
        authorize(Role::Tech, a, rev)?;
        let rows = search_rows(file, s, a, rev)?;
        page(
            file,
            s,
            a,
            rev,
            rows.as_ref(),
            || Ok(BTreeSet::new()),
            |_| Ok(None),
        )
    }

    #[test]
    fn calendar_tickets_640_active_browser_local_file_and_no_source() {
        let mut count = 0;
        for case in cases() {
            let file = source(&case);
            let f = file.as_ref();
            let rev = case["revision"].as_u64().unwrap();
            let s = settings(&case);
            let catalog = f
                .map(|file| file.calendar_catalog(&s).unwrap())
                .unwrap_or_default();
            assert_eq!(json!(catalog), case["catalog"]);
            assert!(!json!(catalog).to_string().contains("INTERNE"));
            for step in case["calls"].as_array().unwrap() {
                let a = &step["input"];
                assert_eq!(authorize(Role::User, a, rev), Err(PROFILE));
                assert_eq!(
                    authorize(Role::Tech, a, rev),
                    authorize(Role::Admin, a, rev)
                );
                match query(f, &s, rev, a) {
                    Err(e) => assert_eq!(step["error"], e, "{a}"),
                    Ok(got) => {
                        assert!(step["error"].is_null(), "{a}");
                        let mut expected = step["page"].clone();
                        let selected = expected.as_object_mut().unwrap().remove("indices").unwrap();
                        let rows = selected
                            .as_array()
                            .unwrap()
                            .iter()
                            .map(|i| catalog.iter().find(|r| r["rowIndex"] == *i).unwrap())
                            .collect::<Vec<_>>();
                        expected["rows"] = json!(rows);
                        expected["tickets"] = json!(rows);
                        assert_eq!(got, expected, "{a}");
                    }
                }
                assert_eq!(step["delta"], 0);
                assert_eq!(step["events"], json!([]));
                count += 1;
            }
        }
        assert_eq!(count, 61);
    }

    #[test]
    fn calendar_tickets_excludes_booked_and_never_uses_cache_to_broaden_scopes() {
        let case = &cases()[1];
        let f = source(case).unwrap();
        let mut s = settings(case);
        s["dashboard"]["personalTechnician"] = json!("LUC BRUN");
        let catalog = f.calendar_catalog(&s).unwrap();
        let first = catalog[0]["key"].as_str().unwrap();
        let a = json!({"unplanned":true,"scope":"mine","technicians":["OTHER"]});
        let got = page(
            Some(&f),
            &s,
            &a,
            1,
            None,
            || Ok(BTreeSet::from([first.to_owned()])),
            |_| panic!(),
        )
        .unwrap();
        assert_eq!(got["total"], 1);
        assert_eq!(got["rows"][0]["id"], "43");
        assert_eq!(
            page(
                Some(&f),
                &s,
                &a,
                1,
                None,
                || Err("indisponible"),
                |_| panic!()
            ),
            Err("indisponible")
        );

        for filter in [
            json!({"indices":[]}),
            json!({"search":"absent"}),
            json!({"scope":"mine"}),
            json!({"teams":["absent"]}),
        ] {
            let mut a = filter;
            a["ticketKey"] = json!("absent");
            let reply = page(Some(&f), &s, &a, 1, None, || panic!(), |_| panic!()).unwrap();
            assert_eq!(reply["total"], 0);
        }
        let a = json!({"ticketKey":first});
        let none = BTreeSet::new();
        let empty = page(Some(&f), &s, &a, 1, Some(&none), || panic!(), |_| panic!()).unwrap();
        assert_eq!(empty["total"], 0);
        let cached = page(
            None,
            &s,
            &a,
            1,
            None,
            || panic!(),
            |k| {
                assert_eq!(k, first);
                Ok(Some(
                    json!({"key":k,"status":"Absent du relevé","rowIndex":-1}),
                ))
            },
        )
        .unwrap();
        assert_eq!(cached["total"], 1);
        assert_eq!(cached["tickets"][0]["rowIndex"], -1);
    }

    #[test]
    fn calendar_tickets_accepts_only_same_site_read_templates() {
        let case = &cases()[1];
        let f = source(case).unwrap();
        let mut s = settings(case);
        let row = |settings: &Value| {
            query(Some(&f), settings, 1, &json!({"rowIndex":0})).unwrap()["tickets"][0].clone()
        };
        let first = row(&s);
        s["ticketDetails"]["urlTemplate"] =
            json!("https://calendar.invalid/glpi/front/ticket.form.php?forcetab=Ticket$1&id={id}");
        let tab = row(&s);
        assert_eq!(tab["key"], first["key"]);
        assert_eq!(
            tab["url"],
            "https://calendar.invalid/glpi/front/ticket.form.php?forcetab=Ticket%241&id=41"
        );
        for unsafe_url in [
            "https://calendar.invalid/other/front/ticket.form.php?id={id}",
            "https://other.invalid/glpi/front/ticket.form.php?id={id}",
            "https://calendar.invalid/glpi/front/ticket.form.php?id={id}&action=delete",
            "https://calendar.invalid/glpi/front/ticket.form.php?id={id}&ID=2",
        ] {
            s["ticketDetails"]["urlTemplate"] = json!(unsafe_url);
            let local = row(&s);
            assert_ne!(local["key"], first["key"]);
            assert_eq!(local["url"], "");
            assert!(
                local["installation"]
                    .as_str()
                    .unwrap()
                    .starts_with("local:")
            );
        }
    }

    #[test]
    fn calendar_tickets_search_uses_all_rows_and_rejects_repeated_or_cross_site_links() {
        let case = &cases()[1];
        let mut f = source(case).unwrap();
        let mut s = settings(case);
        let mut rows: Vec<Vec<String>> = (1..=610)
            .map(|id| vec![id.to_string(), "Autre".to_owned()])
            .collect();
        rows[609][1] = "Dossier école".into();
        for _ in 0..2 {
            rows.push(vec!["0001".into(), "Doublon".into()]);
        }
        f.table = List::from_snapshot(vec!["ID".into(), "Titre".into()], rows).unwrap();
        let a = json!({"ticketSearch":{"revision":1,"search":"Dossier","selectedRows":[609],"limit":1,"offset":99}});
        let reply = query(Some(&f), &s, 1, &a).unwrap();
        assert_eq!(reply["total"], 1);
        assert_eq!(reply["tickets"][0]["id"], "610");
        let duplicate = query(Some(&f), &s, 1, &json!({"rowIndex":0})).unwrap();
        assert_eq!(duplicate["total"], 0);
        s["portalUrl"] = json!("https://other.invalid/glpi/");
        assert_eq!(f.calendar_catalog(&s), Err(STALE));
        f.browser = None;
        f.fingerprint = Some(format!("file:{}", "d".repeat(64)));
        let reply = query(Some(&f), &s, 1, &a).unwrap();
        assert_eq!(reply["tickets"][0]["url"], "");
        assert_eq!(
            reply["tickets"][0]["installation"],
            format!("file:{}", "d".repeat(64))
        );
        assert_eq!(
            ticket_title(&format!("{}📅", "x".repeat(1999)))
                .encode_utf16()
                .count(),
            2000
        );
    }
}
