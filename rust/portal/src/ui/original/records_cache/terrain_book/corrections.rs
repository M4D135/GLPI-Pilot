//! terrain.review.* et terrain.correction.* : session métier pure.
//! Aucune lecture/écriture de fichier ni réseau. L'hôte fournit
//! `source_key` vérifiée et `store` (liste camelCase), persiste `next`
//! puis appelle `acknowledge()` seulement en cas de succès.
use super::*;
use std::collections::{BTreeMap, BTreeSet};
use std::time::{Duration, Instant, SystemTime};

const PREPARE_ROWS: &str = "Choisissez de 1 à 2 000 tickets distincts du relevé.";
const UNIQUE_ID: &str = "Chaque correction exige une source identifiable et un identifiant de ticket unique dans tout le relevé. Aucun ticket n’a été modifié.";
const CHANGED_SELECTION: &str = "Le relevé, le référentiel ou les corrections ont changé. Rouvrez la sélection avant de poursuivre.";
const CACHE_UNAVAILABLE: &str =
    "Le relevé source du cache est indisponible. Rechargez le dernier relevé.";
const REVISION: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const NO_SOURCE: &str = "Chargez un relevé pour consulter les localisations.";

#[derive(Clone)]
struct Draft {
    token: String,
    revision: u64,
    source_key: String,
    rows: Vec<usize>,
    ticket_ids: Vec<String>,
    reference_fp: String,
    interpretation_fp: String,
    store_fp: String,
    expires: Instant,
}

#[derive(Clone)]
struct Correction {
    city_id: String,
    site_id: String,
    reason: String,
}

#[derive(Default, Clone)]
pub(super) struct Session {
    draft: Option<Draft>,
}

pub(super) struct Answer {
    pub value: Value,
    pub next: Option<Value>,
    pub preview: Option<Value>,
    pub projected: Option<List>,
}

pub(super) fn short(value: &str, maximum: usize) -> String {
    if value.encode_utf16().count() <= maximum {
        return value.to_owned();
    }
    let mut out = String::new();
    let mut used = 0;
    for ch in value.chars() {
        if used + ch.len_utf16() > maximum {
            break;
        }
        out.push(ch);
        used += ch.len_utf16();
    }
    out.push('…');
    out
}

pub(super) fn contains_ci(value: &str, term: &str) -> bool {
    use windows_sys::Win32::Globalization::{
        FIND_FROMSTART, FindNLSString, LOCALE_USER_DEFAULT, NORM_IGNORECASE,
    };
    if term.is_empty() {
        return true;
    }
    if value.is_empty() {
        return false;
    }
    let source: Vec<_> = value.encode_utf16().collect();
    let needle: Vec<_> = term.encode_utf16().collect();
    // SAFETY: Both slices are valid for their explicit UTF-16 lengths. The
    // validated row and filter limits fit the signed Windows character count.
    unsafe {
        FindNLSString(
            LOCALE_USER_DEFAULT,
            FIND_FROMSTART | NORM_IGNORECASE,
            source.as_ptr(),
            source.len() as i32,
            needle.as_ptr(),
            needle.len() as i32,
            std::ptr::null_mut(),
        ) >= 0
    }
}

fn cell(row: &[String], idx: Option<usize>) -> &str {
    idx.and_then(|i| row.get(i)).map_or("", String::as_str)
}

fn check_revision(ctx: &Context<'_>, a: &Value) -> Local<()> {
    if a.get("revision").and_then(Value::as_u64) != Some(ctx.revision) {
        return Err(REVISION);
    }
    Ok(())
}

pub(super) fn read_only_reason(ctx: &Context<'_>) -> &'static str {
    if ctx.file.is_some_and(|f| f.archive.is_some()) {
        "Cette archive conserve les localisations observées. Ouvrez le dernier relevé en cache ou importez une source pour corriger ses tickets."
    } else {
        ""
    }
}

fn is_cached(ctx: &Context<'_>) -> bool {
    ctx.file.is_some_and(|f| f.cached && f.archive.is_none())
}

fn source_file<'a>(ctx: &Context<'a>) -> Local<&'a LocalFileState> {
    ctx.file.ok_or(NO_SOURCE)
}

fn interpretation(ctx: &Context<'_>) -> String {
    crate::hash(
        json!([
            ctx.effective,
            ctx.file
                .map(|f| f.mapping.interpretation()["columnMappings"].clone())
                .unwrap_or(Value::Null),
            is_cached(ctx)
        ])
        .to_string(),
    )
}

fn reference_fp(ctx: &Context<'_>) -> String {
    crate::hash(ctx.saved.to_string())
}

fn store_fp(store: &Value) -> String {
    crate::hash(store.to_string())
}

fn num_row(a: &Value) -> Local<isize> {
    match a.get("row") {
        None | Some(Value::Null) => Ok(-1),
        Some(v) => v
            .as_i64()
            .map(|n| n as isize)
            .filter(|n| *n >= -1)
            .ok_or("Valeur numérique hors limites : row"),
    }
}

impl Session {
    /// Appelé uniquement après persistance de `next` et application de
    /// `projected` (ou mise à jour du cache). En cas d'échec, ne pas appeler.
    pub(super) fn acknowledge(&mut self) {
        self.draft = None;
    }

    fn require(&self, ctx: &Context<'_>, a: &Value, store: &Value) -> Local<&Draft> {
        let draft = self.draft.as_ref().ok_or(CHANGED_SELECTION)?;
        if text(a, "token", 40)? != draft.token.as_str()
            || draft.revision != ctx.revision
            || Instant::now() >= draft.expires
            || draft.reference_fp != reference_fp(ctx)
            || draft.interpretation_fp != interpretation(ctx)
            || draft.store_fp != store_fp(store)
        {
            return Err(CHANGED_SELECTION);
        }
        Ok(draft)
    }

    fn prepare(
        &mut self,
        ctx: &Context<'_>,
        a: &Value,
        source_key: &str,
        store: &Value,
        generate: impl FnOnce() -> Local<String>,
    ) -> Local<Value> {
        check_revision(ctx, a)?;
        let file = source_file(ctx)?;
        let native = native(file)?;
        let arg: &[Value] = a["rows"]
            .as_array()
            .map(Vec::as_slice)
            .ok_or("Données absentes ou trop volumineuses : rows")?;
        let total = file.table.rows().len();
        if arg.is_empty() || arg.len() > 2000 {
            return Err(PREPARE_ROWS);
        }
        let mut rows_vec = Vec::with_capacity(arg.len());
        for v in arg {
            rows_vec.push(
                v.as_i64()
                    .filter(|n| *n >= 0 && (*n as usize) < total)
                    .ok_or(PREPARE_ROWS)? as usize,
            );
        }
        if BTreeSet::from_iter(rows_vec.iter().copied()).len() != rows_vec.len() {
            return Err(PREPARE_ROWS);
        }
        let indices = file.mapping.indices(native);
        let id_idx = indices.get("id").copied();
        let (title_idx, _) =
            projection::resolve_title(ctx.effective, native, indices.get("title").copied());
        let mut counts: BTreeMap<String, usize> = BTreeMap::new();
        for row in file.table.rows() {
            *counts
                .entry(cell(row, id_idx).trim().to_owned())
                .or_default() += 1;
        }
        let ids: Vec<String> = rows_vec
            .iter()
            .map(|&r| cell(&file.table.rows()[r], id_idx).trim().to_owned())
            .collect();
        if source_key.is_empty()
            || ids
                .iter()
                .any(|id| id.is_empty() || counts.get(id) != Some(&1))
        {
            return Err(UNIQUE_ID);
        }
        let enrichment = projection::enrich(file, ctx.effective, source_key, store)?;
        let by_row: BTreeMap<usize, &Value> = enrichment
            .matches
            .iter()
            .filter_map(|m| m["rowIndex"].as_u64().map(|r| (r as usize, m)))
            .collect();
        let entries = store["overrides"]
            .as_array()
            .map(Vec::as_slice)
            .unwrap_or(&[]);
        let can_remove = ids.iter().any(|id| {
            entries
                .iter()
                .any(|e| s(e, "sourceKey") == source_key && s(e, "ticketId") == id)
        }) || rows_vec
            .iter()
            .any(|r| by_row.get(r).is_some_and(|m| m["isOverride"] == true));
        let token = generate()?;
        let value = json!({
            "token": token, "revision": ctx.revision, "count": rows_vec.len(),
            "canRemove": can_remove, "readOnlyReason": read_only_reason(ctx),
            "items": rows_vec.iter().enumerate().map(|(i, &r)| json!({
                "rowIndex": r, "id": ids[i],
                "title": short(cell(&file.table.rows()[r], title_idx).trim(), 2000),
                "cityName": by_row.get(&r).map(|m| s(m, "cityName")).unwrap_or(""),
                "siteName": by_row.get(&r).map(|m| s(m, "siteName")).unwrap_or(""),
                "isOverride": by_row.get(&r).is_some_and(|m| m["isOverride"] == true)
            })).collect::<Vec<_>>()
        });
        // The archive can describe a selection, but must never lend its
        // token to a subsequent batch operation on the working dictionary.
        self.draft = read_only_reason(ctx).is_empty().then(|| Draft {
            token: value["token"].as_str().unwrap_or("").to_owned(),
            revision: ctx.revision,
            source_key: source_key.to_owned(),
            rows: rows_vec,
            ticket_ids: ids,
            reference_fp: reference_fp(ctx),
            interpretation_fp: interpretation(ctx),
            store_fp: store_fp(store),
            expires: Instant::now() + Duration::from_secs(20 * 60),
        });
        Ok(value)
    }

    fn commit(
        &self,
        ctx: &Context<'_>,
        draft: &Draft,
        correction: Option<Correction>,
        preview: bool,
        store: &Value,
    ) -> Local<Answer> {
        if let Some(c) = &correction
            && (c.reason.trim().is_empty()
                || c.reason.encode_utf16().count() > 1000
                || c.reason.chars().any(char::is_control))
        {
            return Err(
                "Indiquez un motif lisible pour la correction (1 000 caractères au maximum).",
            );
        }
        if store_fp(store) != draft.store_fp {
            return Err("Les corrections ont changé. Rouvrez la sélection.");
        }
        let next = with_batch(
            store,
            correction.as_ref(),
            &draft.source_key,
            &draft.ticket_ids,
        )?;
        let file = source_file(ctx)?;
        if is_cached(ctx) {
            // Cache conservé : contrôle du site, pas de tableau fabriqué.
            // L'hôte met à jour le document de cache après persistance.
            let settings = file.settings.as_ref().ok_or(CACHE_UNAVAILABLE)?;
            if !settings.get("cities").is_some_and(Value::is_object) {
                return Err(CACHE_UNAVAILABLE);
            }
            if let Some(c) = &correction {
                let sites = rows(ctx.effective, "sites").map_err(|_| CACHE_UNAVAILABLE)?;
                if let Some(site) = sites.iter().find(|site| s(site, "id") == c.site_id)
                    && s(site, "cityId") != c.city_id
                {
                    return Err(
                        "Ce site a changé de commune depuis le relevé conservé. Réimportez la liste ou réalisez une nouvelle collecte avant de lui rattacher ces tickets.",
                    );
                }
            }
        }
        let enrichment = projection::enrich(file, ctx.saved, &draft.source_key, &next)?;
        if preview {
            let previous = projection::enrich(file, ctx.effective, &draft.source_key, store)?;
            let tickets = draft
                .rows
                .iter()
                .zip(&draft.ticket_ids)
                .map(|(&index, id)| {
                    let name = |data: &projection::Enrichment| {
                        data.matches.get(index).map(|r| r["siteName"].clone())
                    };
                    json!({"id":id,"before":name(&previous),"after":name(&enrichment)})
                })
                .collect::<Vec<_>>();
            return Ok(Answer {
                value: json!({"tickets":tickets,"before":indicators(file,ctx.effective,&previous.matches)?,
                "after":indicators(file,ctx.saved,&enrichment.matches)?}),
                next: None,
                preview: Some(next),
                projected: None,
            });
        }
        let projected = Some(projection::project(file, ctx.saved, &enrichment.matches)?);
        Ok(Answer {
            value: json!({"revision": ctx.revision.checked_add(1).ok_or(CHANGED_SELECTION)?, "count": draft.rows.len(), "removed": correction.is_none()}),
            next: Some(next),
            preview: None,
            projected,
        })
    }

    fn list(&self, ctx: &Context<'_>, a: &Value, source_key: &str, store: &Value) -> Local<Answer> {
        check_revision(ctx, a)?;
        let file = source_file(ctx)?;
        let native = native(file)?;
        let filter = if a["filter"].is_null() {
            "review"
        } else {
            text(a, "filter", 20)?
        };
        if !matches!(
            filter,
            "review" | "all" | "matched" | "unmatched" | "ambiguous" | "manual"
        ) {
            return Err("Filtre de localisation inconnu.");
        }
        let term = text(a, "search", 120)?.trim().to_owned();
        let (offset, limit) = page(a)?;
        let enrichment = projection::enrich(file, ctx.effective, source_key, store)?;
        let indices = file.mapping.indices(native);
        let id_idx = indices.get("id").copied();
        let (title_idx, _) =
            projection::resolve_title(ctx.effective, native, indices.get("title").copied());
        let empty: &[String] = &[];
        let filtered: Vec<&Value> = enrichment
            .matches
            .iter()
            .filter(|m| {
                let state = m["state"].as_u64().unwrap_or(3);
                let ok = match filter {
                    "review" => state != 0 && state != 4,
                    "matched" => state == 0 || state == 4,
                    "unmatched" => state == 1 || state == 3,
                    "ambiguous" => state == 2,
                    "manual" => m["isOverride"] == true,
                    _ => true,
                };
                if !ok {
                    return false;
                }
                let row = file
                    .table
                    .rows()
                    .get(m["rowIndex"].as_u64().unwrap_or(0) as usize)
                    .map(Vec::as_slice)
                    .unwrap_or(empty);
                contains_ci(cell(row, id_idx), &term)
                    || contains_ci(cell(row, title_idx), &term)
                    || contains_ci(s(m, "cityName"), &term)
                    || contains_ci(s(m, "siteName"), &term)
            })
            .collect();
        let count = |state: u64| {
            enrichment
                .matches
                .iter()
                .filter(|m| m["state"].as_u64() == Some(state))
                .count()
        };
        let items: Vec<Value> = filtered
            .iter()
            .skip(offset)
            .take(limit)
            .map(|m| {
                let row = file
                    .table
                    .rows()
                    .get(m["rowIndex"].as_u64().unwrap_or(0) as usize)
                    .map(Vec::as_slice)
                    .unwrap_or(empty);
                json!({
                    "rowIndex": m["rowIndex"], "id": short(cell(row, id_idx), 120),
                    "title": short(cell(row, title_idx), 2000),
                    "cityName": m["cityName"], "siteName": s(m, "siteName"),
                    "buildingName": s(m, "buildingName"), "state": m["state"],
                    "isOverride": m["isOverride"], "explanation": s(m, "explanation")
                })
            })
            .collect();
        Ok(Answer {
            value: json!({
                "revision": ctx.revision, "total": filtered.len(), "offset": offset, "limit": limit,
                "summary": {"applied": enrichment.applied, "matchedCount": count(0),
                    "siteOnlyCount": count(4), "unmatchedCount": count(1),
                    "ambiguousCount": count(2), "titleUnavailableCount": count(3),
                    "manualCount": enrichment.matches.iter().filter(|m| m["isOverride"] == true).count(),
                    "message": enrichment.message},
                "items": items
            }),
            next: None,
            preview: None,
            projected: None,
        })
    }

    fn detail(
        &self,
        ctx: &Context<'_>,
        a: &Value,
        source_key: &str,
        store: &Value,
    ) -> Local<Answer> {
        check_revision(ctx, a)?;
        let file = source_file(ctx)?;
        let row = num_row(a)?;
        let enrichment = projection::enrich(file, ctx.effective, source_key, store)?;
        let found = enrichment
            .matches
            .iter()
            .find(|m| m["rowIndex"].as_u64() == Some(row.max(0) as u64))
            .ok_or("Ligne absente du relevé.")?;
        let native = native(file)?;
        let row_data: &[String] = file
            .table
            .rows()
            .get(row as usize)
            .ok_or("Ligne absente du relevé.")?;
        let indices = file.mapping.indices(native);
        let id_idx = indices.get("id").copied();
        let (title_idx, _) =
            projection::resolve_title(ctx.effective, native, indices.get("title").copied());
        let id = cell(row_data, id_idx).trim().to_owned();
        let raw_title = cell(row_data, title_idx).to_owned();
        let title = short(&raw_title, 20_000);
        let correction = store["overrides"]
            .as_array()
            .into_iter()
            .flatten()
            .find(|e| s(e, "sourceKey") == source_key && s(e, "ticketId") == id)
            .cloned()
            .unwrap_or(Value::Null);
        Ok(Answer {
            value: json!({
                "revision": ctx.revision, "row": row, "id": id, "title": title,
                "titleTruncated": raw_title.encode_utf16().count() > 20_000,
                "match": found, "highlights": detect::highlights(&title, found),
                "correction": correction,
                "fields": native.iter().take(100).enumerate().map(|(i, name)| json!({
                    "name": name, "value": short(row_data.get(i).map_or("", String::as_str), 2000)
                })).collect::<Vec<_>>()
            }),
            next: None,
            preview: None,
            projected: None,
        })
    }

    fn sites(&self, ctx: &Context<'_>, a: &Value, store: &Value) -> Local<Value> {
        self.require(ctx, a, store)?;
        let term = text(a, "search", 120)?.trim().to_owned();
        let (offset, limit) = page(a)?;
        let cities: BTreeMap<&str, &Value> = rows(ctx.saved, "cities")?
            .iter()
            .map(|c| (s(c, "id"), c))
            .collect();
        let mut items: Vec<Value> = rows(ctx.saved, "sites")?
            .iter()
            .filter(|site| {
                contains_ci(s(site, "name"), &term)
                    || site["aliases"].as_array().is_some_and(|aliases| {
                        aliases
                            .iter()
                            .any(|alias| contains_ci(alias.as_str().unwrap_or(""), &term))
                    })
                    || cities
                        .get(s(site, "cityId"))
                        .is_some_and(|city| contains_ci(s(city, "name"), &term))
            })
            .map(|site| {
                let city_name = cities
                    .get(s(site, "cityId"))
                    .map(|c| s(c, "name"))
                    .unwrap_or("Commune non renseignée");
                json!({"value": s(site, "id"), "label": s(site, "name"),
                    "detail": format!("{city_name} · {} · {}", s(site, "address"), s(site, "id"))})
            })
            .collect();
        items.sort_by(|a, b| demo::vues::by_text(s(a, "label"), s(b, "label")));
        Ok(
            json!({"total": items.len(), "offset": offset, "limit": limit,
            "items": items.into_iter().skip(offset).take(limit).collect::<Vec<_>>()}),
        )
    }

    fn correct(
        &mut self,
        ctx: &Context<'_>,
        a: &Value,
        source_key: &str,
        store: &Value,
        generate: impl FnOnce() -> Local<String>,
    ) -> Local<Answer> {
        check_revision(ctx, a)?;
        if !read_only_reason(ctx).is_empty() {
            return Err(read_only_reason(ctx));
        }
        let city_id = text(a, "cityId", 40)?.to_owned();
        let site_id = text(a, "siteId", 40)?.to_owned();
        let reason = text(a, "reason", 1000)?.trim().to_owned();
        let remove = city_id.is_empty() && site_id.is_empty();
        let mut city_id = city_id;
        if !site_id.is_empty() {
            let site = rows(ctx.saved, "sites")?
                .iter()
                .find(|site| s(site, "id") == site_id)
                .ok_or("Le site choisi n’est pas enregistré dans le référentiel de travail.")?;
            city_id = s(site, "cityId").to_owned();
        }
        if !city_id.is_empty()
            && !rows(ctx.saved, "cities")?
                .iter()
                .any(|city| s(city, "id") == city_id)
        {
            return Err("La commune choisie n’est pas enregistrée dans le référentiel de travail.");
        }
        let row = num_row(a)?;
        self.prepare(
            ctx,
            &json!({"revision": ctx.revision, "rows": [row]}),
            source_key,
            store,
            generate,
        )?;
        let draft = self.draft.clone().ok_or(CHANGED_SELECTION)?;
        self.commit(
            ctx,
            &draft,
            if remove {
                None
            } else {
                Some(Correction {
                    city_id,
                    site_id,
                    reason,
                })
            },
            false,
            store,
        )
    }

    fn apply(
        &self,
        ctx: &Context<'_>,
        a: &Value,
        source_key: &str,
        store: &Value,
    ) -> Local<Answer> {
        let draft = self.require(ctx, a, store)?.clone();
        if source_key != draft.source_key {
            return Err(CHANGED_SELECTION);
        }
        if !read_only_reason(ctx).is_empty() {
            return Err(read_only_reason(ctx));
        }
        let remove = flag(a, "remove", false)?;
        let site_id = text(a, "siteId", 40)?.to_owned();
        let reason = text(a, "reason", 1000)?.trim().to_owned();
        let preview = flag(a, "preview", false)?;
        let site = if remove {
            None
        } else {
            Some(
                rows(ctx.saved, "sites")?
                    .iter()
                    .find(|site| s(site, "id") == site_id)
                    .ok_or("Choisissez un site enregistré dans le référentiel de travail.")?,
            )
        };
        self.commit(
            ctx,
            &draft,
            site.map(|site| Correction {
                city_id: s(site, "cityId").to_owned(),
                site_id: s(site, "id").to_owned(),
                reason,
            }),
            preview,
            store,
        )
    }

    pub(super) fn request(
        &mut self,
        ctx: &Context<'_>,
        op: &str,
        a: &Value,
        source_key: &str,
        store: &Value,
        generate: impl FnOnce() -> Local<String>,
    ) -> Local<Answer> {
        if matches!(op, "terrain.correction.apply" | "terrain.correction.sites")
            && self
                .draft
                .as_ref()
                .is_some_and(|d| d.source_key != source_key)
        {
            return Err(CHANGED_SELECTION);
        }
        match op {
            "terrain.review.list" => self.list(ctx, a, source_key, store),
            "terrain.review.detail" => self.detail(ctx, a, source_key, store),
            "terrain.review.correct" => self.correct(ctx, a, source_key, store, generate),
            "terrain.correction.prepare" => Ok(Answer {
                value: self.prepare(ctx, a, source_key, store, generate)?,
                next: None,
                preview: None,
                projected: None,
            }),
            "terrain.correction.sites" => Ok(Answer {
                value: self.sites(ctx, a, store)?,
                next: None,
                preview: None,
                projected: None,
            }),
            "terrain.correction.apply" => self.apply(ctx, a, source_key, store),
            _ => Err(UNAVAILABLE),
        }
    }
}

fn with_batch(
    store: &Value,
    correction: Option<&Correction>,
    source: &str,
    ids: &[String],
) -> Local<Value> {
    let mut next = store.clone();
    let ids_set: BTreeSet<_> = ids.iter().map(String::as_str).collect();
    if ids_set.is_empty() || ids_set.len() != ids.len() {
        return Err(PREPARE_ROWS);
    }
    for key in ["overrides", "removedCorrections"] {
        next[key]
            .as_array_mut()
            .ok_or(INVALID)?
            .retain(|r| s(r, "sourceKey") != source || !ids_set.contains(s(r, "ticketId")));
    }
    let now: chrono::DateTime<chrono::Utc> = SystemTime::now().into();
    let stamp = now.to_rfc3339();
    for ticket in ids {
        let mut row = json!({"sourceKey":source,"ticketId":ticket,"updatedUtc":stamp});
        let key = if let Some(c) = correction {
            row["cityId"] = json!(c.city_id);
            row["siteId"] = json!(c.site_id);
            row["reason"] = json!(c.reason);
            row["explicit"] = json!(true);
            "overrides"
        } else {
            "removedCorrections"
        };
        next[key].as_array_mut().ok_or(INVALID)?.push(row);
    }
    overrides::validate(&next)?;
    Ok(next)
}
fn indicators(file: &LocalFileState, dict: &Value, matches: &[Value]) -> Local<Value> {
    let cols = file.mapping.indices(native(file)?);
    let status = cols.get("status").copied();
    let (mut missing, mut ambiguous) = (0, 0);
    let mut cities = BTreeSet::new();
    for (i, row) in file.table.rows().iter().enumerate() {
        let code = crate::signals::status(file.mapping.normalize("status", cell(row, status)));
        if !matches!(code, 1..=4) {
            continue;
        }
        let found = matches.get(i).unwrap_or(&Value::Null);
        match found["state"].as_u64() {
            Some(0) => {
                cities.insert(s(found, "cityId"));
            }
            Some(2) => ambiguous += 1,
            _ => missing += 1,
        }
    }
    let mut points = rows(dict, "cities")?
        .iter()
        .filter(|c| cities.contains(s(c, "id")))
        .map(|c| crate::atlas::Place {
            id: s(c, "id").to_owned(),
            name: s(c, "name").to_owned(),
            lat: c["latitude"].as_f64(),
            lon: c["longitude"].as_f64(),
        })
        .collect::<Vec<_>>();
    points.sort_by_key(|p| (p.name.to_lowercase(), p.id.clone()));
    let km = (points.len() > 1 && points.iter().all(|p| p.lat.is_some() && p.lon.is_some()))
        .then(|| crate::atlas::distance(&points));
    Ok(json!({"visits":cities.len(),"missing":missing,"ambiguous":ambiguous,"km":km}))
}
