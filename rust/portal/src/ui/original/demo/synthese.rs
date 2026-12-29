use super::{BAD, Demo, Local, Value, json, team};
use std::collections::{BTreeMap, BTreeSet};
pub(in crate::ui::original) const OPS: &[&str] = &[
    "assistant.config.get",
    "assistant.config.save",
    "assistant.prepare",
    "assistant.generate",
    "assistant.draft",
];
const STALE: &str = "Cette préparation est périmée. Préparez une nouvelle demande.";
const EMPTY: &str = "Aucun ticket à identifiant unique ne peut être fourni dans ce périmètre.";
const UNSUP: &str =
    "Une partie de la demande n’appartient pas à la grammaire locale. Reformulez-la.";
const FIELD: &str = "Le champ demandé n’est pas disponible dans le relevé.";
const DEFAULT_ROLES: &[&str] = &["id", "status", "priority", "type", "category"];
const ROLES: &[(&str, usize, &str)] = &[
    ("id", 0, "Identifiant"),
    ("title", 1, "Titre"),
    ("status", 2, "Statut"),
    ("modified", 3, "Modification"),
    ("created", 4, "Création"),
    ("priority", 5, "Priorité"),
    ("requester", 6, "Demandeur"),
    ("assignee", 7, "Technicien"),
    ("category", 8, "Catégorie"),
    ("type", 13, "Type"),
    ("group", 14, "Groupe"),
    ("location", 19, "Lieu"),
    ("resolved", 20, "Résolution"),
    ("due", 21, "Échéance"),
];
fn u16len(s: &str) -> usize {
    s.encode_utf16().count()
}
fn clip(s: &str, n: usize) -> String {
    s.chars().take(n).collect()
}
fn cell(row: &[String], i: usize) -> &str {
    row.get(i).map(String::as_str).unwrap_or("")
}
fn norm_id(s: &str) -> Option<String> {
    let t = s.trim();
    (!t.is_empty() && t.chars().all(|c| c.is_ascii_digit())).then(|| t.to_owned())
}
fn is_num(s: &str) -> bool {
    let t = s.trim().trim_start_matches(['+', '-']);
    !t.is_empty()
        && t.chars().filter(|c| matches!(c, '.' | ',')).count() <= 1
        && t.chars().any(|c| c.is_ascii_digit())
        && t.chars()
            .all(|c| c.is_ascii_digit() || matches!(c, '.' | ','))
}
fn check_rev(a: &Value, rev: u64) -> Local<()> {
    if a.get("revision").is_some_and(|v| v.as_u64() != Some(rev)) {
        return Err("La révision du relevé a changé.");
    }
    Ok(())
}
fn txt<'a>(a: &'a Value, k: &str, max: usize) -> Local<Option<&'a str>> {
    match a.get(k) {
        None => Ok(None),
        Some(Value::String(v)) if u16len(v) <= max => Ok(Some(v.as_str())),
        _ => Err(BAD),
    }
}
fn flag(a: &Value, k: &str) -> Local<bool> {
    match a.get(k) {
        None => Ok(false),
        Some(Value::Bool(v)) => Ok(*v),
        _ => Err(BAD),
    }
}
fn num(a: &Value, k: &str, def: i64, lo: i64, hi: i64) -> Local<i64> {
    match a.get(k) {
        None => Ok(def),
        Some(v) => v
            .as_i64()
            .or_else(|| v.as_u64().and_then(|n| i64::try_from(n).ok()))
            .filter(|n| *n >= lo && *n <= hi)
            .ok_or(BAD),
    }
}
fn norm(s: &str) -> String {
    let mut out = String::new();
    for c in s.chars() {
        let c = c.to_lowercase().next().unwrap_or(c);
        out.push(match c {
            'à' | 'á' | 'â' | 'ä' | 'ã' => 'a',
            'é' | 'è' | 'ê' | 'ë' => 'e',
            'í' | 'ì' | 'î' | 'ï' => 'i',
            'ó' | 'ò' | 'ô' | 'ö' | 'õ' => 'o',
            'ú' | 'ù' | 'û' | 'ü' => 'u',
            'ÿ' => 'y',
            'ç' => 'c',
            'ñ' => 'n',
            '’' => '\'',
            _ => c,
        });
    }
    out.split_whitespace().collect::<Vec<_>>().join(" ")
}
fn role_key(s: &str) -> Option<&'static str> {
    Some(match s.trim() {
        "id" | "identifiant" => "id",
        "titre" | "objet" => "title",
        "statut" | "etat" => "status",
        "priorite" => "priority",
        "type" => "type",
        "categorie" => "category",
        "technicien" | "technicien attribue" => "assignee",
        "groupe" | "groupe attribue" => "group",
        "demandeur" => "requester",
        "lieu" | "ville" => "location",
        "date d'ouverture" | "ouverture" => "created",
        "modification" => "modified",
        "echeance" => "due",
        "date de resolution" | "resolution" => "resolved",
        _ => return None,
    })
}
fn role_info(k: &str) -> Option<(usize, &'static str)> {
    ROLES
        .iter()
        .find(|(key, _, _)| *key == k)
        .map(|(_, i, label)| (*i, *label))
}
fn base_label(k: &str) -> &'static str {
    match k {
        "active" => "Actifs reconnus",
        "new" => "Nouveaux",
        "processing" => "En cours",
        "pending" => "En attente",
        "resolved" => "Résolus",
        "closed" => "Clos",
        "high" => "Priorités hautes actives",
        "overdue" => "Actifs à échéance dépassée",
        "soon" => "Actifs à échéance proche",
        "unassigned" => "Actifs sans affectation disponible",
        "without-technician" => "Actifs sans technicien",
        _ => "Toutes les lignes du périmètre",
    }
}
#[derive(Clone)]
struct Cfg {
    provider: String,
    endpoint: String,
    model: String,
    maximum: usize,
    timeout: u64,
}
impl Default for Cfg {
    fn default() -> Self {
        Self {
            provider: "local".into(),
            endpoint: String::new(),
            model: String::new(),
            maximum: 50,
            timeout: 90,
        }
    }
}
impl Cfg {
    fn validate(&self) -> Local<()> {
        if !(1..=200).contains(&self.maximum)
            || !(10..=180).contains(&self.timeout)
            || u16len(&self.endpoint) > 2000
            || u16len(&self.model) > 120
            || self.model.chars().any(char::is_control)
        {
            return Err(BAD);
        }
        if self.provider != "local" || !self.endpoint.is_empty() {
            return Err(BAD);
        }
        Ok(())
    }
}
fn profile(c: &Cfg) -> Value {
    json!({"provider": c.provider, "externalEnabled": false, "endpoint": c.endpoint, "model": c.model, "maximumTickets": c.maximum, "timeoutSeconds": c.timeout, "hasSavedKey": false, "keyEndpoint": "", "roles": ROLES.iter().map(|(k, _, l)| json!({"key": k, "label": l})).collect::<Vec<_>>(), "defaultRoles": DEFAULT_ROLES, "note": "Aucun envoi automatique. La simulation accepte uniquement le moteur local."})
}
#[derive(Clone)]
struct Ticket {
    id: String,
    row: usize,
    fields: Vec<(String, String)>,
}
#[derive(Clone)]
struct Plan {
    id: String,
    rev: u64,
    op: String,
    prompt: String,
    roles: Vec<String>,
    tickets: Vec<Ticket>,
    scope_rows: usize,
    limitations: Vec<String>,
}
#[derive(Clone)]
struct Draft {
    id: String,
    rev: u64,
    query: Value,
    explanation: String,
    assumptions: Vec<String>,
}
#[derive(Default)]
pub(super) struct State {
    cfg: Cfg,
    plan: Option<Plan>,
    draft: Option<Draft>,
}

fn field_key(text: &str, lits: &[String], headers: &[String]) -> Local<String> {
    let mut t = text.trim();
    for p in ["le ", "la ", "les ", "l'", "champ "] {
        if let Some(r) = t.strip_prefix(p) {
            t = r.trim();
            break;
        }
    }
    if let Some(tok) = t.strip_prefix('@') {
        let idx: usize = tok.parse().map_err(|_| UNSUP)?;
        let lit = lits.get(idx).ok_or(UNSUP)?;
        return headers
            .iter()
            .find(|h| h.eq_ignore_ascii_case(lit))
            .map(|h| format!("column:{h}"))
            .ok_or(FIELD);
    }
    role_key(t)
        .and_then(role_info)
        .map(|_| format!("role:{}", role_key(t).unwrap()))
        .ok_or(UNSUP)
}
fn extract(prompt: &str) -> (String, Vec<String>) {
    let chars: Vec<char> = prompt.chars().collect();
    let mut out = String::new();
    let mut lits = Vec::new();
    let mut i = 0;
    while i < chars.len() {
        let close = if chars[i] == '«' {
            Some('»')
        } else if chars[i] == '"' {
            Some('"')
        } else {
            None
        };
        let Some(close) = close else {
            out.push(chars[i]);
            i += 1;
            continue;
        };
        let mut j = i + 1;
        while j < chars.len() && chars[j] != close {
            j += 1;
        }
        if j >= chars.len() {
            out.push(chars[i]);
            i += 1;
            continue;
        }
        lits.push(chars[i + 1..j].iter().collect());
        out.push_str(&format!("@{}", lits.len() - 1));
        i = j + 1;
    }
    (out, lits)
}
fn parse_groups(s: &str, lits: &[String], headers: &[String]) -> Local<Vec<String>> {
    let s = s.replace(" puis ", " et ").replace(" > ", " et ");
    let parts: Vec<&str> = s.split(" et ").collect();
    if parts.is_empty() || parts.len() > 3 {
        return Err(UNSUP);
    }
    parts
        .iter()
        .map(|p| field_key(p.trim(), lits, headers))
        .collect()
}
fn parse_clause(clause: &str, lits: &[String], headers: &[String]) -> Local<Value> {
    let (field, op, value) = if let Some(f) = clause.strip_suffix(" est vide") {
        (f.trim().to_owned(), "empty", String::new())
    } else if let Some(f) = clause
        .strip_suffix(" est renseigne")
        .or_else(|| clause.strip_suffix(" est renseignee"))
    {
        (f.trim().to_owned(), "not-empty", String::new())
    } else {
        let Some(pos) = clause.rfind(' ') else {
            return Err(UNSUP);
        };
        let tok = &clause[pos + 1..];
        if !tok.starts_with('@') || !tok[1..].chars().all(|c| c.is_ascii_digit()) {
            return Err(UNSUP);
        }
        let idx: usize = tok[1..].parse().map_err(|_| UNSUP)?;
        let left = &clause[..pos];
        let (f, o) = [
            (" ne contient pas", "not-contains"),
            (" est egal a", "equals"),
            (" est different de", "not-equals"),
            (" commence par", "starts-with"),
            (" finit par", "ends-with"),
            (" contient", "contains"),
            (" !=", "not-equals"),
            (" >=", "number-gte"),
            (" <=", "number-lte"),
            (" =", "equals"),
            (" >", "number-gt"),
            (" <", "number-lt"),
        ]
        .into_iter()
        .find_map(|(suf, op)| left.strip_suffix(suf).map(|f| (f.trim().to_owned(), op)))
        .ok_or(UNSUP)?;
        let v = lits.get(idx).ok_or(UNSUP)?.clone();
        if o.starts_with("number-") && !is_num(&v) {
            return Err(UNSUP);
        }
        (f, o, v)
    };
    let field = field_key(&field, lits, headers)?;
    Ok(
        json!({"field": field, "operator": op, "value": value, "value2": "", "valueSource": "literal", "value2Source": "literal"}),
    )
}
fn translate(prompt: &str, headers: &[String]) -> Local<(Value, String, Vec<String>)> {
    if prompt.trim().is_empty() || u16len(prompt) > 2000 {
        return Err(BAD);
    }
    let (raw, lits) = extract(prompt);
    let mut t = norm(&raw).trim_end_matches(['?', '.']).trim().to_owned();
    for p in [
        "affiche-moi ",
        "montre-moi ",
        "liste-moi ",
        "compte-moi ",
        "donne-moi ",
        "affiche ",
        "montre ",
        "liste ",
        "compte ",
        "donne ",
        "nombre de ",
        "combien de ",
    ] {
        if let Some(r) = t.strip_prefix(p) {
            t = r.trim().to_owned();
            break;
        }
    }
    let mut agg = "count";
    let mut agg_field = String::new();
    for (phrase, key) in [
        ("moyenne", "average"),
        ("somme", "sum"),
        ("mediane", "median"),
        ("minimum", "min"),
        ("maximum", "max"),
        ("nombre distinct", "distinct"),
    ] {
        if let Some(rest) = t.strip_prefix(&format!("{phrase} de ")) {
            let Some(pos) = rest.find(' ') else {
                return Err(UNSUP);
            };
            let tok = &rest[..pos];
            if !tok.starts_with('@') {
                return Err(UNSUP);
            }
            agg = key;
            agg_field = field_key(tok, &lits, headers)?;
            let after = &rest[pos + 1..];
            t = after
                .strip_prefix("des ")
                .or_else(|| after.strip_prefix("de "))
                .ok_or(UNSUP)?
                .to_owned();
            break;
        }
    }
    for p in ["tous les ", "les ", "des "] {
        if let Some(r) = t.strip_prefix(p) {
            t = r.trim().to_owned();
            break;
        }
    }
    if t == "tickets" {
        t.clear();
    } else if let Some(r) = t.strip_prefix("tickets ") {
        t = r.trim().to_owned();
    } else {
        return Err(UNSUP);
    }
    let mut base = "total";
    for (phrase, key) in [
        ("sans technicien", "without-technician"),
        ("sans affectation", "unassigned"),
        ("a echeance proche", "soon"),
        ("de priorite haute", "high"),
        ("en retard", "overdue"),
        ("en attente", "pending"),
        ("en cours", "processing"),
        ("actifs", "active"),
        ("actif", "active"),
        ("nouveaux", "new"),
        ("nouveau", "new"),
        ("resolus", "resolved"),
        ("resolu", "resolved"),
        ("clos", "closed"),
    ] {
        if t == phrase || t.starts_with(&format!("{phrase} ")) {
            base = key;
            t = t[phrase.len()..].trim().to_owned();
            break;
        }
    }
    let mut groups: Vec<String> = Vec::new();
    if let Some(r) = t.strip_prefix("par ") {
        groups = parse_groups(r, &lits, headers)?;
        t.clear();
    } else if let Some(pos) = t.find(" par ") {
        groups = parse_groups(&t[pos + 5..], &lits, headers)?;
        t = t[..pos].trim().to_owned();
    }
    let mut conds: Vec<Value> = Vec::new();
    if !t.is_empty() {
        let Some(rest) = t.strip_prefix("dont ").or_else(|| t.strip_prefix("avec ")) else {
            return Err(UNSUP);
        };
        let parts: Vec<&str> = rest.split(" et ").collect();
        if parts.len() > 20 {
            return Err(UNSUP);
        }
        for part in parts {
            conds.push(parse_clause(part.trim(), &lits, headers)?);
        }
    }
    if agg != "count" && agg_field.is_empty() {
        return Err(UNSUP);
    }
    let name = prompt
        .chars()
        .take(106)
        .map(|c| if c.is_control() { ' ' } else { c })
        .collect::<String>()
        .trim()
        .to_owned();
    let id = team::guid()?;
    let query = json!({"id": id, "name": name, "description": "", "category": "Assistant", "baseProbe": base, "match": "all", "aggregate": agg, "aggregateField": agg_field, "groupBy": groups.first().cloned().unwrap_or_default(), "favorite": false, "conditionExpression": "", "parameters": [], "computedFields": [], "groupBySecondary": groups.get(1).cloned().unwrap_or_default(), "groupByTertiary": groups.get(2).cloned().unwrap_or_default(), "groupDateBucket": "none", "secondaryDateBucket": "none", "tertiaryDateBucket": "none", "percentile": 90, "conditions": conds});
    Ok((
        query,
        format!(
            "Base : {}. Calcul : {}. {} condition(s) combinée(s) par ET. Les clauses non reconnues sont refusées.",
            base_label(base),
            agg,
            conds.len()
        ),
        vec![
            "Traduction déterministe selon la grammaire locale affichée.".into(),
            "Vérifiez la base, les champs et les résultats dans la prévisualisation.".into(),
        ],
    ))
}
fn summarize(plan: &Plan) -> Local<(String, Vec<Value>, Vec<String>)> {
    let t = norm(&plan.prompt)
        .trim_end_matches(['?', '.'])
        .trim()
        .to_owned();
    let role = if matches!(
        t.as_str(),
        "synthese" | "resume" | "synthese des tickets" | "resume des tickets"
    ) {
        "status"
    } else {
        let Some(mut rest) = t
            .strip_prefix("synthese ")
            .or_else(|| t.strip_prefix("resume "))
        else {
            return Err(UNSUP);
        };
        rest = rest.strip_prefix("des tickets ").unwrap_or(rest);
        let Some(r) = rest.strip_prefix("par ") else {
            return Err(UNSUP);
        };
        role_key(r).ok_or(UNSUP)?
    };
    if !plan.roles.iter().any(|r| r == role) || plan.tickets.is_empty() {
        return Err(FIELD);
    }
    let (_, label) = role_info(role).ok_or(FIELD)?;
    let mut groups: Vec<(String, Vec<&Ticket>)> = Vec::new();
    for ticket in &plan.tickets {
        let value = ticket
            .fields
            .iter()
            .find(|(k, _)| k == role)
            .map(|(_, v)| v.clone())
            .unwrap_or_default();
        if let Some(g) = groups.iter_mut().find(|(k, _)| *k == value) {
            g.1.push(ticket);
        } else {
            groups.push((value, vec![ticket]));
        }
    }
    groups.sort_by(|a, b| b.1.len().cmp(&a.1.len()).then_with(|| a.0.cmp(&b.0)));
    let mut limitations = plan.limitations.clone();
    if groups.len() > 30 {
        limitations.push(format!(
            "Seuls les 30 groupes les plus nombreux sont présentés sur {} valeurs distinctes.",
            groups.len()
        ));
    }
    limitations.push(format!("Décompte des {} tickets explicitement fournis sur {} lignes du périmètre ; aucune extrapolation.", plan.tickets.len(), plan.scope_rows));
    let claims = groups.into_iter().take(30).map(|(value, tickets)| { let shown = if value.is_empty() { "cellule vide".to_owned() } else if u16len(&value) > 700 { format!("{}…", clip(&value, 700)) } else { value }; json!({"text": format!("{} ticket(s) fourni(s) présentent {} : « {} ».", tickets.len(), label.to_lowercase(), shown), "citations": tickets.iter().map(|tk| json!({"ticketId": tk.id, "field": role, "quote": tk.fields.iter().find(|(k, _)| k == role).map(|(_, v)| v.clone()).unwrap_or_default(), "rowIndex": tk.row})).collect::<Vec<_>>()}) }).collect();
    Ok((format!("Répartition locale · {label}"), claims, limitations))
}
impl Demo {
    fn synthese_save(&mut self, a: &Value) -> Local<Value> {
        let _ = flag(a, "forgetKey")?;
        if flag(a, "externalEnabled")? {
            return Err(BAD);
        }
        let cfg = Cfg {
            provider: txt(a, "provider", 20)?.unwrap_or("local").to_owned(),
            endpoint: txt(a, "endpoint", 2000)?.unwrap_or("").to_owned(),
            model: txt(a, "model", 120)?.unwrap_or("").to_owned(),
            maximum: num(a, "maximumTickets", 50, 1, 200)? as usize,
            timeout: num(a, "timeoutSeconds", 90, 10, 180)? as u64,
        };
        cfg.validate()?;
        self.synthese.cfg = cfg.clone();
        self.synthese.plan = None;
        self.synthese.draft = None;
        Ok(profile(&self.synthese.cfg))
    }
    fn synthese_prepare(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        let op = txt(a, "operation", 20)?.unwrap_or("query");
        if !matches!(op, "query" | "summary")
            || txt(a, "provider", 20)?.unwrap_or("local") != "local"
        {
            return Err(BAD);
        }
        let _ = txt(a, "endpoint", 2000)?;
        let _ = txt(a, "model", 120)?;
        let maximum = num(a, "maximumTickets", 50, 1, 200)? as usize;
        let _ = num(a, "timeoutSeconds", 90, 10, 180)?;
        if flag(a, "externalEnabled")?
            || a.get("runId")
                .is_some_and(|v| v.as_str().is_none_or(|s| !s.is_empty()))
        {
            return Err(BAD);
        }
        let prompt = txt(a, "prompt", 2000)?.unwrap_or("");
        if prompt.trim().is_empty() {
            return Err(BAD);
        }
        let rows = self.table.rows();
        let headers = self.table.headers.clone();
        let extracted = self.opened.format("%Y-%m-%dT%H:%M:%S").to_string();
        let mut roles: Vec<String> = Vec::new();
        let mut wanted: Option<BTreeSet<String>> = None;
        if op == "summary" {
            if let Some(Value::Array(items)) = a.get("roles") {
                for item in items {
                    let Some(r) = item.as_str() else {
                        return Err(BAD);
                    };
                    if role_info(r).is_none() {
                        return Err(BAD);
                    }
                    if !roles.contains(&r.to_string()) {
                        roles.push(r.to_string());
                    }
                }
                if !roles.iter().any(|r| r == "id") {
                    roles.insert(0, "id".into());
                }
            } else if a.get("roles").is_some() {
                return Err(BAD);
            } else {
                roles = DEFAULT_ROLES.iter().map(|s| s.to_string()).collect();
            }
            if let Some(Value::Array(items)) = a.get("ticketIds") {
                if items.len() > 200 {
                    return Err(BAD);
                }
                wanted = Some(
                    items
                        .iter()
                        .map(|v| norm_id(v.as_str().ok_or(BAD)?).ok_or(BAD))
                        .collect::<Local<_>>()?,
                );
            } else if a.get("ticketIds").is_some_and(|v| !v.is_null()) {
                return Err(BAD);
            }
        }
        let (tickets, scope, scope_rows, limitations, preview) = if op == "query" {
            let mut fields = ROLES
                .iter()
                .map(|(k, _, l)| format!("role:{k} ({l})"))
                .collect::<Vec<_>>();
            fields.extend(headers.iter().map(|h| format!("column:{h}")));
            let preview = format!(
                "Moteur déterministe local · aucun envoi réseau\n\nPérimètre : Schéma du relevé ; aucun contenu de ticket transmis. La prévisualisation portera sur toutes les lignes du relevé.\nRelevé : {extracted}\nTickets fournis : 0\nDemande : {prompt}\n\nChamps disponibles :\n{}",
                fields.join("\n")
            );
            (Vec::new(), "Schéma du relevé ; aucun contenu de ticket transmis. La prévisualisation portera sur toutes les lignes du relevé.".to_owned(), rows.len(), Vec::new(), preview)
        } else {
            let mut counts: BTreeMap<String, usize> = BTreeMap::new();
            let mut ids = Vec::new();
            for row in rows {
                let id = norm_id(cell(row, 0));
                if let Some(id) = &id {
                    *counts.entry(id.clone()).or_default() += 1;
                }
                ids.push(id);
            }
            let mut usable = Vec::new();
            let mut ambiguous = 0;
            for (i, id) in ids.iter().enumerate() {
                let Some(id) = id.as_ref().filter(|id| counts.get(*id) == Some(&1)) else {
                    ambiguous += 1;
                    continue;
                };
                if wanted.as_ref().is_none_or(|w| w.contains(id)) {
                    usable.push(i);
                }
            }
            let mut limitations = Vec::new();
            if ambiguous > 0 {
                limitations.push(format!("{ambiguous} lignes exclues : identifiant absent, invalide ou répété dans le relevé."));
            }
            if let Some(w) = &wanted {
                let missing = w.len().saturating_sub(usable.len());
                if missing > 0 {
                    limitations.push(format!("{missing} identifiants demandés n’ont pas de ligne unique dans le périmètre sélectionné."));
                }
            }
            if usable.is_empty() {
                return Err(EMPTY);
            }
            if usable.len() > maximum {
                limitations.push(format!("Sélection bornée aux {maximum} premières lignes admissibles sur {}. Ce sous-ensemble n’est pas un échantillon représentatif.", usable.len()));
            }
            let mut shortened = 0;
            let mut tickets = Vec::new();
            for i in usable.into_iter().take(maximum) {
                let mut fields = Vec::new();
                for r in &roles {
                    let (idx, _) = role_info(r).unwrap();
                    let raw = cell(&rows[i], idx);
                    let v = clip(raw, 1000);
                    if v != raw {
                        shortened += 1;
                    }
                    fields.push((r.clone(), v));
                }
                tickets.push(Ticket {
                    id: ids[i].clone().unwrap(),
                    row: i,
                    fields,
                });
            }
            if shortened > 0 {
                limitations.push(format!("{shortened} cellules limitées à 1 000 caractères ; seule la partie affichée dans la préparation est fournie."));
            }
            limitations.push("Les champs sont les valeurs brutes du relevé daté. Ils ne prouvent ni l’état actuel de GLPI, ni les événements entre deux observations.".into());
            let preview = format!(
                "Moteur déterministe local · aucun envoi réseau\n\nPérimètre : Toutes les lignes du relevé\nRelevé : {extracted}\nTickets fournis : {}\nDemande : {prompt}\nLimitations : {}\n\n{}",
                tickets.len(),
                limitations.join(" | "),
                tickets
                    .iter()
                    .map(|tk| format!(
                        "{} (ligne {}) {}",
                        tk.id,
                        tk.row,
                        tk.fields
                            .iter()
                            .map(|(k, v)| format!("{k}={v}"))
                            .collect::<Vec<_>>()
                            .join(" ")
                    ))
                    .collect::<Vec<_>>()
                    .join("\n")
            );
            (
                tickets,
                "Toutes les lignes du relevé".to_owned(),
                rows.len(),
                limitations,
                preview,
            )
        };
        if preview.len() > 256 * 1024 {
            return Err("Préparation de plus de 256 Kio. Réduisez le nombre de tickets.");
        }
        let id = team::guid()?;
        self.synthese.plan = Some(Plan {
            id: id.clone(),
            rev,
            op: op.to_owned(),
            prompt: prompt.to_owned(),
            roles,
            tickets: tickets.clone(),
            scope_rows,
            limitations: limitations.clone(),
        });
        self.synthese.draft = None;
        Ok(
            json!({"preparationId": id, "revision": rev, "operation": op, "preview": preview, "scope": scope, "scopeRows": scope_rows, "extractedAt": extracted, "complete": true, "tickets": tickets.len(), "limitations": limitations, "destination": "Moteur déterministe local · aucun envoi réseau", "provider": "local", "externalEnabled": false, "note": "Préparation uniquement : aucun contenu n’a été envoyé et aucune requête n’a été exécutée."}),
        )
    }
    fn synthese_generate(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        let _ = flag(a, "confirmed")?;
        let pid = txt(a, "preparationId", 96)?.ok_or(STALE)?;
        let Some(plan) = self.synthese.plan.clone() else {
            return Err(STALE);
        };
        if plan.id != pid || plan.rev != rev {
            return Err(STALE);
        }
        if plan.op == "query" {
            let (query, explanation, assumptions) = translate(&plan.prompt, &self.table.headers)?;
            let draft_id = team::guid()?;
            self.synthese.draft = Some(Draft {
                id: draft_id.clone(),
                rev,
                query: query.clone(),
                explanation: explanation.clone(),
                assumptions: assumptions.clone(),
            });
            return Ok(
                json!({"kind": "query", "draftId": draft_id, "revision": rev, "query": query, "explanation": explanation, "assumptions": assumptions, "note": "Proposition validée, non exécutée et non enregistrée. Ouvrez le brouillon dans l’atelier pour prévisualiser ses résultats."}),
            );
        }
        if plan.op == "summary" {
            let (title, claims, limitations) = summarize(&plan)?;
            return Ok(
                json!({"kind": "summary", "revision": rev, "title": title, "limitations": limitations, "claims": claims, "note": "Les références et extraits sont contrôlés contre les tickets fournis. Ce contrôle ne garantit pas que chaque interprétation du modèle est exacte."}),
            );
        }
        Err(BAD)
    }
    fn synthese_draft(&self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        let id = txt(a, "draftId", 96)?.ok_or(STALE)?;
        let Some(d) = &self.synthese.draft else {
            return Err(STALE);
        };
        if d.id != id || d.rev != rev {
            return Err(STALE);
        }
        Ok(
            json!({"query": d.query, "explanation": d.explanation, "assumptions": d.assumptions, "saved": false}),
        )
    }
    pub(in crate::ui::original) fn synthese(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        if a.get("apiKey").is_some_and(|k| k.as_str() != Some("")) || flag(a, "rememberKey")? {
            return Err(BAD);
        }
        if !OPS.contains(&op) {
            return Err("Opération d’assistant inconnue.");
        }
        match op {
            "assistant.config.get" => Ok(profile(&self.synthese.cfg)),
            "assistant.config.save" => self.synthese_save(a),
            "assistant.prepare" => self.synthese_prepare(a, rev),
            "assistant.generate" => self.synthese_generate(a, rev),
            "assistant.draft" => self.synthese_draft(a, rev),
            _ => Err("Opération d’assistant inconnue."),
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn demo() -> Demo {
        Demo::open(Value::Null).unwrap()
    }
    fn prep(d: &mut Demo, op: &str, prompt: &str, extra: Value) -> Value {
        let mut a = json!({"operation": op, "prompt": prompt, "provider": "local", "maximumTickets": 50, "timeoutSeconds": 90, "revision": 7});
        if let Some(m) = extra.as_object() {
            for (k, v) in m {
                a[k] = v.clone();
            }
        }
        d.synthese("assistant.prepare", &a, 7).unwrap()
    }
    #[test]
    fn config_get_save_rejects_secrets() {
        let mut d = demo();
        let got = d.synthese("assistant.config.get", &json!({}), 7).unwrap();
        assert_eq!(got["provider"], json!("local"));
        assert_eq!(got["maximumTickets"], json!(50));
        assert_eq!(got["hasSavedKey"], json!(false));
        assert_eq!(
            d.synthese(
                "assistant.config.save",
                &json!({"provider": "local", "maximumTickets": 20, "timeoutSeconds": 30}),
                7
            )
            .unwrap()["maximumTickets"],
            json!(20)
        );
        assert!(
            d.synthese("assistant.config.save", &json!({"rememberKey": true}), 7)
                .is_err()
        );
        assert!(
            d.synthese("assistant.config.save", &json!({"apiKey": "secret"}), 7)
                .is_err()
        );
        assert!(d.synthese("assistant.config.save", &json!({"provider": "compatible", "endpoint": "http://evil.example/chat", "model": "m"}), 7).is_err());
    }
    #[test]
    fn query_draft_shape_and_filter() {
        let mut d = demo();
        let p = prep(&mut d, "query", "tickets actifs par technicien", json!({}));
        assert_eq!(p["tickets"], json!(0));
        assert!(p["preview"].as_str().unwrap().contains("tickets actifs"));
        let g = d
            .synthese(
                "assistant.generate",
                &json!({"preparationId": p["preparationId"], "revision": 7}),
                7,
            )
            .unwrap();
        assert_eq!(g["kind"], json!("query"));
        assert_eq!(g["query"]["baseProbe"], json!("active"));
        assert_eq!(g["query"]["groupBy"], json!("role:assignee"));
        assert_eq!(g["query"]["aggregate"], json!("count"));
        assert_eq!(g["query"]["id"].as_str().unwrap().len(), 32);
        assert_eq!(
            d.synthese(
                "assistant.draft",
                &json!({"draftId": g["draftId"], "revision": 7}),
                7
            )
            .unwrap()["saved"],
            json!(false)
        );
        let p2 = prep(
            &mut d,
            "query",
            "tickets actifs dont le titre contient \"Site exemple\" par catégorie",
            json!({}),
        );
        let g2 = d
            .synthese(
                "assistant.generate",
                &json!({"preparationId": p2["preparationId"], "revision": 7}),
                7,
            )
            .unwrap();
        assert_eq!(g2["query"]["conditions"][0]["field"], json!("role:title"));
        assert_eq!(g2["query"]["conditions"][0]["operator"], json!("contains"));
        assert_eq!(g2["query"]["conditions"][0]["value"], json!("Site exemple"));
        assert_eq!(g2["query"]["groupBy"], json!("role:category"));
    }
    #[test]
    fn summary_cites_real_demo_tickets() {
        let mut d = demo();
        let idx = d.table.rows().iter().position(|r| r[0] == "1").unwrap();
        let p = prep(
            &mut d,
            "summary",
            "synthèse par statut",
            json!({"ticketIds": ["1", "2"], "roles": ["id", "status"]}),
        );
        assert_eq!(p["tickets"], json!(2));
        let g = d
            .synthese(
                "assistant.generate",
                &json!({"preparationId": p["preparationId"], "revision": 7}),
                7,
            )
            .unwrap();
        assert_eq!(g["kind"], json!("summary"));
        assert!(g["title"].as_str().unwrap().contains("Statut"));
        let first = g["claims"]
            .as_array()
            .unwrap()
            .iter()
            .flat_map(|c| c["citations"].as_array().unwrap().iter())
            .find(|c| c["ticketId"] == json!("1"))
            .unwrap();
        assert_eq!(first["quote"], json!(d.table.rows()[idx][2]));
        assert_eq!(first["field"], json!("status"));
        assert_eq!(first["rowIndex"], json!(idx));
    }
    #[test]
    fn stale_unknown_and_compatible_are_refused() {
        let mut d = demo();
        assert!(d.synthese("assistant.nope", &json!({}), 7).is_err());
        assert!(d.synthese("assistant.prepare", &json!({"operation": "query", "prompt": "tickets", "provider": "compatible", "endpoint": "https://example.invalid/chat/completions", "model": "m", "revision": 7}), 7).is_err());
        let p = prep(&mut d, "query", "tickets actifs", json!({}));
        assert!(
            d.synthese(
                "assistant.generate",
                &json!({"preparationId": p["preparationId"], "revision": 8}),
                7
            )
            .is_err()
        );
        assert!(
            d.synthese(
                "assistant.generate",
                &json!({"preparationId": "00000000000000000000000000000000", "revision": 7}),
                7
            )
            .is_err()
        );
        let bad = prep(&mut d, "query", "montre-moi les choses bizarres", json!({}));
        assert!(
            d.synthese(
                "assistant.generate",
                &json!({"preparationId": bad["preparationId"], "revision": 7}),
                7
            )
            .is_err()
        );
        let bad2 = prep(&mut d, "summary", "synthèse par coût", json!({}));
        assert!(
            d.synthese(
                "assistant.generate",
                &json!({"preparationId": bad2["preparationId"], "revision": 7}),
                7
            )
            .is_err()
        );
        let p = prep(&mut d, "query", "tickets actifs", json!({}));
        d.synthese("assistant.config.save", &json!({"provider": "local"}), 7)
            .unwrap();
        assert!(
            d.synthese(
                "assistant.generate",
                &json!({"preparationId": p["preparationId"], "revision": 7}),
                7
            )
            .is_err()
        );
    }
}
