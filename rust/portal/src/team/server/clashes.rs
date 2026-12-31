//! Same PostgreSQL transaction, advisory lock and tables as the ordinary team
//! feed. A group is received and published in its entirety, never in singles.
use super::*;
use crate::team::clashes::Ledger;
use std::collections::BTreeSet;

fn request(batch: &Batch) -> Result<String> {
    let mut ids = BTreeSet::new();
    let mut members = BTreeMap::new();
    for change in &batch.mutations {
        change.item.validate()?;
        if !identifier(&change.mutation_id)
            || !ids.insert(&change.mutation_id)
            || !change.item.calendar()
        {
            return Err(INVALID);
        }
        let line = format!(
            "{}:{}:{}",
            change.mutation_id,
            change.base_revision,
            content(&change.item)?
        );
        if members.insert(&change.item.id, line).is_some() {
            return Err(INVALID);
        }
    }
    if !identifier(&batch.mutation_id)
        || !(1..=200).contains(&members.len())
        || batch.resolves_groups.len() > 200
        || batch.resolves_groups.iter().any(|key| !identifier(key))
        || batch.resolves_groups.windows(2).any(|p| p[0] >= p[1])
    {
        return Err(INVALID);
    }
    Ok(hash(format!(
        "{}\nresolve:{}",
        members.into_values().collect::<Vec<_>>().join("\n"),
        batch.resolves_groups.join(",")
    )))
}
fn verify(batch: &Batch, data: &str) -> Result<()> {
    let v: serde_json::Value = serde_json::from_str(data).map_err(|_| INVALID)?;
    let rows = v["receipts"].as_array().ok_or(INVALID)?;
    let expected = match v["outcome"].as_str() {
        Some("conflict") => json!([]),
        Some("unchanged") if batch.resolves_groups.is_empty() => json!([]),
        Some("accepted") => json!(batch.resolves_groups),
        _ => return Err(INVALID),
    };
    if rows.len() != batch.mutations.len() || v["resolvedGroups"] != expected {
        return Err(INVALID);
    }
    for (row, proposal) in rows.iter().zip(&batch.mutations) {
        let item: Item = serde_json::from_str(&row["current"].to_string()).map_err(|_| INVALID)?;
        item.validate()?;
        if item.central_revision == 0
            || item.id != proposal.item.id
            || item.kind != proposal.item.kind
            || row["outcome"] != v["outcome"]
        {
            return Err(INVALID);
        }
    }
    Ok(())
}
pub(super) fn push_group(tx: &mut Transaction<'_>, batch: &Batch) -> Result<()> {
    let key = &batch.mutation_id;
    let fingerprint = request(batch)?;
    if let Some(record)=tx.query_opt("SELECT request_hash,response_json FROM public.gp_shared_batch_receipts WHERE mutation_id=$1",&[key]).map_err(|_|DB)?{
        if record.try_get::<_,&str>(0).map_err(|_|DB)?!=fingerprint{return Err(INVALID)}
        return verify(batch,record.try_get(1).map_err(|_|DB)?)
    }
    let mut before = BTreeMap::new();
    let mut conflict = false;
    let mut unchanged = batch.resolves_groups.is_empty();
    for c in &batch.mutations {
        let record = tx
            .query_opt(
                "SELECT document_json FROM public.gp_shared_items WHERE id=$1 FOR UPDATE",
                &[&c.item.id],
            )
            .map_err(|_| DB)?;
        if let Some(r) = record {
            let current: Item =
                serde_json::from_str(r.try_get(0).map_err(|_| DB)?).map_err(|_| INVALID)?;
            current.validate()?;
            if current.id != c.item.id || current.kind != c.item.kind {
                return Err(INVALID);
            }
            if content(&current)? != content(&c.item)? {
                unchanged = false;
                conflict |= current.central_revision != c.base_revision;
            }
            before.insert(current.id.clone(), current);
        } else {
            unchanged = false;
            conflict |= c.base_revision != 0;
        }
    }
    let outcome = if conflict {
        "conflict"
    } else if unchanged {
        "unchanged"
    } else {
        "accepted"
    };
    let reason = if conflict {
        "calendar-batch-conflict"
    } else {
        ""
    };
    let size = batch.mutations.len() as i32;
    let mut receipts = Vec::new();
    let resolved = if conflict {
        json!([])
    } else {
        json!(batch.resolves_groups)
    };
    let resolved_json = resolved.to_string();
    for change in &batch.mutations {
        let item = &change.item;
        if unchanged {
            let current = before.remove(&item.id).ok_or(INVALID)?;
            receipts.push(json!({"outcome":outcome,"current":current}));
            continue;
        }
        let mut next = if conflict {
            before.remove(&item.id).unwrap_or_else(|| {
                let mut removed = item.clone();
                removed.deleted = true;
                removed
            })
        } else {
            item.clone()
        };
        let revision: i64 = tx
            .query_one(
                "SELECT nextval(pg_get_serial_sequence('public.gp_shared_changes','sequence'))",
                &[],
            )
            .map_err(|_| DB)?
            .try_get(0)
            .map_err(|_| DB)?;
        next.central_revision = revision.try_into().map_err(|_| INVALID)?;
        next.revision = 0;
        next.pending = false;
        next.conflicts = 0;
        let raw = serde_json::to_string(&next).map_err(|_| INVALID)?;
        let digest = content(&next)?;
        tx.execute("INSERT INTO public.gp_shared_items(id,revision,kind,ticket_key,deleted,content_hash,document_json) VALUES($1,$2,$3,$4,$5,$6,$7) ON CONFLICT(id) DO UPDATE SET revision=excluded.revision,kind=excluded.kind,ticket_key=excluded.ticket_key,deleted=excluded.deleted,content_hash=excluded.content_hash,document_json=excluded.document_json",&[&next.id,&revision,&next.kind,&next.ticket_key,&next.deleted,&digest,&raw]).map_err(|_|DB)?;
        let incoming = conflict
            .then(|| serde_json::to_string(item))
            .transpose()
            .map_err(|_| INVALID)?;
        tx.execute("INSERT INTO public.gp_shared_changes(sequence,item_id,document_json,incoming_json,reason,batch_id,batch_size,resolved_groups) VALUES($1,$2,$3,$4,$5,$6,$7,$8)",&[&revision,&item.id,&raw,&incoming,&reason,key,&size,&resolved_json]).map_err(|_|DB)?;
        if let Some(other) = incoming {
            let cid = hash(format!("{}:{digest}:{}", item.id, content(item)?));
            tx.execute("INSERT INTO public.gp_shared_conflicts(id,item_id,recorded_at,current_json,incoming_json) VALUES($1,$2,now(),$3,$4) ON CONFLICT(id) DO NOTHING",&[&cid,&item.id,&raw,&other]).map_err(|_|DB)?;
        }
        receipts.push(json!({"outcome":outcome,"current":next}));
    }
    let data = json!({"outcome":outcome,"receipts":receipts,"resolvedGroups":resolved}).to_string();
    verify(batch, &data)?;
    tx.execute("INSERT INTO public.gp_shared_batch_receipts(mutation_id,request_hash,response_json) VALUES($1,$2,$3)",&[key,&fingerprint,&data]).map_err(|_|DB)?;
    Ok(())
}

pub(super) fn read(tx: &mut Transaction<'_>, ledger: &Ledger) -> Result<Ledger> {
    let start = i64::try_from(ledger.cursor).map_err(|_| INVALID)?;
    let size:i64=tx.query_one("SELECT coalesce(sum(octet_length(document_json)+coalesce(octet_length(incoming_json),0)+octet_length(resolved_groups)),0)::bigint FROM public.gp_shared_changes WHERE sequence>$1 AND batch_id<>'' AND (incoming_json IS NOT NULL OR resolved_groups<>'[]')",&[&start]).map_err(|_|DB)?.try_get(0).map_err(|_|DB)?;
    if size > 14 * 1024 * 1024 {
        return Err(INVALID);
    }
    let rows=tx.query("SELECT sequence,batch_id,batch_size,item_id,document_json,incoming_json,resolved_groups FROM public.gp_shared_changes WHERE sequence>$1 AND batch_id<>'' AND (incoming_json IS NOT NULL OR resolved_groups<>'[]') ORDER BY sequence",&[&start]).map_err(|_|DB)?;
    let mut feed = ledger.clone();
    let mut iter = rows.as_slice();
    while let Some(first) = iter.first() {
        let id: &str = first.try_get(1).map_err(|_| DB)?;
        let size: i32 = first.try_get(2).map_err(|_| DB)?;
        if !identifier(id) || !(1..=200).contains(&size) || iter.len() < size as usize {
            return Err(INVALID);
        }
        let (batch, tail) = iter.split_at(size as usize);
        iter = tail;
        let raw: &str = first.try_get(6).map_err(|_| DB)?;
        let settles: Vec<String> = serde_json::from_str(raw).map_err(|_| INVALID)?;
        if settles.len() > 200 || settles.iter().any(|k| !identifier(k)) {
            return Err(INVALID);
        }
        let mut pairs = Vec::new();
        let mut ids = BTreeSet::new();
        for row in batch {
            let seq: i64 = row.try_get(0).map_err(|_| DB)?;
            let current: Item =
                serde_json::from_str(row.try_get(4).map_err(|_| DB)?).map_err(|_| INVALID)?;
            let other: Option<&str> = row.try_get(5).map_err(|_| DB)?;
            current.validate()?;
            if seq <= 0
                || seq as u64 <= feed.cursor
                || current.central_revision != seq as u64
                || !current.calendar()
                || row.try_get::<_, &str>(1).map_err(|_| DB)? != id
                || row.try_get::<_, i32>(2).map_err(|_| DB)? != size
                || row.try_get::<_, &str>(3).map_err(|_| DB)? != current.id
                || row.try_get::<_, &str>(6).map_err(|_| DB)? != raw
                || !ids.insert(current.id.clone())
            {
                return Err(INVALID);
            }
            if let Some(incoming) = other {
                pairs.push((
                    current,
                    serde_json::from_str(incoming).map_err(|_| INVALID)?,
                ))
            }
            feed.cursor = seq as u64;
        }
        if !pairs.is_empty() {
            if !settles.is_empty() || pairs.len() != batch.len() {
                return Err(INVALID);
            }
            feed.record(id.to_owned(), pairs, stamp())?;
        }
        feed.settle(&settles);
    }
    Ok(feed)
}
