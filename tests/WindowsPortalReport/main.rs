//! Independent, offline verifier for the original UI and native desktop checks.
//! Takes a report directory, a run name and the cargo --nocapture transcript.
//! Emit operation names and counters only. Never copy a message or input text.
use std::{collections::BTreeMap, fs, path::Path};
const OPS: &str = include_str!("../../rust/parity/operations.txt");
const REQUIRED: [&str; 18] = [
    "relais.agent.status",
    "relais.generation.status",
    "relais.documents.status",
    "relais.memory.list",
    "relais.kbza.status",
    "maps.workspace.get",
    "maps.workspace.search",
    "maps.workspace.select",
    "maps.workspace.tour.preview",
    "maps.workspace.tour.apply",
    "terrain.tours.state",
    "terrain.tours.stops",
    "terrain.tours.calculate",
    "terrain.tours.delay",
    "terrain.tours.basket",
    "terrain.tours.projection",
    "terrain.review.list",
    "terrain.review.detail",
];
// These commands must stay hidden from the requester profile.
const FIELD_COMMANDS: [&str; 64] = [
    "calendar.export",
    "terrain.tours.export",
    "terrain.tours.projectionExport",
    "terrain.tours.departure",
    "calendar.identity",
    "calendar.reminders.check",
    "calendar.shift",
    "calendar.suggest",
    "identity.clear",
    "identity.create",
    "identity.get",
    "identity.set",
    "maps.workspace.copyIds",
    "maps.workspace.get",
    "maps.workspace.rows",
    "maps.workspace.search",
    "maps.workspace.select",
    "maps.workspace.tour.apply",
    "maps.workspace.tour.preview",
    "terrain.reference.apply",
    "terrain.reference.configure",
    "terrain.reference.delete",
    "terrain.reference.detail",
    "terrain.reference.list",
    "terrain.reference.lookup",
    "terrain.reference.preview",
    "terrain.reference.previewPage",
    "terrain.reference.promote",
    "terrain.reference.reset",
    "terrain.reference.simulate",
    "terrain.reference.state",
    "terrain.reference.upsert",
    "terrain.review.detail",
    "terrain.review.list",
    "terrain.services.get",
    "terrain.services.save",
    "terrain.tours.allocate",
    "terrain.tours.basket",
    "terrain.tours.calculate",
    "terrain.tours.capacity",
    "terrain.tours.compare",
    "terrain.tours.create",
    "terrain.tours.createFromSearch",
    "terrain.tours.day",
    "terrain.tours.delay",
    "terrain.tours.delete",
    "terrain.tours.duplicate",
    "terrain.tours.edit",
    "terrain.tours.list",
    "terrain.tours.move",
    "terrain.tours.open",
    "terrain.tours.point",
    "terrain.tours.projection",
    "terrain.tours.projectionMove",
    "terrain.tours.projectionSave",
    "terrain.tours.proximity",
    "terrain.tours.rebuild",
    "terrain.tours.reconciliation",
    "terrain.tours.save",
    "terrain.tours.select",
    "terrain.tours.state",
    "terrain.tours.stopEdit",
    "terrain.tours.stops",
    "terrain.tours.transition",
];
const DRAFT_REFUSALS: [(&str, &str); 2] = [
    (
        "terrain.tours.save",
        "La tournée a changé. Rechargez son planning avant de poursuivre.",
    ),
    (
        "terrain.tours.create",
        "Enregistrez la tournée en cours ou confirmez l’abandon de son brouillon avant de changer de tournée.",
    ),
];
fn field_access(rows: &Table) -> Check<()> {
    for name in FIELD_COMMANDS {
        if rows.get(name).map(|r| r.visible) != Some([true, false, false, true, true]) {
            return Err(format!("invalid access for {name}"));
        }
    }
    Ok(())
}
fn draft_check(log: &str, rows: &Table, index: usize) -> Check<()> {
    for (name, reason) in DRAFT_REFUSALS {
        if rows[name].failed[index] != 1 || rows[name].ok[index] == 0 {
            return Err(format!(
                "missing success or unexpected draft refusal: {name}"
            ));
        }
        require(log, &format!("gui {name} {reason}"))?;
    }
    Ok(())
}
type Check<T> = Result<T, String>;
#[derive(Default, Debug)]
struct Seen {
    visible: [bool; 5],
    ok: [u32; 2],
    failed: [u32; 2],
}
type Table = BTreeMap<String, Seen>;
fn read(file: &Path) -> Check<String> {
    let b = fs::read(file).map_err(|_| {
        format!(
            "missing {}",
            file.file_name().unwrap_or_default().to_string_lossy()
        )
    })?;
    String::from_utf8(b)
        .map(|s| s.trim_start_matches('\u{feff}').to_owned())
        .map_err(|_| "not UTF-8".into())
}
fn routes(data: &str) -> Check<Table> {
    let mut out = Table::new();
    for line in data.lines().filter_map(|s| s.strip_prefix("ROUTE\t")) {
        let mut row = line.split('\t');
        let name = row.next().ok_or("no operation")?;
        let mut flags = [false; 5];
        for flag in &mut flags {
            *flag = match row.next() {
                Some("0") => false,
                Some("1") => true,
                _ => return Err("invalid registration flag".into()),
            };
        }
        if row.next().is_some()
            || !flags[0] && flags[1..].contains(&true)
            || flags[1] && flags[2..].contains(&true)
            || out
                .insert(
                    name.into(),
                    Seen {
                        visible: flags,
                        ..Seen::default()
                    },
                )
                .is_some()
        {
            return Err("invalid or duplicate registration".into());
        }
    }
    if out.len() != 537 || OPS.lines().count() != 537 || OPS.lines().any(|op| !out.contains_key(op))
    {
        return Err("incomplete registry".into());
    }
    field_access(&out)?;
    Ok(out)
}
fn children(data: &str, ai: bool) -> Check<()> {
    let names: Vec<_> = data
        .lines()
        .map(|s| s.trim().to_ascii_lowercase())
        .collect();
    if !names.iter().any(|s| s == "msedgewebview2.exe")
        || names.iter().any(|s| s == "llama-completion.exe") != ai
        || names
            .iter()
            .any(|s| matches!(s.as_str(), "node.exe" | "playwright.exe" | "dotnet.exe"))
    {
        return Err("unexpected observed process list".into());
    }
    Ok(())
}
fn file_refusal(log: &str, op: &str, row: &Seen, index: usize) -> Check<()> {
    let reason = format!(
        "gui {op} Cette source CSV / Excel contient la liste des tickets, sans leurs fiches détaillées. Utilisez la collecte GLPI par navigateur pour lire les suivis, tâches, solutions et documents."
    );
    if row.ok[index] == 0
        || row.failed[index] != 1
        || log.lines().filter(|l| *l == reason).count() != 1
    {
        return Err(format!(
            "expected both success and a single CSV refusal: {op}"
        ));
    }
    Ok(())
}
fn require(data: &str, line: &str) -> Check<()> {
    if data.lines().any(|s| s == line) {
        Ok(())
    } else {
        Err(format!("missing evidence: {line}"))
    }
}
const DOSSIERS_GUI: &[&str] = &[
    "alerts.acknowledge",
    "alerts.evaluate",
    "alerts.resolve",
    "alerts.rules",
    "alerts.snooze",
    "assistant.config.get",
    "assistant.config.save",
    "assistant.draft",
    "assistant.generate",
    "assistant.prepare",
    "automation.get",
    "automation.recipe",
    "automation.save",
    "automation.tick",
    "calendar.conflicts.export",
    "calendar.conflicts.get",
    "calendar.conflicts.list",
    "calendar.conflicts.resolve",
    "calendar.resource.save",
    "configuration.export",
    "configuration.preview",
    "dashboard.catalog",
    "field.export",
    "history.export",
    "history.open",
    "library.collection.control",
    "library.collection.events",
    "library.collection.preview",
    "library.collection.queues",
    "library.collection.reception",
    "library.collection.resumePreview",
    "library.collection.scope",
    "library.collection.status",
    "library.relais.action.prepare",
    "app.diagnostic",
    "operations.list",
    "library.relais.ask",
    "assistant.picture.read",
    "relais.chat.status",
    "relais.memory.dismiss",
    "relais.journal.status",
    "relais.bench.exam",
    "library.resolution",
    "library.tickets.total",
    "mapping.get",
    "mapping.preview",
    "mapping.save",
    "objects.archives",
    "objects.collect",
    "objects.discover",
    "objects.export",
    "objects.open",
    "objects.search",
    "populations.export",
    "populations.import.commit",
    "populations.import.preview",
    "queries.export",
    "queries.import.commit",
    "queries.import.preview",
    "queries.results.export",
    "queries.widget.add",
    "records.export",
    "records.removeView",
    "records.saveView",
    "relais.bench.finish",
    "relais.bench.generate",
    "relais.bench.load",
    "relais.bench.next",
    "relais.bench.save",
    "relais.bench.start",
    "relais.bench.starter",
    "relais.bench.template",
    "relais.files.clear",
    "relais.files.load",
    "relais.files.preview",
    "relais.files.save",
    "relais.ticket.create.cancel",
    "relais.ticket.create.confirm",
    "relais.ticket.create.prepare",
    "reports.export",
    "reports.preview",
    "sources.capture",
    "sources.remove",
    "sources.save",
    "sources.select",
    "study.feedback",
    "study.idle",
    "study.review",
    "study.start",
    "study.stop",
    "study.view",
    "terrain.reference.export",
    "terrain.reference.import",
    "terrain.reference.importApply",
    "terrain.reference.importPage",
    "trial.copy",
    "trial.erase",
    "trial.finish",
    "trial.item",
    "trial.pause",
    "trial.report",
    "trial.resume",
    "trial.save",
    "trial.start",
    "trial.state",
    "workplace.actions.recheck",
    "workplace.day.handover",
    "workplace.day.outages",
    "workplace.draft.compose",
    "workplace.draft.copy",
    "workplace.enrichment.get",
    "workplace.enrichment.open",
    "workplace.enrichment.prepare",
    "workplace.enrichment.run",
    "workplace.enrichment.update",
    "workplace.preferences.save",
    "workplace.reminders.check",
    "workplace.template.remove",
    "workplace.template.save",
    "workspace.conflict.compare",
    "workspace.conflict.export",
    "workspace.conflicts",
    "workspace.publishTour",
];

fn dossiers(rows: &Table, index: usize) -> Check<()> {
    for &op in DOSSIERS_GUI {
        let r = rows.get(op).ok_or("missing command")?;
        let requester = matches!(
            op,
            "assistant.picture.read"
                | "relais.memory.dismiss"
                | "relais.chat.status"
                | "relais.ticket.create.prepare"
                | "relais.ticket.create.cancel"
                | "relais.ticket.create.confirm"
        );
        if r.visible != [true, false, requester, true, true]
            || r.ok[index] == 0
            || r.failed[index] != 0
        {
            return Err(format!("invalid access or failed exercise: {op}"));
        }
    }
    Ok(())
}
const BUSINESS_GUI: [&str; 63] = [
    "dashboard.board.create",
    "dashboard.business.copy",
    "dashboard.business.reset",
    "dashboard.copyIds",
    "dashboard.data",
    "dashboard.get",
    "dashboard.history",
    "dashboard.layout.append",
    "dashboard.layout.export",
    "dashboard.layout.get",
    "dashboard.layout.import",
    "dashboard.layout.redo",
    "dashboard.layout.save",
    "dashboard.layout.undo",
    "dashboard.presentation.get",
    "dashboard.presentation.save",
    "dashboard.rows",
    "dashboard.selection.remember",
    "field.catalogue.get",
    "field.catalogue.save",
    "field.close",
    "field.conflict.resolve",
    "field.get",
    "field.kits",
    "field.open",
    "field.options",
    "field.printed",
    "field.report",
    "field.save",
    "field.versions",
    "history.absent.references",
    "history.analysis.page",
    "history.analysis.rows",
    "history.analyze",
    "history.archive",
    "history.changes",
    "history.compare",
    "history.list",
    "history.protect",
    "history.ticket",
    "populations.delete",
    "populations.list",
    "populations.upsert",
    "queries.delete",
    "queries.explain",
    "queries.fields",
    "queries.get",
    "queries.list",
    "queries.preview",
    "queries.results",
    "queries.rows",
    "queries.save",
    "workplace.document.download",
    "workplace.queue.add",
    "workplace.queue.move",
    "workplace.relation.open",
    "workplace.ticket.compare",
    "workplace.ticket.handover",
    "workplace.ticket.insights",
    "workplace.ticket.intelligence",
    "workplace.ticket.links",
    "workplace.ticket.list",
    "workplace.ticket.recurrence",
];
// The non-demo selection test deliberately submits one inaccessible row.
// A positive selection and a completed re-read must surround the exact rejection.
fn map_selection(log: &str, seen: &Seen, index: usize) -> Check<()> {
    const EXPECTED: [&str; 5] = [
        "gui maps.workspace.select ok",
        "gui maps.workspace.select Une ligne sélectionnée est hors du périmètre de cette carte.",
        "gui maps.workspace.rows ok",
        "gui maps.workspace.search ok",
        "gui maps.workspace.select ok",
    ];
    let events: Vec<_> = log
        .lines()
        .filter(|s| s.starts_with("gui maps.workspace."))
        .collect();
    if seen.failed[index] != 1
        || seen.ok[index] < 2
        || !events.windows(EXPECTED.len()).any(|w| w == EXPECTED)
    {
        return Err("invalid selection, refusal or recovery on the live map".into());
    }
    Ok(())
}

fn gui(log: &str, rows: &mut Table, ai: bool) -> Check<()> {
    for marker in [
        "original offline cache restored without input file, mapping and private views reopened, view removed, clear kept rows and basket ok",
        "original saved selection encrypted reload order preserved test file isolated ok",
        "original threshold editor saved 100 percent, recalculated and removed selection ok",
        "original CSV import reordered columns filtered grid active rows, mapped quality, personal identity, persisted query reopened and removed, packs and hierarchy, linked query widget and undo, saved slides, diagnostic scope and business profile, live ticket agenda, resources and reminders, indicator catalogue, calendar files, participation details, slot proposals and matrices, appointment edits, repeated identity and ticket chronology, technician workload, coverage and team CSV, local dispatch and priorities, private day and ticket list, file-only detail refusals, personal scope and intelligence guard, live map ticket selection and private field sheet, isolated component controls and OCR selection guards, CSV and XLSX projection, source restoration and board undo without data ok",
        "original clipboard PNG through composer Windows OCR, editable 4257 ok",
        "original assistant source opens same solution, manual dismissal, chat scope and confidential exam ok",
        "original home navigation counters icon CSS ready ok",
        "original model catalogue 13 cards ok",
        "original requester single instruction ok",
        "original new conversation cleared requester warning no previous question ok",
        "original requester fallback preserves warning no send ok",
        "original offline ticket map to tour draft and calculated planning ok",
        "original applied reference session updated and ticket map reloaded ok",
        "original review 60 tickets four sites stale save and dirty replacement denied delay unchanged ok",
        "original calendar shift and undo two visits, map copy cancelled, ready from search and projection saved ok",
        "original projection CSV, calendar and tour ICS HTML prepared, cancelled without briefing marker ok",
        "original building created and removed, reference preview reset and safe application ok",
        "original pilot workspace visible with sections ok",
        "original named view restored with 10 resolved tickets ok",
        "original file preview masked one column and cancelled without writing ok",
        "original queue ticket list links relation document handover recurrence and 59 comparisons ok",
        "original protected snapshots compare ticket history analysis and population edits ok",
        "original field partial kit catalogue versions and safe printed report ok",
        "original queries grouped page and explanation pilot group drilldown 60 rows statuses deck undo redo append and reset ok",
        "original exercise exit restored empty source ok",
    ] {
        require(log, marker)?
    }
    require(
        log,
        &format!("original assistant local response displayed model {ai} ok"),
    )?;
    let index = usize::from(ai);
    for message in log.lines().filter_map(|s| s.strip_prefix("gui ")) {
        let (name, result) = message.split_once(' ').ok_or("bad event format")?;
        let row = rows.get_mut(name).ok_or("unknown operation")?;
        if result == "ok" {
            if !row.visible[0] {
                return Err(format!("unregistered success: {name}"));
            }
            row.ok[index] += 1
        } else {
            row.failed[index] += 1
        }
    }
    for op in REQUIRED {
        if op == "maps.workspace.select" {
            map_selection(log, &rows[op], index)?;
            continue;
        }
        if rows[op].ok[index] == 0 || rows[op].failed[index] != 0 {
            return Err(format!("missing or failed GUI operation: {op}"));
        }
    }
    dossiers(rows, index)?;
    for op in BUSINESS_GUI {
        let row = rows.get(op).ok_or("missing business command")?;
        if row.visible != [true, false, false, true, true] {
            return Err(format!("invalid business access: {op}"));
        }
        if matches!(
            op,
            "workplace.ticket.intelligence"
                | "workplace.ticket.links"
                | "workplace.ticket.compare"
                | "workplace.ticket.insights"
                | "workplace.ticket.handover"
        ) {
            file_refusal(log, op, row, index)?;
            continue;
        }
        if !matches!(
            op,
            "field.conflict.resolve" | "history.analysis.rows" | "dashboard.copyIds"
        ) && (row.ok[index] == 0 || row.failed[index] != 0)
        {
            return Err(format!("missing or failed business command: {op}"));
        }
    }
    draft_check(log, rows, index)?;
    require(log, "gui maps.workspace.copyIds Copie annulée.")?;
    require(log, "gui dashboard.copyIds Copie annulée.")?;
    for op in FIELD_COMMANDS {
        let row = &rows[op];
        let (min_ok, failures) = match op {
            "maps.workspace.copyIds" => (0, 1),
            "maps.workspace.select" => (2, 1),
            "terrain.tours.create" | "terrain.tours.save" => (1, 1),
            "calendar.export"
            | "terrain.tours.export"
            | "terrain.tours.departure"
            | "calendar.shift" => (2, 0),
            _ => (1, 0),
        };
        if row.ok[index] < min_ok
            || row.failed[index] != failures
            || min_ok == 0 && row.ok[index] != 0
        {
            return Err(format!("incomplete field scenario: {op}"));
        }
    }
    Ok(())
}
fn verify(root: &Path, run: &str, trace: &Path) -> Check<()> {
    if run.is_empty() || !run.bytes().all(|c| c.is_ascii_alphanumeric() || c == b'-') {
        return Err("invalid run name".into());
    }
    let mut rows = routes(&read(trace)?)?;
    for ai in [false, true] {
        for original in [true, false] {
            let name = format!(
                "window-{run}{}{}",
                if original { "-gui" } else { "" },
                if ai { "-ai" } else { "" }
            );
            let dir = root.join(&name);
            let log = read(&dir.join("portal-check.txt"))?;
            if log.lines().last() != Some("PASS")
                || read(&dir.join("desktop-cleanup.txt"))?.trim() != "Temporary check removed"
            {
                return Err(format!("unfinished check: {name}"));
            }
            children(&read(&dir.join("children.txt"))?, ai)?;
            if original {
                gui(&log, &mut rows, ai)?;
                for picture in [
                    "pilotage-tickets.png",
                    "vue-resolus.png",
                    "vues-memorisees.png",
                    "accueil.png",
                    "modeles.png",
                    "assistant.png",
                    "carte-tickets.png",
                    "tournee-apercu.png",
                    "tournee-planning.png",
                ] {
                    if !fs::metadata(dir.join(picture)).is_ok_and(|m| m.is_file() && m.len() > 0) {
                        return Err("missing UI capture".into());
                    }
                }
            } else {
                require(&log, "power warm verified demo refused resume no POST ok")?;
                if ai {
                    require(&log, "local generation and source ok")?;
                    require(
                        &log,
                        "local guide generation and verified original no POST ok",
                    )?
                }
            }
        }
    }
    println!(
        "operation\tregistered\tinternal\trequester\ttech\tadmin\tok\tok_ai\terrors\terrors_ai"
    );
    for name in OPS.lines() {
        let r = &rows[name];
        let flags = r.visible.map(|v| if v { "1" } else { "0" }).join("\t");
        println!(
            "{name}\t{flags}\t{}\t{}\t{}\t{}",
            r.ok[0], r.ok[1], r.failed[0], r.failed[1]
        );
    }
    Ok(())
}
fn main() -> Result<(), String> {
    let args = std::env::args().skip(1).collect::<Vec<_>>();
    let [base, name, trace] = args.as_slice() else {
        return Err("expected directory, run and route log".into());
    };
    verify(Path::new(base), name, Path::new(trace))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn map_refusal_requires_single_exact_guard_and_recovery() {
        let log = "gui maps.workspace.select ok\n\
                   gui maps.workspace.select Une ligne sélectionnée est hors du périmètre de cette carte.\n\
                   gui maps.workspace.rows ok\n\
                   gui maps.workspace.search ok\n\
                   gui maps.workspace.select ok";
        let mut row = Seen {
            ok: [2, 2],
            failed: [1, 1],
            ..Seen::default()
        };
        for i in 0..2 {
            map_selection(log, &row, i).unwrap();
            assert!(map_selection(&log.replace("hors", "erreur"), &row, i).is_err());
            assert!(map_selection(&log.replace("rows ok", "rows error"), &row, i).is_err());
            assert!(map_selection(&log[..log.rfind('\n').unwrap()], &row, i).is_err());
            for n in [0, 2] {
                row.failed[i] = n;
                assert!(map_selection(log, &row, i).is_err());
            }
        }
    }

    #[test]
    fn field_access_rejects_leaks_and_missing_tech() {
        let mut rows: Table = FIELD_COMMANDS
            .iter()
            .map(|name| {
                (
                    name.to_string(),
                    Seen {
                        visible: [true, false, false, true, true],
                        ..Seen::default()
                    },
                )
            })
            .collect();
        assert_eq!(rows.len(), 64);
        field_access(&rows).unwrap();
        for name in FIELD_COMMANDS {
            for i in 0..5 {
                rows.get_mut(name).unwrap().visible[i] ^= true;
                assert!(field_access(&rows).is_err());
                rows.get_mut(name).unwrap().visible[i] ^= true;
            }
        }
    }
    #[test]
    fn file_guard_requires_one_exact_refusal_and_a_positive_case() {
        let name = "workplace.ticket.intelligence";
        let line = format!(
            "gui {name} Cette source CSV / Excel contient la liste des tickets, sans leurs fiches détaillées. Utilisez la collecte GLPI par navigateur pour lire les suivis, tâches, solutions et documents."
        );
        let mut row = Seen {
            ok: [1, 0],
            failed: [1, 1],
            ..Seen::default()
        };
        file_refusal(&line, name, &row, 0).unwrap();
        assert!(file_refusal(&line, name, &row, 1).is_err());
        assert!(file_refusal("unrelated", name, &row, 0).is_err());
        row.failed[0] = 2;
        assert!(file_refusal(&line, name, &row, 0).is_err());
    }
    #[test]
    fn unrelated_errors_are_not_draft_guards() {
        let mut rows: Table = DRAFT_REFUSALS
            .iter()
            .map(|(op, _)| {
                (
                    op.to_string(),
                    Seen {
                        ok: [1, 1],
                        failed: [1, 1],
                        ..Seen::default()
                    },
                )
            })
            .collect();
        let log = DRAFT_REFUSALS
            .iter()
            .map(|(op, reason)| format!("gui {op} {reason}\n"))
            .collect::<String>();
        draft_check(&log, &rows, 0).unwrap();
        assert!(draft_check(&log.replace(DRAFT_REFUSALS[1].1, "autre erreur"), &rows, 0).is_err());
        let op = DRAFT_REFUSALS[0].0;
        rows.get_mut(op).unwrap().ok[1] = 0;
        assert!(draft_check(&log, &rows, 1).is_err());
        rows.get_mut(op).unwrap().failed[0] = 2;
        assert!(draft_check(&log, &rows, 0).is_err());
    }
    #[test]
    fn dossier_checks_require_both_results_and_the_expected_profile() {
        let mut rows = Table::new();
        for &name in DOSSIERS_GUI {
            let requester = name.starts_with("relais.ticket.create.")
                || matches!(
                    name,
                    "assistant.picture.read" | "relais.memory.dismiss" | "relais.chat.status"
                );
            assert!(
                rows.insert(
                    name.to_owned(),
                    Seen {
                        visible: [true, false, requester, true, true],
                        ok: [1, 1],
                        failed: [0, 0]
                    }
                )
                .is_none()
            );
        }
        assert!(dossiers(&rows, 0).is_ok());
        let op = "records.saveView";
        rows.get_mut(op).unwrap().ok[1] = 0;
        assert!(dossiers(&rows, 1).is_err());
        rows.get_mut(op).unwrap().visible[2] = true;
        assert!(dossiers(&rows, 0).is_err());
        rows.get_mut(op).unwrap().visible[2] = false;
        rows.get_mut(op).unwrap().failed[0] = 1;
        assert!(dossiers(&rows, 0).is_err());
    }
    #[test]
    fn registration_is_exact() {
        let rows = OPS
            .lines()
            .map(|op| format!("ROUTE\t{op}\t1\t0\t0\t1\t1\n"))
            .collect::<String>();
        assert!(routes(&rows).is_ok());
        assert!(routes(&rows.replacen("\t1\t0", "\t0\t0", 1)).is_err());
        assert!(routes(&rows.replacen("ROUTE", "OTHER", 1)).is_err());
        assert!(routes(&format!("{rows}{rows}")).is_err());
    }
    #[test]
    fn observed_processes_match_the_requested_run() {
        let names = "msedgewebview2.exe\r\nllama-completion.exe\r\n";
        assert!(children(names, true).is_ok());
        assert!(children(names, false).is_err());
        for bad in ["DoTNet.exe", "NODE.EXE", "playwright.exe"] {
            assert!(children(&format!("{names}{bad}"), true).is_err())
        }
    }
}
