use super::*;

fn visit(item: &team::Item) -> Local<Intervention> {
    if item.kind != "calendar-intervention" {
        return Err(INVALID);
    }
    let mut x: Intervention =
        serde_json::from_value(serde_json::to_value(item).map_err(|_| INVALID)?["payload"].take())
            .map_err(|_| INVALID)?;
    x.revision = item.local_revision();
    (x.id == item.id && x.valid(false))
        .then_some(x)
        .ok_or(INVALID)
}
pub(super) fn version(item: &team::Item) -> Local<Value> {
    item.validate()?;
    let raw = serde_json::to_value(item).map_err(|_| INVALID)?;
    let mut intervention = Value::Null;
    let mut resource = Value::Null;
    match item.kind.as_str() {
        "calendar-intervention" => intervention = json!(visit(item)?),
        "calendar-resource" => {
            let p = &raw["payload"];
            let key = p["key"].as_str().ok_or(INVALID)?;
            if view::resource_id(key) != item.id || !label(key, 400) {
                return Err(INVALID);
            }
            resource = json!({"key":key,"label":p["label"],"teamKeys":p["teamKeys"],
                "timeZoneId":p["timeZoneId"],"workPeriods":p["workPeriods"],
                "capacityDays":p["capacityDays"],"active":p["active"]});
        }
        _ => return Err(INVALID),
    }
    Ok(
        json!({"id":item.id,"kind":item.kind,"title":item.title,"revision":item.local_revision(),
        "deleted":item.deleted,"author":item.author,"updatedAt":raw["updatedAt"],
        "intervention":intervention,"resource":resource}),
    )
}
pub(in super::super) fn fields(v: &Intervention) -> Local<BTreeMap<String, String>> {
    let mut keys = v.participant_keys.clone();
    keys.sort_by(|a, b| a.encode_utf16().cmp(b.encode_utf16()));
    let parts = [
        (
            "schedule",
            json!({"startLocal":v.start_local,"endLocal":v.end_local,"timeZoneId":v.time_zone_id,
            "startOffsetMinutes":v.start_offset_minutes,"endOffsetMinutes":v.end_offset_minutes,"allDay":v.all_day}),
        ),
        (
            "place",
            json!({"siteId":v.site_id,"location":v.location,"address":v.address,"remote":v.remote}),
        ),
        ("participants", json!(keys)),
        ("notes", json!(v.notes)),
        (
            "details",
            json!({"title":v.title,"kind":v.kind,"state":v.state,"tickets":v.tickets,"contact":v.contact,
            "equipment":v.equipment,"requiredSkills":v.required_skills,"travelBeforeMinutes":v.travel_before_minutes,
            "travelAfterMinutes":v.travel_after_minutes,"reminderMinutes":v.reminder_minutes}),
        ),
    ];
    parts
        .into_iter()
        .map(|(k, p)| {
            Ok((
                k.to_owned(),
                crate::hash(team::wire(&p, false)?).to_ascii_uppercase(),
            ))
        })
        .collect()
}
fn pair(a: &team::Item, b: &team::Item) -> bool {
    a.id == b.id
        && a.kind == "calendar-intervention"
        && a.kind == b.kind
        && !a.deleted
        && !b.deleted
}
fn multiple(a: &Intervention, b: &Intervention) -> bool {
    a.recurrence.is_some() || b.recurrence.is_some() || a.series_id != b.series_id
}
pub(super) fn suggest(a: &team::Item, b: &team::Item) -> Local<Value> {
    if !pair(a, b) {
        return Ok(Value::Null);
    }
    let (a, b) = (visit(a)?, visit(b)?);
    let (Some(x), Some(y)) = (&a.merge_base, &b.merge_base) else {
        return Ok(Value::Null);
    };
    if multiple(&a, &b)
        || x.revision == 0
        || x.revision != y.revision
        || x.fields.len() != 5
        || x.fields != y.fields
    {
        return Ok(Value::Null);
    }
    let right = fields(&b)?;
    let mut result = json!({});
    for (name, left) in fields(&a)? {
        let Some(base) = x.fields.get(&name).filter(|s| s.len() == 64) else {
            return Ok(Value::Null);
        };
        if left == right[&name] || right[&name] == *base {
            result[&name] = "current".into()
        } else if left == *base {
            result[&name] = "incoming".into()
        }
    }
    Ok(result)
}
fn merge(a: &Value, current: &team::Item, incoming: &team::Item) -> Local<Intervention> {
    if !pair(current, incoming) {
        return Err("La fusion par champ exige deux versions actives du même rendez-vous.");
    }
    let (mut x, y) = (visit(current)?, visit(incoming)?);
    if multiple(&x, &y) {
        return Err("Une série doit être rapprochée dans son intégralité.");
    }
    let choices = a
        .get("fields")
        .ok_or("Champ requis : fields")?
        .as_object()
        .ok_or("Données absentes ou illisibles.")?;
    let take = |k: &str| match choices.get(k).and_then(Value::as_str) {
        Some("current") => Ok(false),
        Some("incoming") => Ok(true),
        _ => Err("Arbitrez chaque différence avant de confirmer la fusion."),
    };
    if take("schedule")? {
        x.start_local = y.start_local;
        x.end_local = y.end_local;
        x.time_zone_id = y.time_zone_id;
        x.start_offset_minutes = y.start_offset_minutes;
        x.end_offset_minutes = y.end_offset_minutes;
        x.all_day = y.all_day;
    }
    if take("place")? {
        x.site_id = y.site_id;
        x.location = y.location;
        x.address = y.address;
        x.remote = y.remote;
    }
    if take("participants")? {
        x.participant_keys = y.participant_keys;
    }
    if take("notes")? {
        x.notes = y.notes;
    }
    if take("details")? {
        x.title = y.title;
        x.kind = y.kind;
        x.state = y.state;
        x.tickets = y.tickets;
        x.contact = y.contact;
        x.equipment = y.equipment;
        x.required_skills = y.required_skills;
        x.travel_before_minutes = y.travel_before_minutes;
        x.travel_after_minutes = y.travel_after_minutes;
        x.reminder_minutes = y.reminder_minutes;
    }
    x.valid(false).then_some(x).ok_or(INVALID)
}

pub(super) struct Decision<'a> {
    pub arguments: &'a Value,
    pub choice: &'a str,
    pub author: &'a str,
    pub now: &'a str,
}
impl Decision<'_> {
    pub(super) fn item(
        &self,
        current: &team::Item,
        incoming: &team::Item,
        checks: &mut Vec<Edit>,
    ) -> Local<team::Item> {
        let selected = if self.choice == "incoming" {
            incoming
        } else {
            current
        };
        let previous = serde_json::to_value(current).map_err(|_| INVALID)?;
        let mut next = serde_json::to_value(selected).map_err(|_| INVALID)?;
        let rev = current.local_revision().checked_add(1).ok_or(INVALID)?;
        let merging = self.choice == "merge";
        if selected.kind == "calendar-intervention" || merging {
            let mut v = if merging {
                merge(self.arguments, current, incoming)?
            } else {
                visit(selected)?
            };
            if merging {
                next["title"] = json!(v.title);
                next["body"] = json!(v.notes);
                next["status"] = json!(if matches!(v.state.as_str(), "cancelled" | "done") {
                    "done"
                } else {
                    "open"
                });
            }
            if self.choice != "current" && !selected.deleted {
                checks.push(Edit::new(v.clone()))
            }
            let detail = match self.choice {
                "merge" => "Fusion manuelle des champs du rendez-vous.",
                "incoming" => "La proposition complète du lot a été retenue.",
                _ => "La version actuelle complète du lot a été conservée.",
            };
            v.history.push(Change {
                at_utc: self.now.into(),
                actor: self.author.into(),
                action: "shared-conflict-resolved".into(),
                detail: detail.into(),
            });
            v.history.drain(..v.history.len().saturating_sub(200));
            if !selected.deleted {
                v.revision = rev;
                v.merge_base = None;
                if !current.deleted && current.central_revision > 0 && v.recurrence.is_none() {
                    let old = visit(current)?;
                    if !multiple(&v, &old) {
                        v.merge_base = if previous["pending"] == true {
                            old.merge_base
                                .filter(|base| base.revision == current.central_revision)
                        } else {
                            Some(MergeBase {
                                revision: current.central_revision,
                                fields: fields(&old)?,
                            })
                        };
                    }
                }
            }
            if !v.valid(false) {
                return Err(INVALID);
            }
            next["payload"] = json!(v);
        }
        if !self.author.is_empty() {
            next["author"] = json!(self.author);
        }
        for key in ["createdAt", "centralRevision", "conflicts"] {
            next[key] = previous[key].clone();
        }
        next["updatedAt"] = json!(self.now);
        next["revision"] = json!(rev);
        next["pending"] = json!(true);
        let item: team::Item = serde_json::from_str(&next.to_string()).map_err(|_| INVALID)?;
        item.validate()?;
        Ok(item)
    }
}
