//! Freeze only the locally verified selection. The GUI cannot substitute a
//! broader index or switch a retry to a fresh pass by editing its parameters.
use super::super::update::Index;
use super::*;
const MISMATCH: &str =
    "Cette reprise ne correspond pas à la source, au lecteur ou aux réglages de date actuels.";
const OTHER: &str = "Le périmètre GLPI a changé. La reprise conserve les contenus mais ne mélange pas les profils ou entités.";
const NO_PLAN: &str =
    "Le périmètre initial de cet essai n’est pas disponible. Prévisualisez un nouveau passage.";
// The private browser proves the live session. The loaded table may have
// been read earlier, before an entity change. Compare its own provenance.
pub(crate) struct InventoryView {
    pub scope: Option<String>,
    pub entities: Vec<String>,
}
impl InventoryView {
    fn project(view: Option<&Self>, frozen: Option<&str>, inventory: &mut Value) {
        if inventory.is_null() {
            return;
        }
        let current = view.and_then(|v| v.scope.as_deref());
        inventory["currentEntities"] = json!(view.map_or(&[][..], |v| v.entities.as_slice()));
        inventory["contextMatches"] = json!(frozen.zip(current).map(|(old, now)| old == now));
    }
}

#[derive(Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(crate) struct Plan {
    pub ids: Option<BTreeSet<String>>,
    pub scope: Value,
    pub inventory: Value,
    // Older plans contain only the historical UI flag. It proves nothing
    // about the list displayed after reopening.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub list_scope: Option<String>,
}
impl Plan {
    pub(super) fn validate(&self, ctx: &Context) -> Result<()> {
        if self.list_scope.as_deref().is_some_and(|s| {
            self.scope.is_null() || s.len() != 64 || !s.bytes().all(|b| b.is_ascii_hexdigit())
        }) {
            return Err(SELECTION);
        }
        if let Some(ids) = &self.ids
            && (ids.is_empty()
                || ids.len() > MAX
                || ids.iter().any(|id| {
                    id.is_empty()
                        || id.len() > 20
                        || !id.bytes().all(|b| b.is_ascii_digit())
                        || id.starts_with('0')
                }))
        {
            return Err(SELECTION);
        }
        if self.scope.is_null() && self.inventory.is_null() {
            return Ok(());
        }
        let ids = self.ids.as_ref().ok_or(SELECTION)?;
        if self.inventory["selected"] != ids.len()
            || self.scope["enabled"] != true
            || self.inventory["installation"] != ctx.installation
            || self.inventory["sourceUrl"].as_str().is_none_or(|u| {
                u.contains(['?', '#', '@', '\\'])
                    || !u
                        .strip_prefix(&ctx.installation)
                        .is_some_and(|p| p.is_empty() || p.starts_with('/'))
            })
        {
            return Err(SELECTION);
        }
        Ok(())
    }
}
pub(crate) struct SavedPlan {
    pub run_id: String,
    pub scope: Value,
    pub inventory: Value,
    pub coverage: Value,
    list_scope: Option<String>,
    pub checked: usize,
    pub reliable: usize,
}
impl SavedPlan {
    pub(crate) fn for_list(&self, list: &InventoryView) -> Value {
        let mut inventory = self.inventory.clone();
        InventoryView::project(Some(list), self.list_scope.as_deref(), &mut inventory);
        inventory
    }
}
impl Journal<'_> {
    // Latest run of this context that froze a plan, with coverage over its
    // ids recomputed from the current shelf. Read-only; no live scope read.
    pub(crate) fn saved_plan(&self, ctx: &Context) -> Result<Option<SavedPlan>> {
        let Some(run) = self.matching(ctx, "")? else {
            return Ok(None);
        };
        self.plan_for_run(&run)
    }
    pub(super) fn plan_for_run(&self, run: &Run) -> Result<Option<SavedPlan>> {
        let Some(mut plan) = get::<Plan>(&self.db.db, &format!("capture-v1/{}/plan", run.id))?
        else {
            return Ok(None);
        };
        plan.validate(&run.context)?;
        if plan.scope.is_null() {
            return Ok(None);
        }
        let mut remaining = plan.ids.ok_or(SELECTION)?;
        let total = remaining.len();
        let now = chrono::DateTime::<Utc>::from(std::time::SystemTime::now()).fixed_offset();
        let (mut complete, mut missing, mut partial, mut changed, mut unconfirmed, mut reliable) =
            (0usize, 0usize, 0usize, 0usize, 0usize, 0usize);
        let mut observe = |doc: Option<Doc>,
                           stamp: Option<&crate::document::Modification>,
                           absent: bool|
         -> Result<()> {
            reliable += usize::from(stamp.is_some());
            match crate::document::Modification::classify(
                stamp,
                doc.as_ref(),
                &run.context.reader_signature,
                now,
            )? {
                "complete" if !absent => complete += 1,
                "missing" => missing += 1,
                "partial" => partial += 1,
                "changed" => changed += 1,
                _ => unconfirmed += 1,
            }
            Ok(())
        };
        // Iterate the journal once. Do not copy ticket bodies into the plan.
        self.for_each(run, |entry| {
            if remaining.remove(&entry.target.ticket_id) {
                self.guard()?;
                observe(
                    self.ticket(&entry.target)?,
                    entry.modified.as_ref(),
                    entry.category == "no-longer-visible",
                )?;
            }
            Ok(())
        })?;
        for id in remaining {
            self.guard()?;
            observe(self.db.inventory_copy(&id)?, None, true)?;
        }
        self.guard()?;
        let percent = if total == 0 {
            Value::Null
        } else {
            let score = (1000.0 * complete as f64 / total as f64).round_ties_even() as usize;
            if score.is_multiple_of(10) {
                json!(score / 10)
            } else {
                json!(score as f64 / 10.0)
            }
        };
        InventoryView::project(None, None, &mut plan.inventory);
        Ok(Some(SavedPlan {
            list_scope: plan.list_scope,
            run_id: run.id.clone(),
            checked: total,
            reliable,
            scope: plan.scope,
            inventory: plan.inventory,
            coverage: json!({"selected":total,"complete":complete,"missing":missing,"partial":partial,
                "changed":changed,"unconfirmed":unconfirmed,"toRead":total-complete,"percent":percent}),
        }))
    }
    pub(crate) fn freeze(&self, owner: &Lease, plan: &Plan) -> Result<()> {
        self.active(owner, |table, r| {
            let k = format!("capture-v1/{}/plan", r.id);
            if r.indexed || get::<Plan>(&self.db.db, &k)?.is_some() {
                return Err(SELECTION);
            }
            plan.validate(&r.context)?;
            if !r.parent.is_empty() {
                let mut selected = BTreeSet::new();
                self.for_each(r, |e| {
                    selected.insert(e.target.ticket_id);
                    Ok(())
                })?;
                if plan.ids.as_ref() != Some(&selected) {
                    return Err(SELECTION);
                }
            }
            put(table, &k, plan)
        })
    }
    fn plan(&self, run: &Run) -> Result<Plan> {
        let p = get::<Plan>(&self.db.db, &format!("capture-v1/{}/plan", run.id))?.ok_or(NO_PLAN)?;
        p.validate(&run.context)?;
        Ok(p)
    }
    pub(super) fn preview(
        &self,
        run: &Run,
        scope: Option<&str>,
        list: Option<&InventoryView>,
    ) -> Result<Value> {
        let current = scope.filter(|s| !s.is_empty()).ok_or(NO_SESSION)?;
        let p = self.plan(run)?;
        let mut inventory = p.inventory;
        let known = !run.scope_hash.is_empty();
        let same = run.scope_hash == current;
        InventoryView::project(list, p.list_scope.as_deref(), &mut inventory);
        let last_success = get::<String>(
            &self.db.db,
            &format!("capture-v1/success/{}", run.context.fingerprint),
        )?;
        Ok(
            json!({"installation":run.context.installation,"known":known,"matches":same,
            "lastSuccess":last_success,"scope":p.scope,"windowSize":WINDOW,"inventory":inventory}),
        )
    }
    pub(crate) fn resume(&self, id: &str, ctx: &Context, scope: &str) -> Result<(Lease, Plan)> {
        run_id(id)?;
        ctx.valid(&self.db.state.site)?;
        self.recover()?;
        let mut owners = OWNERS.lock().map_err(|_| IO)?;
        if owners.contains(id) {
            return Err("Une collecte utilise déjà cette bibliothèque.");
        }
        owners.insert(id.into());
        drop(owners);
        let owner = Lease {
            id: id.into(),
            role: self.role,
            site: ctx.installation.clone(),
        };
        let plan=self.edit(|_,runs|{
            if runs.iter().any(|r|r.status=="running"){return Err("Une collecte utilise déjà cette bibliothèque.")}
            let r=runs.iter_mut().find(|r|r.id==id&&r.context.continues(ctx)).ok_or(MISMATCH)?;
            if scope.is_empty()||!r.scope_hash.is_empty()&&r.scope_hash!=scope{return Err(OTHER)}
            let plan=self.plan(r)?;
            if r.status=="completed"&&!plan.scope.is_null(){
                return Err("Ce passage ciblé est déjà terminé. Utilisez « Reprendre les erreurs » pour les fiches à vérifier, ou prévisualisez un nouveau passage. Les lots terminés ne sont pas revalidés en rouvrant leur ancien journal.")
            }
            if r.mode=="retry-missing"{return Err("Reprenez les contenus manquants avec le lecteur d’origine.")}
            r.ended=None;r.verified=false;r.status="running".into();
            Ok(plan)
        })?;
        Ok((owner, plan))
    }
    pub(crate) fn reconcile(&self, owner: &Lease, index: Index<'_>) -> Result<Vec<String>> {
        if !index.all_statuses
            || !(1..=128).contains(&index.scope.encode_utf16().count())
            || index.seeds.len() > MAX
        {
            return Err("L’index de reprise ne confirme pas le périmètre de collecte.");
        }
        self.active(owner,|table,run|{
            if index.installation!=run.context.installation||!run.scope_hash.is_empty()&&run.scope_hash!=index.scope{
                return Err(OTHER)
            }
            let plan=self.plan(run)?;
            let mut existing=BTreeMap::new();
            self.for_each(run,|e|{existing.insert(e.target.ticket_key.clone(),e);Ok(())})?;
            let mut entries=Vec::new();
            let mut keys=Vec::new();
            let mut seen=BTreeSet::new();
            for seed in index.seeds{
                self.guard()?;
                if seed.installation!=index.installation{return Err(OTHER)}
                seed.validate(index.installation)?;
                if seed.read_at.is_some()||!seen.insert(&seed.key){return Err(BAD)}
                if plan.ids.as_ref().is_some_and(|ids|!ids.contains(&seed.seed.ticket.id)){return Err(SELECTION)}
                let mut e=match existing.remove(&seed.key){
                    None if !run.parent.is_empty()=>return Err(SELECTION),
                    None=>Entry::pending(Target::from_doc(seed)),
                    Some(e) if e.target.ticket_id!=seed.seed.ticket.id=>return Err(SELECTION),
                    Some(e) if e.seed!=seed.content_hash=>{
                        let mut fresh=Entry::pending(e.target);fresh.disputed=e.disputed;
                        fresh.category="changed-during-capture".into();fresh
                    }
                    Some(e)=>e,
                };
                e.final_seen=false;
                e.seed.clone_from(&seed.content_hash);
                e.modified=seed.capture_modification();
                entries.push(e);keys.push(seed.key.clone());
            }
            if entries.len().saturating_add(existing.len())>MAX{return Err("Le journal de reprise atteint sa limite. Les contenus sont conservés ; utilisez un nouveau cycle différentiel.")}
            for mut e in existing.into_values(){
                e.set("unavailable","no-longer-visible");e.final_seen=false;e.confirmed=false;entries.push(e);
            }
            run.observed=index.seeds.len();run.scope=trim(index.label,2000);
            run.scope_hash=index.scope.into();run.indexed=true;
            self.set_members(table,run,entries)?;
            Ok(keys)
        })
    }
    pub(crate) fn required(&self, owner: &Lease) -> Result<BTreeSet<String>> {
        let r = self.find(owner.id())?;
        if owner.role != self.role || owner.site != r.context.installation || r.status != "running"
        {
            return Err(EXPIRED);
        }
        let mut keys = BTreeSet::new();
        if r.mode == "all" {
            self.for_each(&r, |e| {
                if !e.read {
                    keys.insert(e.target.ticket_key);
                }
                Ok(())
            })?;
        }
        Ok(keys)
    }
    pub(crate) fn reuse_on_resume(&self, owner: &Lease, seed: &Doc) -> Result<()> {
        if !self.reusable(seed)? {
            return Err(CHANGED);
        }
        self.record(owner, &seed.key, |_, run, e| {
            if e.seed != seed.content_hash || run.mode == "all" && !e.read {
                return Err(CHANGED);
            }
            e.processed = true;
            e.reused = !e.read;
            e.failed = false;
            e.partial = false;
            // Reconciliation clears the previous observation. A subsequent
            // confirmation still belongs to this pass when its body is reused.
            e.confirmed = true;
            e.set("reused", "cache-reused");
            Ok(())
        })
    }
    pub(crate) fn reread(&self, owner: &Lease, seed: &Doc) -> Result<()> {
        seed.validate(&self.db.state.site)?;
        self.record(owner, &seed.key, |_, _, e| {
            if e.seed != seed.content_hash || seed.read_at.is_some() {
                return Err(CHANGED);
            }
            // Keep the body on the shelf. Only the exact earlier receipt may
            // have confirmed it. The next read must acquire its own receipt.
            let mut next = Entry::pending(e.target.clone());
            next.seed.clone_from(&e.seed);
            next.modified = seed.capture_modification();
            next.disputed = e.disputed;
            *e = next;
            Ok(())
        })
    }
}
