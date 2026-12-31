//! Build changes from the current revision. History, revision numbers and
//! series identities are assigned by the host, never by the web editor.
use super::*;

const UNKNOWN: &str = "L’occurrence à modifier n’appartient pas à cette série.";
const SPLIT: &str = "Le point de séparation n’appartient pas à cette série.";

fn original(a: &Value) -> Local<&str> {
    let s = field(a, "originalStartLocal")?;
    if s.is_empty() {
        Err("L’occurrence à modifier doit être précisée ; rechargez le rendez-vous.")
    } else {
        Ok(s)
    }
}
fn index(v: &Intervention, anchor: &str, err: &'static str) -> Local<usize> {
    let at = calendar::parse_local(anchor)?;
    let rule = v.recurrence.as_ref().ok_or(err)?;
    calendar::starts(&v.start_local, Some(rule), at)?
        .position(|d| d == at)
        .ok_or(err)
}
fn change_one(
    v: &mut Intervention,
    anchor: &str,
    mut replacement: Option<Intervention>,
) -> Local<()> {
    index(v, anchor, UNKNOWN)?;
    if let Some(next) = &mut replacement {
        next.id = v.id.clone();
        next.revision = v.revision;
        next.recurrence = None;
        next.exceptions.clear();
        next.history.clear();
        next.merge_base = None;
        next.validate_edit(true)?;
    }
    v.exceptions.retain(|e| e.original_start_local != anchor);
    v.exceptions.push(Exception {
        original_start_local: anchor.into(),
        cancelled: replacement.is_none(),
        replacement: replacement.map(Box::new),
    });
    Ok(())
}
fn rebase(old: &Intervention, next: &mut Intervention, split: Option<usize>) -> Local<()> {
    next.exceptions.clear();
    if next.recurrence.is_none() || old.exceptions.is_empty() {
        return Ok(());
    }
    // Bounded by 2000..2100 even for a daily series without a count.
    let last = calendar::parse_local("2100-12-31T23:59")?;
    let old_dates =
        calendar::starts(&old.start_local, old.recurrence.as_ref(), last)?.collect::<Vec<_>>();
    let new_dates =
        calendar::starts(&next.start_local, next.recurrence.as_ref(), last)?.collect::<Vec<_>>();
    for e in &old.exceptions {
        let at = calendar::parse_local(&e.original_start_local)?;
        let ix = old_dates.binary_search(&at).map_err(|_| UNKNOWN)?;
        let Some(ix) = ix.checked_sub(split.unwrap_or_default()) else {
            continue;
        };
        let Some(new) = new_dates.get(ix) else {
            continue;
        };
        let mut copy = e.clone();
        copy.original_start_local = calendar::format_local(*new);
        if split.is_some()
            && let Some(r) = &mut copy.replacement
        {
            r.id = next.id.clone();
            r.revision = 0;
        }
        next.exceptions.push(copy)
    }
    Ok(())
}

fn truncate(v: &mut Intervention, anchor: &str, ix: usize) -> Local<()> {
    if ix == 0 {
        return Err(SPLIT);
    }
    v.recurrence.as_mut().ok_or(SPLIT)?.count = Some(ix);
    v.exceptions
        .retain(|e| e.original_start_local.as_str() < anchor);
    Ok(())
}
fn shift_visit(v: &mut Intervention, minutes: i64) -> Local<()> {
    let add = |s: &str| -> Local<String> {
        Ok(calendar::format_local(
            calendar::parse_local(s)? + TimeDelta::minutes(minutes),
        ))
    };
    v.start_local = add(&v.start_local)?;
    v.end_local = add(&v.end_local)?;
    Ok(())
}

impl Transaction<'_> {
    fn previous(&self, a: &Value) -> Local<Intervention> {
        let id = field(a, "id")?;
        let visit = read_visit(self.cache, id)?;
        check_revision(self.cache, current(self.cache, id), expected(a)?)?;
        Ok(visit)
    }

    pub(super) fn save(&self, a: &Value) -> Local<Vec<Edit>> {
        let mut incoming = slots::input(a, self.view.zone)?;
        if incoming.id.is_empty() {
            incoming.id = team::guid()?
        }
        // A stray hyphen is not an alias for an existing appointment. Only
        // collapse the canonical 8-4-4-4-12 shape accepted by Guid.TryParse.
        let raw = incoming.id.trim();
        let compact =
            if raw.len() == 36 && [8, 13, 18, 23].iter().all(|&n| raw.as_bytes()[n] == b'-') {
                raw.replace('-', "")
            } else {
                raw.to_owned()
            }
            .to_ascii_lowercase();
        if team::identifier(&compact) {
            incoming.id = compact;
        }
        let current = current(self.cache, &incoming.id);
        if current.is_some_and(|item| item.kind != "calendar-intervention") {
            return Err("Cette identité n’appartient pas à une intervention.");
        }
        check_revision(self.cache, current, expected(a)?)?;
        let previous = current.map(|p| read_visit(self.cache, &p.id)).transpose()?;
        let mut scope = field(a, "scope")?;
        if !matches!(scope, "series" | "occurrence" | "following") {
            return Err("Choisissez cette occurrence, les suivantes ou la série entière.");
        }
        incoming.merge_base = None;
        let mut edit = if let Some(mut old) = previous {
            incoming.revision = old.revision;
            incoming.history = old.history.clone();
            incoming.series_id = old.series_id.clone();
            incoming.occurrence_offset = old.occurrence_offset;
            if scope == "following" && original(a)? == old.start_local {
                scope = "series"
            }
            if scope == "occurrence" && old.recurrence.is_some() {
                let anchor = original(a)?;
                change_one(&mut old, anchor, Some(incoming))?;
                let mut edit = Edit::new(old);
                edit.audit(
                    self.author,
                    "occurrence-updated",
                    &format!("Occurrence modifiée : {anchor}"),
                )?;
                return Ok(vec![edit]);
            }
            if old.recurrence.is_some() && scope != "occurrence" && flag(a, "reviewExceptions")? {
                old.exceptions = std::mem::take(&mut incoming.exceptions);
                old.validate_edit(false)?;
            }
            if scope == "following" {
                let anchor = original(a)?;
                let ix = index(&old, anchor, SPLIT)?;
                incoming.id = team::guid()?;
                incoming.revision = 0;
                if old.series_id.is_empty() {
                    incoming.series_id = old.id.clone()
                }
                incoming.occurrence_offset = old
                    .occurrence_offset
                    .checked_add(ix.try_into().map_err(|_| INVALID)?)
                    .ok_or(INVALID)?;
                if let Some(next) = &mut incoming.recurrence
                    && let Some(total) = old.recurrence.as_ref().and_then(|r| r.count)
                    && next.count == Some(total)
                {
                    next.count = Some(total.checked_sub(ix).ok_or(INVALID)?.max(1))
                }
                rebase(&old, &mut incoming, Some(ix))?;
                truncate(&mut old, anchor, ix)?;
                let mut before = Edit::new(old);
                before.audit(
                    self.author,
                    "series-split",
                    &format!("La suite de la série est planifiée séparément à partir du {anchor}."),
                )?;
                let mut after = Edit::new(incoming);
                after.audit(
                    self.author,
                    "series-created",
                    &format!(
                        "Suite de la série {} à partir du {anchor}.",
                        before.value.id
                    ),
                )?;
                return Ok(vec![before, after]);
            }
            rebase(&old, &mut incoming, None)?;
            Edit::new(incoming)
        } else {
            if scope != "series" {
                return Err(
                    "Une nouvelle intervention ne possède pas encore d’occurrence à modifier.",
                );
            }
            incoming.revision = 0;
            incoming.history.clear();
            incoming.series_id.clear();
            incoming.occurrence_offset = 0;
            Edit::new(incoming)
        };
        if current.is_none() {
            edit.audit(self.author, "created", "Intervention ajoutée au planning.")?
        } else {
            edit.audit(self.author, "updated", "Planification mise à jour.")?
        }
        Ok(vec![edit])
    }

    pub(super) fn remove(&self, a: &Value) -> Local<Edit> {
        let mut edit = Edit::new(self.previous(a)?);
        let scope = field(a, "scope")?;
        match scope {
            "occurrence" if edit.value.recurrence.is_some() => {
                change_one(&mut edit.value, original(a)?, None)?;
                edit.audit(
                    self.author,
                    "occurrence-cancelled",
                    "Occurrence retirée du planning.",
                )?;
            }
            "following"
                if original(a)? != edit.value.start_local && edit.value.recurrence.is_some() =>
            {
                let anchor = original(a)?;
                let ix = index(&edit.value, anchor, SPLIT)?;
                truncate(&mut edit.value, anchor, ix)?;
                edit.audit(
                    self.author,
                    "following-cancelled",
                    &format!("Suite de la série retirée à partir du {anchor}."),
                )?;
            }
            "series" | "occurrence" | "following" => {
                edit.audit(self.author, "removed", "Intervention retirée du planning.")?;
                edit.deleted = true;
            }
            _ => return Err("Portée de suppression inconnue."),
        }
        Ok(edit)
    }

    pub(super) fn shift(&self, a: &Value) -> Local<Vec<Edit>> {
        let rows = a["items"]
            .as_array()
            .filter(|v| (1..=50).contains(&v.len()))
            .ok_or("Sélectionnez entre 1 et 50 interventions.")?;
        let minutes = match a.get("minutes") {
            None => 0,
            Some(v) => v
                .as_i64()
                .filter(|n| (-525600..=525600).contains(n))
                .ok_or("Valeur numérique hors limites : minutes")?,
        };
        if minutes == 0 {
            return Err("Indiquez un décalage non nul en minutes.");
        }
        let mut selected = BTreeSet::new();
        let mut changes: Vec<Edit> = vec![];
        for item in rows {
            // A shift validates the expected revision before consulting the
            // stored item, even if the selected appointment no longer exists.
            let id = field(item, "id")?;
            let wanted = expected(item)?;
            let old = read_visit(self.cache, id)?;
            check_revision(self.cache, current(self.cache, id), wanted)?;
            let pos = changes
                .iter()
                .position(|e| e.value.id == old.id)
                .unwrap_or(changes.len());
            if pos == changes.len() {
                changes.push(Edit::new(old))
            }
            let edit = &mut changes[pos];
            let v = &mut edit.value;
            let anchor = if v.recurrence.is_some() {
                original(item)?.to_owned()
            } else {
                v.start_local.clone()
            };
            if !selected.insert((v.id.clone(), anchor.clone())) {
                return Err(
                    "Une intervention a été sélectionnée deux fois dans le même déplacement.",
                );
            }
            if v.recurrence.is_some() {
                let mut next = if let Some(x) = v
                    .exceptions
                    .iter()
                    .find(|e| e.original_start_local == anchor)
                    .and_then(|e| e.replacement.as_deref())
                {
                    x.clone()
                } else {
                    let mut x = v.clone();
                    let duration = calendar::parse_local(&x.end_local)?
                        - calendar::parse_local(&x.start_local)?;
                    x.start_local = anchor.clone();
                    x.end_local =
                        calendar::format_local(calendar::parse_local(&anchor)? + duration);
                    x
                };
                shift_visit(&mut next, minutes)?;
                change_one(v, &anchor, Some(next))?;
            } else {
                shift_visit(v, minutes)?
            }
            edit.audit(
                self.author,
                "shifted",
                &format!("Déplacement de {minutes} minutes : {anchor}."),
            )?;
        }
        Ok(changes)
    }
}
