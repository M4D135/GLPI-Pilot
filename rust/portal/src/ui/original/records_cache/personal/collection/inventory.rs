use super::*;
use glpi_pilot::copies::lists::mapping::Binding;

pub(super) fn identity(ctx: &Context<'_>) -> Local<String> {
    let file = ctx.work.file.ok_or(ABSENT)?;
    let proof = &ctx.source["provenance"];
    Ok(crate::hash(
        json!([
            enrichment::source_key(ctx.source),
            file.workload_date(),
            proof["runId"],
            proof["sourceKind"],
            ctx.source["complete"],
            ctx.source["expectedTotal"],
            file.table.headers,
            file.table.rows().len(),
            file.mapping.interpretation(),
            Selection::binding(
                ctx.work.settings,
                ctx.zone,
                ctx.order,
                proof["scopeFingerprint"].as_str().unwrap_or_default()
            )
        ])
        .to_string(),
    ))
}
fn terms(text: &str, significant: bool) -> BTreeSet<String> {
    const STOP: &str = "avec alors dans depuis des les une pour par pas plus sur sous est sont aux du de la le un et en au ce ces se sa son ses ne ou que qui the and for with from this that not";
    norm(text)
        .split_whitespace()
        .filter(|v| {
            !significant
                || v.encode_utf16().count() > 2 && !STOP.split_whitespace().any(|w| w == *v)
        })
        .map(String::from)
        .collect()
}
pub(super) struct Input<'a> {
    pub ctx: &'a Context<'a>,
    pub file: &'a LocalFileState,
    pub fingerprint: String,
    pub at: DateTime<FixedOffset>,
    pub source: String,
    pub home: String,
    pub complete: bool,
    pub cols: BTreeMap<&'static str, usize>,
    roles: Vec<Binding>,
}
impl<'a> Input<'a> {
    pub(super) fn new(ctx: &'a Context<'a>) -> Local<Self> {
        let file = ctx.work.file.ok_or(ABSENT)?;
        let home = file
            .calendar_site(ctx.work.settings)?
            .ok_or(UNSAFE)?
            .home()
            .trim_end_matches('/')
            .to_owned();
        let source = ctx.source["provenance"]["requestedUrl"]
            .as_str()
            .ok_or(UNSAFE)?
            .split(['?', '#'])
            .next()
            .ok_or(UNSAFE)?
            .to_string();
        if !source
            .strip_prefix(&home)
            .is_some_and(|s| s.is_empty() || s.starts_with('/'))
        {
            return Err(UNSAFE);
        }
        let headers = &file.table.headers;
        if headers.is_empty()
            || headers.len() > 500
            || headers.iter().any(|n| n.encode_utf16().count() > 10000)
        {
            return Err("Le relevé de départ ne permet pas de préparer une collecte ciblée.");
        }
        let total = &ctx.source["expectedTotal"];
        let complete = ctx.source["complete"] == true
            && (total.is_null() || *total == file.table.rows().len());
        Ok(Self {
            ctx,
            file,
            home,
            source,
            complete,
            at: DateTime::parse_from_rfc3339(file.workload_date()).map_err(|_| BAD)?,
            fingerprint: identity(ctx)?,
            cols: file.mapping.indices(headers),
            roles: file.mapping.bindings(headers),
        })
    }
    pub fn cell(&self, i: usize, role: &str) -> &str {
        self.cols
            .get(role)
            .and_then(|col| self.file.table.rows().get(i)?.get(*col))
            .map_or("", String::as_str)
    }
    pub(super) fn list_scope(&self) -> Option<String> {
        self.ctx.source["provenance"]["scopeFingerprint"]
            .as_str()
            .filter(|s| !s.is_empty())
            .map(crate::hash)
    }
    pub(super) fn view(&self) -> crate::library::capture::desktop::InventoryView {
        crate::library::capture::desktop::InventoryView {
            scope: self.list_scope(),
            entities: self.entities(0..self.file.table.rows().len()),
        }
    }
    pub(super) fn inventory(&self) -> Value {
        json!({"sourceUrl":self.source,"observedAt":self.at.to_rfc3339(),"complete":self.complete,"count":self.file.table.rows().len(),
        "selected":null,"sourceFingerprint":self.fingerprint})
    }
    fn role(&self, i: usize) -> (&str, &str) {
        let name = &self.file.table.headers[i];
        if let Some(b) = self.roles.iter().find(|b| b.index == Some(i)) {
            return (b.key, b.label);
        }
        (
            if matches!(norm(name).as_str(), "equipe" | "equipes" | "team" | "teams") {
                "team"
            } else {
                ""
            },
            name,
        )
    }
    fn split(&self, role: &str, text: &str) -> Vec<String> {
        if PERSON.contains(&role) {
            self.file.mapping.names(role, text)
        } else if text.trim().is_empty() {
            Vec::new()
        } else {
            vec![text.trim().into()]
        }
    }
    pub(super) fn catalog(&self, column: &str, search: &str, limit: usize) -> Local<Value> {
        let mut occurrences = HashMap::new();
        for name in &self.file.table.headers {
            *occurrences.entry(name.as_str()).or_insert(0) += 1
        }
        if !column.is_empty() && occurrences.get(column) != Some(&1) {
            return Err("Cette colonne de filtre est absente ou ambiguë dans le relevé.");
        }
        let date_roles:Vec<_>=self.roles.iter().filter(|b|DATES.contains(&b.key)).map(|b|json!({
            "role":b.key,"label":b.label,"column":if b.index.is_some(){b.header.as_str()}else{""},"available":b.index.is_some()})).collect();
        let query = norm(search);
        let mut fields = Vec::new();
        for (i, name) in self.file.table.headers.iter().enumerate() {
            if name.is_empty() || occurrences[name.as_str()] != 1 {
                continue;
            }
            let (role, label) = self.role(i);
            if matches!(role, "id" | "title" | "description" | "solution") || DATES.contains(&role)
            {
                continue;
            }
            let loaded = if column.is_empty() {
                INITIAL.contains(&role)
            } else {
                column == name
            };
            let mut counts = HashMap::<String, (String, usize)>::new();
            if loaded {
                for raw in self.file.table.rows().iter().filter_map(|r| r.get(i)) {
                    let mut seen = HashSet::new();
                    for value in self.split(role, raw) {
                        let text = norm(&value);
                        let key = value.to_uppercase();
                        if text.is_empty() || !text.contains(&query) || !seen.insert(key.clone()) {
                            continue;
                        }
                        counts.entry(key).or_insert((value, 0)).1 += 1;
                    }
                }
            }
            let mut ordered: Vec<_> = counts.into_iter().collect();
            ordered.sort_by(|(x, (_, a)), (y, (_, b))| {
                b.cmp(a)
                    .then_with(|| x.encode_utf16().cmp(y.encode_utf16()))
            });
            let truncated = ordered.len() > limit;
            let values: Vec<_> = ordered
                .into_iter()
                .take(limit)
                .map(|(_, (value, count))| json!({"value":value,"count":count}))
                .collect();
            fields.push(json!({"column":name,"role":role,"label":label,"values":values,"truncated":truncated,"valuesLoaded":loaded}));
        }
        Ok(
            json!({"sourceFingerprint":self.fingerprint,"sourceUrl":self.source,"observedAt":self.at.to_rfc3339(),
            "inventoryComplete":self.complete,"inventoryCount":self.file.table.rows().len(),"titleAvailable":self.cols.contains_key("title"),
            "dateRoles":date_roles,"fields":fields}),
        )
    }
}
impl Input<'_> {
    pub(super) fn entities(&self, rows: impl IntoIterator<Item = usize>) -> Vec<String> {
        let mut seen = HashSet::new();
        rows.into_iter()
            .map(|i| self.cell(i, "entity").trim())
            .filter(|v| !v.is_empty() && seen.insert(v.to_uppercase()))
            .take(21)
            .map(|v| v.chars().take(120).collect())
            .collect()
    }
    pub(super) fn select(
        &self,
        scope: &Scope,
        result: &mut Value,
        targets: &mut Vec<String>,
    ) -> Local<Vec<review::Group>> {
        let dating = !scope.from_date.is_empty() || !scope.to_date.is_empty();
        if dating && !self.cols.contains_key(scope.date_role.as_str()) {
            return Err(
                "La colonne de date choisie est absente ou ambiguë. Vérifiez les correspondances du relevé.",
            );
        }
        if (!scope.text.trim().is_empty() || !scope.similar_subject.trim().is_empty())
            && !self.cols.contains_key("title")
        {
            return Err(
                "Le filtre de sujet nécessite une colonne Titre identifiée sans ambiguïté.",
            );
        }
        let mut filters = Vec::new();
        for f in &scope.fields {
            let mut matching = self
                .file
                .table
                .headers
                .iter()
                .enumerate()
                .filter(|(_, name)| **name == f.column);
            let col=matching.next().map(|(i,_)|i).filter(|_|matching.next().is_none())
                .ok_or("Une colonne filtrée est absente ou ambiguë. Aucun périmètre élargi n’a été préparé.")?;
            let wanted: HashSet<_> = f.values.iter().map(|s| s.trim().to_uppercase()).collect();
            filters.push((col, self.role(col).0, wanted))
        }
        let ids: HashSet<_> = scope
            .ticket_ids
            .iter()
            .map(|s| s.trim_start_matches('0'))
            .collect();
        let text = terms(&scope.text, false);
        let similar = terms(&scope.similar_subject, true);
        if similar.is_empty() && !scope.similar_subject.trim().is_empty() {
            return Err("Le sujet similaire doit contenir au moins un mot significatif.");
        }
        let required = similar.len().min(2).max((similar.len() * 3).div_ceil(5));
        let table = self.file.table.rows();
        let (mut invalid, mut duplicates, mut unknown) = (0, 0, 0);
        let mut by_id = HashMap::<String, usize>::new();
        let mut disputed = HashSet::new();
        let column = queue::identity_column(&self.file.table.headers, self.ctx.work.settings).ok();
        for (i, row) in table.iter().enumerate() {
            let Some(id) = column
                .and_then(|col| row.get(col))
                .and_then(|v| glpi_pilot::ticket::normalize_id(v))
                .filter(|id| queue::address(self.file, self.ctx.work.settings, id).is_ok())
            else {
                invalid += 1;
                continue;
            };
            if let Some(&j) = by_id.get(&id) {
                duplicates += 1;
                if table[j] != *row {
                    disputed.insert(id);
                }
            } else {
                by_id.insert(id, i);
            }
        }
        let mut selected = vec![];
        for (id, i) in by_id {
            if disputed.contains(&id) || (!ids.is_empty() && !ids.contains(id.as_str())) {
                continue;
            }
            if filters.iter().any(|(col, role, wanted)| {
                let value = table[i].get(*col).map_or("", String::as_str);
                !self
                    .split(role, value)
                    .iter()
                    .any(|v| wanted.contains(&v.to_uppercase()))
            }) {
                continue;
            }
            let title = self.cell(i, "title");
            if !text.is_empty() {
                let normalized = norm(title);
                if text.iter().any(|part| !normalized.contains(part)) {
                    continue;
                }
            }
            if required > 0 && terms(title, true).intersection(&similar).count() < required {
                continue;
            }
            if dating {
                let Some(t) = self
                    .file
                    .mapping
                    .date_at(self.cell(i, &scope.date_role), *self.at.offset())
                else {
                    unknown += 1;
                    continue;
                };
                let day = t.date().to_string();
                if day < scope.from_date || (!scope.to_date.is_empty() && day > scope.to_date) {
                    continue;
                }
            }
            selected.push((id, i))
        }
        selected.sort_by(|a, b| a.0.cmp(&b.0));
        let mut warnings = vec![];
        if !self.complete {
            warnings.push("Le relevé de départ est partiel : la sélection et le taux de couverture concernent uniquement les tickets connus dans ce relevé.")
        }
        if invalid > 0 {
            warnings.push("Certaines lignes sans identité GLPI vérifiable ont été exclues.")
        }
        if !disputed.is_empty() {
            warnings.push("Des identifiants figurent sur plusieurs lignes contradictoires ; ces tickets ont été exclus.")
        }
        if unknown > 0 {
            warnings.push("Des tickets sans date interprétable ont été exclus du filtre de dates.")
        }
        let mut inventory = self.inventory();
        let queue = review::prepare(self, &mut selected, result)?;
        let digest = crate::hash(json!([self.fingerprint, scope, selected]).to_string());
        inventory.as_object_mut().ok_or(BAD)?.extend(json!({"selected":selected.len(),"duplicateRows":duplicates,
            "invalidRows":invalid,"ambiguousRows":disputed.len(),"unknownDates":unknown,"scopeFingerprint":digest,
            "verifiedAt":null,"nextOrdinal":0,"installation":self.home,"selectedEntities":self.entities(selected.iter().map(|v|v.1)),
            "currentEntities":self.entities(0..table.len()),"contextMatches":self.ctx.source["provenance"]["scopeFingerprint"].as_str().filter(|s|!s.is_empty()).map(|_|true)
        }).as_object().ok_or(BAD)?.clone());
        result["warnings"] = json!(warnings);
        result["inventory"] = inventory;
        targets.extend(selected.into_iter().map(|(id, _)| id));
        Ok(queue)
    }
}
