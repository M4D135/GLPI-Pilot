//! Browser-side transactions. No external I/O and no retry selected by
//! user interface payload alone. Slot membership is committed before the
//! first network response so a lost reader cannot widen the retry set.
use super::*;

pub(crate) struct Index<'a> {
    pub installation: &'a str,
    pub scope: &'a str,
    pub label: &'a str,
    pub all_statuses: bool,
    pub seeds: &'a [Doc],
    pub limitations: &'a [String],
    pub selection: Option<&'a [Target]>,
}
impl Journal<'_> {
    pub(crate) fn begin(
        &self,
        ctx: &Context,
        mode: &str,
        parent: &str,
        retry: Option<&[Target]>,
        missing_only: bool,
    ) -> Result<Lease> {
        ctx.valid(&self.db.state.site)?;
        if !matches!(mode, "incremental" | "all" | "retry")
            || mode == "retry" && (run_id(parent).is_err() || retry.is_none())
            || mode != "retry" && (missing_only || !parent.is_empty())
        {
            return Err(MODE);
        }
        if let Some(targets) = retry {
            let mut keys = BTreeSet::new();
            if mode != "retry"
                || targets.is_empty()
                || targets.len() > MAX
                || targets
                    .iter()
                    .any(|t| !t.valid(&ctx.installation) || !keys.insert(&t.ticket_key))
            {
                return Err(
                    "La liste de reprise doit contenir des références uniques du passage d’origine.",
                );
            }
        }
        self.recover()?;
        let owner = Lease {
            id: team::guid()?,
            role: self.role,
            site: ctx.installation.clone(),
        };
        if !OWNERS.lock().map_err(|_| IO)?.insert(owner.id.clone()) {
            return Err(IO);
        }
        self.edit(|table, runs| {
            if runs.iter().any(|r| r.status == "running") {
                return Err("Une collecte utilise déjà cette bibliothèque locale.");
            }
            let mut r = Run {
                id: owner.id.clone(),
                parent: parent.into(),
                started: time(),
                ended: None,
                mode: if missing_only { "retry-missing" } else { mode }.into(),
                context: ctx.clone(),
                scope: String::new(),
                scope_hash: String::new(),
                targeted: 0,
                observed: 0,
                indexed: false,
                status: "running".into(),
                verified: false,
                limitations: vec![],
            };
            if let Some(wanted) = retry {
                let source = runs
                    .iter()
                    .find(|r| {
                        r.id == parent && !r.scope_hash.is_empty() && r.context.continues(ctx)
                    })
                    .ok_or(PREVIOUS)?;
                r.scope.clone_from(&source.scope);
                r.scope_hash.clone_from(&source.scope_hash);
                let mut selected: BTreeSet<_> = wanted.iter().cloned().collect();
                self.for_each(source, |e| {
                    if e.retry()
                        && selected.contains(&e.target)
                        && (!missing_only
                            || self.ticket(&e.target)?.is_none_or(|d| d.read_at.is_none()))
                    {
                        selected.remove(&e.target);
                    }
                    Ok(())
                })?;
                if !selected.is_empty() {
                    return Err(SELECTION);
                }
                self.set_members(
                    table,
                    &mut r,
                    wanted.iter().cloned().map(Entry::pending).collect(),
                )?;
            }
            runs.insert(0, r);
            self.retain(table, runs, parent)
        })?;
        Ok(owner)
    }
    fn retain(&self, table: &mut Table<'_>, runs: &mut Vec<Run>, parent: &str) -> Result<()> {
        if runs.len() <= LIMIT {
            return Ok(());
        }
        let pinned = get::<glpi_pilot::collection::LibraryCollectionState>(
            &self.db.db,
            "collection/options",
        )?
        .map(|s| s.scope_run_id)
        .unwrap_or_default();
        let mut keep = 0usize;
        let mut remove = BTreeSet::new();
        for r in runs.iter() {
            if r.id == parent {
                continue;
            }
            keep += 1;
            if keep > LIMIT - usize::from(!parent.is_empty()) && r.id != pinned {
                for key in self.db.keys(&format!("capture-v1/{}/", r.id))? {
                    self.guard()?;
                    table.remove(key.as_str()).map_err(|_| IO)?;
                }
                remove.insert(r.id.clone());
            }
        }
        runs.retain(|r| !remove.contains(&r.id));
        Ok(())
    }
    pub(crate) fn index(&self, owner: &Lease, index: Index<'_>) -> Result<()> {
        if !index.all_statuses
            || index.seeds.len() > MAX
            || !(1..=128).contains(&index.scope.encode_utf16().count())
        {
            return Err(
                "L’index de collecte ne confirme pas tous les statuts dans un périmètre identifiable.",
            );
        }
        self.active(owner,|table,run|{
            if index.installation!=run.context.installation||index.seeds.iter().any(|d|d.installation!=run.context.installation){
                return Err("L’index ne correspond pas à l’installation de cet essai.")
            }
            if !run.parent.is_empty()&&run.scope_hash!=index.scope{
                return Err("Le périmètre GLPI de la reprise a changé. Démarrez une nouvelle collecte pour ce périmètre.")
            }
            if run.indexed{
                return Err("L’index de ce passage est déjà enregistré. Utilisez sa reprise pour conserver les lectures existantes.")
            }
            let mut by_key=BTreeMap::new();
            for s in index.seeds{
                self.guard()?;
                s.validate(index.installation)?;
                if s.read_at.is_some()||by_key.insert(&s.key,s).is_some(){return Err(BAD)}
            }
            let mut entries=vec![];
            if run.targeted>0{
                self.for_each(run,|item|{entries.push(item);Ok(())})?;
                if let Some(selected)=index.selection{
                    let original:BTreeSet<_>=entries.iter().map(|e|&e.target).collect();
                    if selected.len()!=entries.len()||selected.iter().collect::<BTreeSet<_>>()!=original{
                        return Err("La sélection figée de ce passage ne peut pas être élargie ni remplacée.")
                    }
                }
            }else{
                if index.selection.is_some(){return Err(SELECTION)}
                entries.extend(index.seeds.iter().map(|d|Entry::pending(Target::from_doc(d))));
            }
            for e in &mut entries{
                if let Some(s)=by_key.get(&e.target.ticket_key){
                    if e.target.ticket_id!=s.seed.ticket.id{return Err(BAD)}
                    e.seed.clone_from(&s.content_hash);
                    e.modified=s.capture_modification();
                }else{
                    e.set("unavailable","no-longer-visible");e.processed=true;
                }
            }
            run.observed=index.seeds.len();
            run.scope=trim(index.label,2000);
            run.scope_hash=index.scope.into();
            run.limitations=limits(index.limitations);
            run.indexed=true;
            self.set_members(table,run,entries)
        })
    }
    pub(crate) fn reading(&self, owner: &Lease, key: &str) -> Result<()> {
        self.record(owner, key, |_, _, e| {
            if e.processed {
                return Err(UNLISTED);
            }
            e.set("reading", "reading");
            Ok(())
        })
    }
    pub(crate) fn failure(&self, owner: &Lease, key: &str, reason: &str) -> Result<()> {
        if !matches!(
            reason,
            "read-timeout"
                | "browser-unavailable"
                | "invalid-content"
                | "access-denied"
                | "local-changed"
                | "local-storage"
        ) {
            return Err("Catégorie de diagnostic inconnue.");
        }
        self.record(owner, key, |_, _, e| {
            e.set("failed", reason);
            e.processed = true;
            e.failed = true;
            e.confirmed = false;
            Ok(())
        })
    }
    pub(crate) fn reuse(&self, owner: &Lease, seed: &Doc) -> Result<()> {
        self.record(owner, &seed.key, |_, _, e| {
            seed.validate(&self.db.state.site)?;
            let doc = self.ticket(&e.target)?.ok_or(CHANGED)?;
            if e.processed
                || seed.content_hash != e.seed
                || !doc.capture_matches(seed)
                || !doc.confirmed()
                || !doc.complete()
                || doc.conflict_count() > 0
                || !doc.capture_dated()
            {
                return Err(CHANGED);
            }
            e.processed = true;
            e.confirmed = true;
            e.reused = true;
            e.set("reused", "cache-reused");
            Ok(())
        })
    }
    pub(crate) fn verified(&self, owner: &Lease, final_read: bool, scope: bool) -> Result<()> {
        self.active(owner, |table, r| {
            r.verified = scope;
            self.rewrite(table, r, |e| {
                if !e.final_seen
                    && (e.read
                        || final_read && e.reused
                        || !final_read && e.category == "awaiting-final-check")
                {
                    e.set(
                        if e.partial { "partial" } else { "unconfirmed" },
                        if final_read {
                            "no-longer-visible"
                        } else {
                            "final-check-failed"
                        },
                    );
                    e.confirmed = false;
                }
            })
        })
    }
    fn rewrite(
        &self,
        table: &mut Table<'_>,
        r: &Run,
        mut apply: impl FnMut(&mut Entry),
    ) -> Result<()> {
        for i in 0..r.pages() {
            let mut page = self.page(r, i)?;
            for e in &mut page {
                apply(e)
            }
            put(table, &r.page_key(i), &page)?;
        }
        Ok(())
    }
    pub(super) fn close(
        &self,
        table: &mut Table<'_>,
        r: &mut Run,
        status: &str,
        notes: Option<&[String]>,
    ) -> Result<()> {
        self.rewrite(table, r, |e| {
            if matches!(e.state.as_str(), "pending" | "reading") {
                e.set("interrupted", "interrupted");
                e.confirmed = false;
            }
            if status != "completed" && e.category == "awaiting-final-check" {
                e.category = "interrupted".into()
            }
        })?;
        r.ended = Some(time());
        r.status = status.into();
        if let Some(notes) = notes {
            r.limitations = limits(notes)
        }
        Ok(())
    }
    pub(crate) fn finish(&self, owner: &Lease, status: &str, notes: &[String]) -> Result<()> {
        if !matches!(
            status,
            "completed" | "cancelled" | "interrupted" | "failed" | "paused" | "stopped"
        ) {
            return Err("État final de collecte inconnu.");
        }
        self.active(owner, |table, run| {
            self.close(table, run, status, Some(notes))
        })
    }
}
impl Journal<'_> {
    pub(crate) fn reusable(&self, seed: &Doc) -> Result<bool> {
        self.guard()?;
        seed.validate(&self.db.state.site)?;
        Ok(self.ticket(&Target::from_doc(seed))?.is_some_and(|d| {
            d.capture_matches(seed)
                && d.confirmed()
                && d.complete()
                && d.conflict_count() == 0
                && d.capture_dated()
        }))
    }
}
