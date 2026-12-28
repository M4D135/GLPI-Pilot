//! Private per-site checklist templates, separate from the shared journal.
use super::*;
type Templates = BTreeMap<String, Vec<String>>;
const BAD: &str =
    "Modèle invalide. Maximum 30 modèles, 100 caractères par nom et 40 tâches de 500 caractères.";
const GONE: &str = "Modèle introuvable. Vérifiez le nom et ses majuscules.";
const STALE: &str = "Le profil ou les données ont changé. Rechargez avant de réessayer.";
fn originals() -> Templates {
    BTreeMap::from([
        (
            "Intervention".into(),
            [
                "Vérifier le contexte et le contact",
                "Préparer le matériel",
                "Vérifier le résultat",
                "Préparer le compte rendu",
            ]
            .map(String::from)
            .to_vec(),
        ),
        (
            "Passation".into(),
            [
                "Résumer le contexte",
                "Préciser la prochaine action",
                "Identifier le relais",
                "Vérifier les échéances connues",
            ]
            .map(String::from)
            .to_vec(),
        ),
    ])
}
fn clean(s: &str, n: usize) -> Result<String> {
    if s.encode_utf16().count() > n || s.chars().any(char::is_control) {
        return Err(BAD);
    }
    Ok(s.trim().to_owned())
}
fn update(db: &mut Templates, name: &str, items: Option<&[String]>) -> Result<()> {
    if name.encode_utf16().count() > 100 {
        return Err(BAD);
    }
    if let Some(raw) = items {
        let name = clean(name, 100)?;
        if name.is_empty() || raw.len() > 40 || db.len() >= 30 && !db.contains_key(&name) {
            return Err(BAD);
        }
        let values = raw
            .iter()
            .map(|s| clean(s, 500))
            .collect::<Result<Vec<_>>>()?;
        db.insert(name, values.into_iter().filter(|s| !s.is_empty()).collect());
    } else {
        db.remove(name);
    }
    Ok(())
}
fn load(path: &Path) -> Result<Templates> {
    if !path.try_exists().map_err(|_| FAILED)? {
        return Ok(originals());
    }
    let db: Templates =
        serde_json::from_slice(&protect(&team::read(path, MAX)?, false)?).map_err(|_| FAILED)?;
    let mut checked = Templates::new();
    for (name, items) in &db {
        update(&mut checked, name, Some(items))?
    }
    if db != checked {
        return Err(BAD);
    }
    Ok(db)
}
fn count(n: usize) -> String {
    if n == 1 {
        "1 tâche".into()
    } else {
        format!("{n} tâches")
    }
}
fn report(db: &Templates) -> String {
    let mut lines = vec![format!(
        "{} modèles personnels. Saisissez le nom en première ligne puis une tâche par ligne.",
        db.len()
    )];
    for (name, items) in db {
        lines.push(format!("\r\n{name} • {}", count(items.len())));
        lines.extend(items.iter().cloned())
    }
    lines.join("\r\n")
}
#[derive(Clone, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(super) struct Task {
    pub text: String,
    pub done: bool,
}
pub(super) fn lines(items: &[Task]) -> String {
    if items.is_empty() {
        return "À compléter".into();
    }
    items
        .iter()
        .map(|t| format!("{} {}", if t.done { "[x]" } else { "[ ]" }, t.text))
        .collect::<Vec<_>>()
        .join("\r\n")
}
fn mutate(tasks: &mut Vec<Task>, db: &Templates, op: usize, input: &str) -> Result<()> {
    match op {
        19 => {
            let list = db.get(input.trim()).ok_or(GONE)?;
            if tasks.len() + list.len() > 40 {
                return Err(BAD);
            }
            tasks.extend(list.iter().cloned().map(|text| Task { text, done: false }))
        }
        20 | 21 => {
            let n = input
                .trim()
                .parse::<usize>()
                .ok()
                .filter(|n| (1..=tasks.len()).contains(n))
                .ok_or("Indiquez le numéro de tâche à partir de 1.")?
                - 1;
            if op == 20 {
                tasks[n].done = !tasks[n].done
            } else {
                tasks.remove(n);
            }
        }
        _ => return Err(BAD),
    }
    Ok(())
}
pub(crate) fn command(
    site: &str,
    check: bool,
    op: usize,
    input: &str,
    id: Option<u64>,
    confirm: impl FnOnce(&str) -> bool,
) -> Result<String> {
    let role = policy::profile().active();
    workspace::require(role, false)?;
    let guard = open(&location(check)?, site)?;
    let path = guard.path.with_extension("templates.v1");
    let before = load(&path)?;
    if op == 16 {
        return Ok(report(&before));
    }
    let mut next = before.clone();
    let mut edited = None;
    let message = match op {
        17 => {
            let mut rows = input.lines();
            let name = rows.next().ok_or(BAD)?;
            let list = rows.map(String::from).collect::<Vec<_>>();
            update(&mut next, name, Some(&list))?;
            format!(
                "Enregistrer le modèle « {} » avec {} sur ce poste ?{}",
                name.trim(),
                count(next[name.trim()].len()),
                if before.contains_key(name.trim()) {
                    "\nLa version précédente sera remplacée."
                } else {
                    ""
                }
            )
        }
        18 => {
            update(&mut next, input, None)?;
            if next == before {
                return Ok(report(&before));
            }
            format!(
                "Retirer le modèle « {input} » de ce poste ? Les tâches déjà ajoutées restent dans les dossiers."
            )
        }
        19..=21 => {
            let id = id.ok_or(BAD)?;
            let original = &guard
                .db
                .get(&id)
                .ok_or("Conservez d’abord une copie du ticket.")?
                .tasks;
            let mut tasks = original.clone();
            mutate(&mut tasks, &before, op, input)?;
            let description = match op {
                19 => format!("Ajouter le modèle « {} »", input.trim()),
                20 => format!("Inverser la coche de la tâche {}", input.trim()),
                _ => format!("Retirer la tâche {}", input.trim()),
            };
            let prompt = format!(
                "{description} dans le dossier #{id} ?\n{} après enregistrement.",
                count(tasks.len())
            );
            edited = Some((id, original.clone(), tasks));
            prompt
        }
        _ => return Err(BAD),
    };
    drop(guard);
    if !confirm(&message) {
        return Err("Opération annulée. Aucune modification.");
    }
    if policy::blocked() || policy::profile().active() != role {
        return Err(STALE);
    }
    let mut current = open(&location(check)?, site)?;
    if load(&path)? != before {
        return Err(STALE);
    }
    if let Some((id, old, tasks)) = edited {
        let row = current.db.get_mut(&id).ok_or(STALE)?;
        if row.tasks != old {
            return Err(STALE);
        }
        let summary = lines(&tasks);
        row.tasks = tasks;
        persist(&current.path, &current.db)?;
        return Ok(format!("Ticket #{id} • tâches personnelles\r\n{summary}"));
    }
    let bytes = protect(&serde_json::to_vec(&next).map_err(|_| FAILED)?, true)?;
    team::write(&path, &bytes, true)?;
    Ok(report(&next))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn reference_631_template_validation_and_transitions() {
        let j: serde_json::Value =
            serde_json::from_str(include_str!("../../../parity/checklist.json")).unwrap();
        let mut db = originals();
        assert_eq!(serde_json::to_value(&db).unwrap(), j["initial"]);
        for v in j["steps"].as_array().unwrap() {
            let name = v["name"].as_str().unwrap();
            let items: Option<Vec<String>> = serde_json::from_value(v["items"].clone()).unwrap();
            let prev = db.clone();
            let ok = update(&mut db, name, items.as_deref()).is_ok();
            assert_eq!(ok, v["accepted"], "{v}");
            if !ok {
                assert_eq!(db, prev)
            }
            assert_eq!(db.len(), v["count"]);
            assert_eq!(
                serde_json::to_value(db.get(name.trim())).unwrap(),
                v["current"]
            );
        }
    }
    #[test]
    fn private_tasks_are_independent_ordered_and_bounded() {
        let mut db = originals();
        let mut tasks = Vec::new();
        mutate(&mut tasks, &db, 19, "Passation").unwrap();
        update(&mut db, "Passation", None).unwrap();
        mutate(&mut tasks, &db, 20, "2").unwrap();
        assert!(lines(&tasks).contains("[x] Préciser"));
        mutate(&mut tasks, &db, 21, "1").unwrap();
        assert!(lines(&tasks).starts_with("[x] Préciser"));
        assert!(mutate(&mut tasks, &db, 20, "0").is_err());
        for _ in 0..9 {
            mutate(&mut tasks, &db, 19, "Intervention").unwrap()
        }
        assert!(mutate(&mut tasks, &db, 19, "Intervention").is_err());
        assert_eq!(tasks.len(), 39);
    }
}
