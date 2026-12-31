//! Same PostgreSQL team protocol as GLPI-Pilot. Grouped edits and conflict
//! resolutions are committed together with their receipts in one transaction.
use super::*;
mod clashes;
use crate::{document::hash, workspace::require};
use postgres::{Client, Transaction};
use serde_json::json;
const DB: &str =
    "Registre PostgreSQL indisponible ou incompatible. Les propositions restent sur ce poste.";
const SCHEMA: &str = include_str!("team.sql");
pub(super) fn content(item: &Item) -> Result<String> {
    #[derive(Serialize)]
    #[serde(rename_all = "camelCase")]
    struct Content<'a> {
        format: u8,
        id: &'a str,
        kind: &'a str,
        title: &'a str,
        body: &'a str,
        ticket_key: &'a str,
        assignee: &'a str,
        status: &'a str,
        author: &'a str,
        deleted: bool,
        payload: &'a Option<Box<RawValue>>,
    }
    digest(
        &Content {
            format: item.format,
            id: &item.id,
            kind: &item.kind,
            title: &item.title,
            body: &item.body,
            ticket_key: &item.ticket_key,
            assignee: &item.assignee,
            status: &item.status,
            author: &item.author,
            deleted: item.deleted,
            payload: &item.payload,
        },
        false,
    )
}
fn push(tx: &mut Transaction<'_>, c: &Change) -> Result<bool> {
    let item = &c.item;
    item.validate()?;
    let batch = item.kind == "calendar-intervention";
    if !identifier(&c.mutation_id) || (!item.writable() && !batch && !c.tour_publication()) {
        return Err(INVALID);
    }
    let id = &c.mutation_id;
    let fingerprint = content(item)?;
    let request = if batch {
        hash(format!("{id}:{}:{fingerprint}\nresolve:", c.base_revision))
    } else {
        format!("{fingerprint}:{}", c.base_revision)
    };
    let sql = if batch {
        "SELECT request_hash,response_json FROM public.gp_shared_batch_receipts WHERE mutation_id=$1"
    } else {
        "SELECT request_hash,response_json FROM public.gp_shared_receipts WHERE mutation_id=$1"
    };
    if let Some(record) = tx.query_opt(sql, &[id]).map_err(|_| DB)? {
        if record.try_get::<_, &str>(0).map_err(|_| DB)? != request {
            return Err(INVALID);
        }
        let receipt: serde_json::Value =
            serde_json::from_str(record.try_get(1).map_err(|_| DB)?).map_err(|_| INVALID)?;
        let ack = if batch {
            &receipt["receipts"][0]
        } else {
            &receipt
        };
        if ack["current"]["id"] != item.id || ack["outcome"] != receipt["outcome"] {
            return Err(INVALID);
        }
        return match ack["outcome"].as_str() {
            Some("conflict") => Ok(true),
            Some("unchanged" | "accepted") => Ok(false),
            _ => Err(INVALID),
        };
    }
    let old = tx
        .query_opt(
            "SELECT document_json FROM public.gp_shared_items WHERE id=$1 FOR UPDATE",
            &[&item.id],
        )
        .map_err(|_| DB)?
        .map(|row| {
            let old: Item =
                serde_json::from_str(row.try_get(0).map_err(|_| DB)?).map_err(|_| INVALID)?;
            old.validate()?;
            if old.id != item.id || old.kind != item.kind {
                return Err(INVALID);
            }
            Ok(old)
        })
        .transpose()?;
    let same = old.as_ref().is_some_and(|x| x.same(item));
    let conflict = !same && old.as_ref().map_or(0, |x| x.central_revision) != c.base_revision;
    if conflict && old.is_none() {
        return Err(INVALID);
    }
    let outcome = if same {
        "unchanged"
    } else if conflict {
        "conflict"
    } else {
        "accepted"
    };
    let mut next = if same || conflict {
        old.ok_or(INVALID)?
    } else {
        item.clone()
    };
    if !same {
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
        let (batch_id, size) = if batch {
            (id.as_str(), 1i32)
        } else {
            ("", 0i32)
        };
        let reason = match (conflict, batch) {
            (true, true) => "calendar-batch-conflict",
            (true, false) => "concurrent-edit",
            _ => "",
        };
        let incoming = if conflict {
            Some(serde_json::to_string(item).map_err(|_| INVALID)?)
        } else {
            None
        };
        tx.execute("INSERT INTO public.gp_shared_changes(sequence,item_id,document_json,incoming_json,reason,batch_id,batch_size,resolved_groups) VALUES($1,$2,$3,$4,$5,$6,$7,'[]')",&[&revision,&item.id,&raw,&incoming,&reason,&batch_id,&size]).map_err(|_|DB)?;
        if let Some(other) = incoming {
            let cid = hash(format!("{}:{digest}:{fingerprint}", item.id));
            tx.execute("INSERT INTO public.gp_shared_conflicts(id,item_id,recorded_at,current_json,incoming_json) VALUES($1,$2,now(),$3,$4) ON CONFLICT(id) DO NOTHING",&[&cid,&item.id,&raw,&other]).map_err(|_|DB)?;
        }
    }
    let receipt = Receipt {
        outcome,
        current: &next,
    };
    if batch {
        let data = json!({"outcome":outcome,"receipts":[receipt],"resolvedGroups":[]}).to_string();
        tx.execute("INSERT INTO public.gp_shared_batch_receipts(mutation_id,request_hash,response_json) VALUES($1,$2,$3)",&[id,&request,&data]).map_err(|_|DB)?;
    } else {
        let data = serde_json::to_string(&receipt).map_err(|_| INVALID)?;
        tx.execute("INSERT INTO public.gp_shared_receipts(mutation_id,item_id,request_hash,response_json) VALUES($1,$2,$3,$4)",&[id,&item.id,&request,&data]).map_err(|_|DB)?;
    }
    Ok(conflict)
}
impl Cache {
    pub fn server(
        &mut self,
        client: &mut Client,
        create: bool,
        send: bool,
        role: impl Fn() -> Role,
    ) -> Result<String> {
        require(role(), create)?;
        if self.identity.is_empty() && (!self.pending.is_empty() || send)
            || create && !self.identity.is_empty()
        {
            return Err(INVALID);
        }
        let mut tx = client.transaction().map_err(|_| DB)?;
        tx.batch_execute("SET LOCAL search_path=pg_catalog,public; SET LOCAL lock_timeout='8s'; SET LOCAL statement_timeout='30s'").map_err(|_|DB)?;
        tx.query_one("SELECT pg_advisory_xact_lock($1)", &[&0x47504C50544Di64])
            .map_err(|_| DB)?;
        if create {
            require(role(), true)?;
            let taken: bool = tx
                .query_one(
                    "SELECT to_regclass('public.gp_shared_metadata') IS NOT NULL",
                    &[],
                )
                .map_err(|_| DB)?
                .try_get(0)
                .map_err(|_| DB)?;
            if taken {
                return Err("Le registre existe déjà. Utilisez Associer.");
            }
            tx.batch_execute("SET LOCAL search_path=public,pg_catalog")
                .map_err(|_| DB)?;
            tx.batch_execute(SCHEMA).map_err(|_| DB)?;
            tx.execute("INSERT INTO public.gp_shared_metadata(name,value) VALUES('schema','1'),('identity',$1)",&[&guid()?]).map_err(|_|DB)?;
        }
        let identity:String=tx.query_one("SELECT value FROM public.gp_shared_metadata WHERE name='identity' AND (SELECT value FROM public.gp_shared_metadata WHERE name='schema')='1'",&[]).map_err(|_|DB)?.try_get(0).map_err(|_|DB)?;
        if !identifier(&identity) || !self.identity.is_empty() && identity != self.identity {
            return Err(INVALID);
        }
        let mut receipts = Vec::new();
        let (batches, grouped) = if send {
            self.resolutions()?
        } else {
            Default::default()
        };
        if send {
            for batch in &batches {
                require(role(), false)?;
                clashes::push_group(&mut tx, batch)?;
            }
            for change in self.pending.values() {
                if grouped.contains(&change.item.id) {
                    continue;
                }
                require(role(), false)?;
                receipts.push((change.item.id.clone(), push(&mut tx, change)?))
            }
        }
        let size:i64=tx.query_one("SELECT coalesce(sum(octet_length(document_json)),0)::bigint FROM public.gp_shared_items",&[]).map_err(|_|DB)?.try_get(0).map_err(|_|DB)?;
        if size > 14 * 1024 * 1024 {
            return Err("Le registre d’équipe dépasse la capacité du cache local.");
        }
        let mut items = BTreeMap::new();
        let mut count = 0;
        for row in tx
            .query(
                "SELECT id,revision,document_json,content_hash FROM public.gp_shared_items",
                &[],
            )
            .map_err(|_| DB)?
        {
            let item: Item =
                serde_json::from_str(row.try_get(2).map_err(|_| DB)?).map_err(|_| INVALID)?;
            item.validate()?;
            let rev: i64 = row.try_get(1).map_err(|_| DB)?;
            if item.central_revision != u64::try_from(rev).map_err(|_| INVALID)?
                || item.id != row.try_get::<_, &str>(0).map_err(|_| DB)?
                || content(&item)? != row.try_get::<_, &str>(3).map_err(|_| DB)?
            {
                return Err(INVALID);
            }
            count = count.max(item.central_revision);
            items.insert(item.id.clone(), item);
        }
        if count < self.count
            || self.items.iter().any(|(id, old)| {
                items
                    .get(id)
                    .is_none_or(|x| x.central_revision < old.central_revision)
            })
        {
            return Err(INVALID);
        }
        let feed = clashes::read(&mut tx, &self.clashes)?;
        if feed.cursor > count {
            return Err(INVALID);
        }
        self.number_appointments(&mut items, send)?;
        require(role(), create)?;
        tx.commit().map_err(|_| DB)?;
        self.acknowledge(feed, &batches);
        for (id, conflict) in receipts {
            let entry = self.pending.remove(&id).ok_or(INVALID)?;
            if conflict {
                self.conflicts.insert(id, entry.item);
            }
        }
        self.identity = identity;
        self.count = count;
        self.items = items;
        Ok(format!(
            "Équipe PostgreSQL • R{} • {} conflits",
            count,
            self.conflicts.len()
        ))
    }
}
