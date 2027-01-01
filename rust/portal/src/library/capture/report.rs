//! Journal state belongs to the attempt. Content availability is recalculated
//! from the current shelf so a later repair never rewrites an earlier failure.
use super::*;
pub(crate) fn report_message(category: &str) -> &'static str {
    match category {
        "pending" => "La fiche n’a pas encore été lue pendant cet essai.",
        "reading" => "La lecture de cette fiche est en cours.",
        "cache-reused" => {
            "La copie complète et déjà confirmée a été réutilisée avec le même jeton GLPI."
        }
        "confirmed" => {
            "Le contenu reçu et son jeton de modification ont été confirmés dans le même périmètre."
        }
        "awaiting-final-check" => {
            "Le contenu a été reçu ; sa fraîcheur attend le contrôle final de l’index."
        }
        "incomplete-content" => {
            "Certaines sections n’ont pas été lues complètement. Les contenus déjà enregistrés restent consultables. Une ancienne copie complète peut avoir été conservée."
        }
        "read-timeout" => "Le délai de lecture a été dépassé. La fiche pourra être relue.",
        "browser-unavailable" => {
            "La lecture du navigateur n’a pas abouti. Vérifiez la session GLPI avant de reprendre."
        }
        "access-denied" => {
            "Lecture refusée par le serveur. Seule une nouvelle lecture explicite peut lever cette exclusion."
        }
        "invalid-content" => {
            "La fiche reçue n’a pas satisfait les contrôles de structure ou d’identité."
        }
        "local-changed" => {
            "La copie locale a changé pendant cet essai. Une nouvelle lecture est nécessaire."
        }
        "local-storage" => {
            "L’enregistrement local n’a pas abouti. Vérifiez le dossier et l’espace disponibles."
        }
        "final-check-failed" => {
            "Le contrôle final n’a pas abouti ; le contenu reçu reste à confirmer."
        }
        "scope-not-confirmed" => {
            "Le périmètre final diffère ou reste incomplet ; la fraîcheur n’est pas confirmée."
        }
        "changed-during-capture" => {
            "Les métadonnées GLPI ont changé pendant cet essai. Le contenu doit être relu."
        }
        "missing-last-modified" => {
            "Le contenu enregistré reste consultable. Sa fraîcheur n’est pas confirmée : la date, son format ou le fuseau d’affichage GLPI manque ou reste ambigu. Vérifiez ces réglages avant une nouvelle vérification en ligne."
        }
        "stored-preserved" => {
            "Une copie est déjà conservée. Ce passage complète seulement les contenus absents : cette copie n’a pas été relue, remplacée ni déclarée fraîche."
        }
        "no-longer-visible" => {
            "Cette fiche n’apparaît pas dans le nouvel index accessible. Aucune lecture ni suppression n’a été effectuée."
        }
        "interrupted" => {
            "L’essai s’est arrêté avant la fin de cette lecture ou de sa confirmation."
        }
        "conflicting-version" => {
            "Des versions différentes ont été conservées ; aucune n’est choisie automatiquement comme version actuelle."
        }
        "read-near-modification" => {
            "Cette copie a été lue trop près de sa dernière modification dans GLPI pour en confirmer la fraîcheur ; elle sera relue à la prochaine modification du ticket."
        }
        _ => "Le résultat de cette lecture doit être vérifié.",
    }
}
fn state_label(state: &str) -> &'static str {
    match state {
        "reading" => "Lecture en cours",
        "reused" => "Cache réutilisé",
        "confirmed" => "Contenu confirmé",
        "unconfirmed" => "Contenu à confirmer",
        "partial" => "Lecture partielle",
        "failed" => "Lecture non aboutie",
        "conflict" => "Versions à comparer",
        "unavailable" => "Absent de l’index actuel",
        "interrupted" => "Lecture à reprendre",
        _ => "Non encore lu",
    }
}
fn count(n: usize) -> String {
    let s = n.to_string();
    let mut result = String::new();
    for (i, c) in s.chars().enumerate() {
        if i > 0 && (s.len() - i).is_multiple_of(3) {
            result.push('\u{202f}')
        }
        result.push(c)
    }
    result
}
#[derive(Default)]
struct Totals {
    processed: usize,
    read: usize,
    reused: usize,
    failed: usize,
    partial: usize,
    conflicts: usize,
    unconfirmed: usize,
    retry: usize,
}
impl Totals {
    fn add(&mut self, e: &Entry) {
        self.processed += usize::from(e.processed);
        self.read += usize::from(e.read);
        self.reused += usize::from(e.reused);
        self.failed += usize::from(e.failed);
        self.partial += usize::from(e.partial);
        self.conflicts += usize::from(e.disputed);
        self.unconfirmed += usize::from((e.read || e.reused) && !e.partial && !e.confirmed);
        self.retry += usize::from(e.retry());
    }
    fn report(&self, run: &Run) -> Value {
        let completed = run.status == "completed";
        let ok = completed
            && run.targeted > 0
            && self.processed == run.targeted
            && run.verified
            && self.failed == 0
            && self.partial == 0
            && self.conflicts == 0
            && self.unconfirmed == 0
            && self.retry == 0;
        let label = match run.status.as_str() {
            "paused" => "Collecte en pause",
            "stopped" | "cancelled" => "Collecte arrêtée",
            "completed" if ok => "Collecte validée",
            "completed" => "Collecte terminée, à compléter",
            "interrupted" => "Collecte interrompue",
            "failed" => "Collecte non aboutie",
            _ => "Collecte en cours",
        };
        let mut summary = format!(
            "{label} · {} tickets observés, {}/{} examinés, {} contenus lus, {} réutilisés",
            count(run.observed),
            count(self.processed),
            count(run.targeted),
            count(self.read),
            count(self.reused)
        );
        for (n, title) in [
            (self.failed, "lectures non abouties"),
            (self.partial, "lectures partielles"),
            (self.conflicts, "tickets avec versions en conflit"),
            (self.unconfirmed, "contenus non confirmés"),
            (self.retry, "fiches à reprendre"),
        ] {
            if n > 0 {
                summary.push_str(&format!(" · {} {title}", count(n)))
            }
        }
        if completed && !run.verified {
            summary.push_str(" · Périmètre final non confirmé")
        }
        if completed && run.targeted == 0 {
            summary.push_str(" · Aucun ticket ciblé : aucun contenu validé")
        }
        json!({"runId":run.id,"status":run.status,"isSuccessful":ok,"needsAttention":completed&&!ok,
            "statusLabel":label,"startedAt":run.started,"completedAt":run.ended,"mode":run.mode,
            "allTicketTabs":run.context.reader_signature==ALL_READER,"missingOnly":run.mode=="retry-missing",
            "scope":run.scope,"observed":run.observed,"targeted":run.targeted,"processed":self.processed,
            "read":self.read,"reused":self.reused,"failed":self.failed,"partial":self.partial,
            "conflicts":self.conflicts,"unconfirmed":self.unconfirmed,"retryCount":self.retry,
            "finalScopeVerified":run.verified,"limitations":run.limitations,"message":summary})
    }
}
#[derive(Clone, Debug, PartialEq, Eq)]
pub(crate) struct Deferral {
    pub reason: String,
    pub excluded: bool,
    pub passes: usize,
}
impl Journal<'_> {
    // Port of TicketLibraryStore.CollectionDeferralsAsync: previous failures
    // of this context, newest run first. A denied ticket is never proposed
    // again; a clean read settles an older failure.
    pub(crate) fn deferrals(&self, ctx: &Context) -> Result<BTreeMap<String, Deferral>> {
        ctx.valid(&self.db.state.site)?;
        self.recover()?;
        let mut result: BTreeMap<String, Deferral> = BTreeMap::new();
        let mut settled = BTreeSet::new();
        for run in self.catalog()? {
            if run.status == "running"
                || run.context.installation != ctx.installation
                || run.context.fingerprint != ctx.fingerprint
            {
                continue;
            }
            self.for_each(&run, |entry| {
                let id = &entry.target.ticket_id;
                if settled.contains(id) {
                    return Ok(());
                }
                let denied =
                    entry.category == "no-longer-visible" || entry.category == "access-denied";
                if !denied && !entry.read && entry.confirmed {
                    return Ok(());
                }
                if !denied && entry.read && !entry.failed {
                    settled.insert(id.clone());
                    return Ok(());
                }
                let newer = result.get(id).cloned();
                result.insert(
                    id.clone(),
                    Deferral {
                        reason: if denied {
                            entry.category.clone()
                        } else {
                            newer
                                .as_ref()
                                .map(|d| d.reason.clone())
                                .unwrap_or_else(|| entry.category.clone())
                        },
                        excluded: denied || newer.as_ref().is_some_and(|d| d.excluded),
                        passes: newer.as_ref().map_or(1, |d| d.passes + 1),
                    },
                );
                Ok(())
            })?;
        }
        Ok(result)
    }
    pub(crate) fn report(&self, id: &str) -> Result<Value> {
        let run = self.find(id)?;
        let mut totals = Totals::default();
        self.for_each(&run, |entry| {
            totals.add(&entry);
            Ok(())
        })?;
        Ok(totals.report(&run))
    }
    pub(crate) fn latest(&self) -> Result<Value> {
        self.recover()?;
        match self.catalog()?.first() {
            Some(r) => self.report(&r.id),
            None => Ok(Value::Null),
        }
    }
    pub(crate) fn entries(
        &self,
        id: &str,
        offset: usize,
        limit: usize,
        retry_only: bool,
    ) -> Result<Value> {
        let run = self.find(id)?;
        let limit = limit.clamp(1, 100);
        let offset = offset.min(MAX);
        let mut total = 0usize;
        let mut items = vec![];
        self.for_each(&run,|entry|{
            if retry_only&&!entry.retry(){return Ok(())}
            total+=1;
            if total<=offset||items.len()>=limit{return Ok(())}
            self.guard()?;
            let doc=self.ticket(&entry.target)?;
            let available=doc.as_ref().is_some_and(|d|d.read_at.is_some());
            let complete=available&&doc.as_ref().is_some_and(Doc::complete);
            let current=available&&doc.as_ref().is_some_and(Doc::confirmed);
            let limitations=doc.as_ref().map_or_else(Vec::new,|d|limits(d.capture_limitations()));
            let text=if entry.state=="partial"&&entry.category!="incomplete-content"{
                format!("{} {}",report_message("incomplete-content"),report_message(&entry.category))
            }else{report_message(&entry.category).to_string()};
            items.push(json!({"ticketKey":entry.target.ticket_key,"ticketId":entry.target.ticket_id,
                "state":entry.state,"stateLabel":state_label(&entry.state),"category":entry.category,"message":text,
                "retryable":entry.retry(),"hasContent":available,"hasArchivedContent":false,
                "detailComplete":complete,"detailsCurrent":current,"detailLimitations":limitations}));
            Ok(())
        })?;
        Ok(json!({"total":total,"offset":offset,"limit":limit,"items":items}))
    }
    pub(crate) fn targets(
        &self,
        id: &str,
        ctx: &Context,
        missing_only: bool,
    ) -> Result<Vec<Target>> {
        run_id(id)?;
        ctx.valid(&self.db.state.site)?;
        self.recover()?;
        let run = self.find(id)?;
        if !run.context.continues(ctx) {
            return Err(
                "Le contexte GLPI a changé. Revenez à la source de cet essai ou démarrez une nouvelle collecte.",
            );
        }
        if run.status == "running" {
            return Err("Cet essai est encore en cours.");
        }
        let mut targets = vec![];
        self.for_each(&run, |entry| {
            if entry.retry()
                && (!missing_only
                    || self
                        .ticket(&entry.target)?
                        .is_none_or(|d| d.read_at.is_none()))
            {
                targets.push(entry.target)
            }
            Ok(())
        })?;
        Ok(targets)
    }
    pub(crate) fn all_tabs(&self, id: &str, ctx: &Context) -> Result<bool> {
        run_id(id)?;
        self.catalog()?
            .iter()
            .find(|r| {
                r.id == id
                    && r.context.installation == ctx.installation
                    && r.context.fingerprint == ctx.fingerprint
            })
            .map(|r| r.context.reader_signature == ALL_READER)
            .ok_or("Le passage à reprendre ne correspond pas à cette source.")
    }
}
