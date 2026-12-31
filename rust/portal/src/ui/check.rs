//! Isolated UI exercise. Only run with the intercepted fixture installation.
use super::*;
fn pick(app: &mut App, id: usize, index: usize) -> Result<()> {
    unsafe {
        SendMessageW(app.win.item(id), CB_SETCURSEL, index, 0);
    }
    app.command(id)
}
fn verify_tools(app: &mut App, file: &mut std::fs::File) -> Result<()> {
    use actions::Proposal;
    use glpi_pilot::ticket::actions::Kind;
    let check = |ok: bool, name: &str| -> Result<()> {
        if !ok {
            return Err(name.into());
        }
        Ok(())
    };
    pick(app, PANEL, CASES)?;
    pick(app, OPTION, 22)?;
    app.command(PRIMARY)?;
    let listing = app.win.get(OUTPUT);
    let code = listing
        .strip_prefix("Lecture ")
        .and_then(|s| s.split_ascii_whitespace().next())
        .filter(|v| v.len() == 12 && v.bytes().all(|c| c.is_ascii_hexdigit()))
        .ok_or("Code de lecture")?;
    let view = app.view.as_ref().ok_or("fiche absente")?;
    let hit = glpi_pilot::ticket::treatment::search(&view.sections, "diagnostic", 1);
    let hit = hit.first().ok_or("rubrique diagnostic")?;
    let section = hit.section + 1;
    let row = hit.row + 1;
    let col = hit.data.rows[hit.row]
        .iter()
        .position(|v| v.contains("Diagnostic initial"))
        .ok_or("cellule diagnostic")?
        + 1;
    for (op, raw, needle) in [
        (
            23,
            format!("{code};{section};1;1;diagnostic"),
            "Diagnostic initial",
        ),
        (
            24,
            format!("{code};{section};{row};{col}"),
            "Diagnostic initial",
        ),
        (
            24,
            format!("ancien;{section};{row};{col}"),
            "fiche a changé",
        ),
        (25, "diagnostic".to_owned(), "Contenu : Diagnostic initial"),
        (26, format!("{code};document;1;10"), "Capture.pdf"),
        (26, format!("{code};relation"), "Poste lié"),
        (27, String::new(), "Tâches •"),
        (28, format!("{code};{section}"), "annulé"),
        (29, String::new(), "Aucune position"),
    ] {
        pick(app, OPTION, op)?;
        app.win.set(ENTRY, &raw);
        app.command(PRIMARY)?;
        if !app.win.get(OUTPUT).contains(needle) {
            writeln!(file, "reading {op} • {}", app.win.get(STATUS))?;
            return Err("Lecture de la fiche".into());
        }
    }
    app.win.set(ENTRY, "");
    writeln!(
        file,
        "ticket sections focus full cell stale read refused search links insights position cancelled no POST ok"
    )?;
    pick(app, PANEL, CASES)?;
    pick(app, OPTION, 1)?;
    app.command(PRIMARY)?;
    if !app.win.get(OUTPUT).contains("#42") {
        writeln!(file, "save error {}", app.win.get(STATUS))?;
        return Err("save".into());
    }
    pick(app, OPTION, 3)?;
    app.win.set(ENTRY, "Note locale de contrôle");
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("Note locale de contrôle"),
        "note",
    )?;
    pick(app, OPTION, 4)?;
    app.command(PRIMARY)?;
    pick(app, PANEL, DAY)?;
    check(app.win.get(OUTPUT).contains("★ Ticket #42"), "pin")?;
    writeln!(file, "DPAPI case note pin day ok")?;
    pick(app, PANEL, CASES)?;
    for (op, needle) in [
        (31, "Actif • #42"),
        (30, "1/12 onglets"),
        (32, "0/12 onglets"),
        (36, "Préférences • révision 0"),
    ] {
        pick(app, OPTION, op)?;
        app.command(PRIMARY)?;
        if !app.win.get(OUTPUT).contains(needle) {
            writeln!(file, "workplace {op} {}", app.win.get(STATUS))?;
            return Err("espace personnel".into());
        }
    }
    let old = app.win.get(ENTRY);
    if !old.contains("FavoriteSections") {
        return Err("préférences illisibles".into());
    }
    pick(app, OPTION, 37)?;
    app.win.set(ENTRY, &old.replace("\"team\"", "\"personal\""));
    app.command(PRIMARY)?;
    if !app.win.get(OUTPUT).contains("Espace personal") {
        return Err("enregistrement des préférences".into());
    }
    app.win.set(ENTRY, &old);
    app.command(PRIMARY)?;
    if !app.win.get(STATUS).contains("périmées") {
        return Err("préférences anciennes acceptées".into());
    }
    pick(app, OPTION, 36)?;
    app.command(PRIMARY)?;
    if !app.win.get(ENTRY).contains("personal") {
        return Err("relecture des préférences".into());
    }
    pick(app, OPTION, 2)?;
    app.command(PRIMARY)?;
    if !app.win.get(OUTPUT).contains("Note locale de contrôle") || fixture::posts() != 0 {
        return Err("dossier perdu".into());
    }
    app.win.set(ENTRY, "");
    writeln!(
        file,
        "workplace open close preferences encrypted reload stale refused notes retained no POST ok"
    )?;

    {
        let dir = std::env::current_dir()?.join("test-workspace");
        let mut st = crate::workspace::Store::open(&dir, fixture::HOME, Role::Tech)?;
        st.edit().enter("PAR;Paris;48.85;2.35")?;
        st.edit().enter("LYO;Lyon;45.76;4.83")?;
        st.save(Role::Tech, false)?;
    }
    pick(app, PANEL, FILES)?;
    for index in 0..files::CHOICES.len() {
        pick(app, OPTION, index)?;
        app.command(PRIMARY)?;
        check(
            app.win.selected(OPTION) == index && app.win.get(OUTPUT) == crate::files::DEMO,
            "copies demo",
        )?;
    }
    writeln!(
        file,
        "public search Learn Wiki browser links blocked in demo no external request ok"
    )?;
    app.verify_copy()?;
    writeln!(
        file,
        "copy controls protected, synthetic mask and expired preview ok"
    )?;
    pick(app, PANEL, STUDY)?;
    for op in 0..study::CHOICES.len() {
        pick(app, OPTION, op)?;
        app.command(PRIMARY)?;
        check(
            app.win.selected(OPTION) == op && app.win.get(OUTPUT) == study::DEMO,
            "study blocked in simulation",
        )?;
    }
    writeln!(file, "study controls blocked in simulation no data read ok")?;
    pick(app, PANEL, GUIDES)?;
    check(
        app.win
            .get(OUTPUT)
            .contains("désactivés pendant la simulation"),
        "guides demo",
    )?;
    for index in [2, 3, 5, 9, 10, 12, 15, 16, 17, 18, 19] {
        pick(app, OPTION, index)?;
        app.command(PRIMARY)?;
        check(
            app.win.selected(OPTION) == index
                && app
                    .win
                    .get(OUTPUT)
                    .contains("désactivés pendant la simulation"),
            "guide barrier",
        )?;
    }
    writeln!(
        file,
        "guide imports scans search and generation protected in demo ok"
    )?;
    pick(app, PANEL, MAP)?;
    check(
        app.win.get(OUTPUT).contains("Paris")
            && unsafe { IsWindowVisible(app.win.item(CANVAS)) } != 0,
        "map",
    )?;
    pick(app, OPTION, 2)?;
    app.win.set(ENTRY, "PAR,LYO");
    app.command(PRIMARY)?;
    check(app.win.get(OUTPUT).contains("2 étapes"), "route")?;
    pick(app, OPTION, 7)?;
    check(app.win.get(OUTPUT).contains("ambiguous"), "review filters")?;
    pick(app, OPTION, 8)?;
    check(
        app.win.get(OUTPUT).contains("Numéro de ligne"),
        "review detail",
    )?;
    writeln!(file, "terrain review filter and detail controls ok")?;
    pick(app, OPTION, 9)?;
    app.win.set(ENTRY, "tournée");
    app.command(PRIMARY)?;
    let preview = app.win.get(OUTPUT);
    check(
        preview.contains("2 sur 2")
            && preview.contains("Coordonnées déclarées")
            && preview.contains("[PAR]")
            && preview.contains("[LYO]"),
        "ordered offline preview",
    )?;
    app.win.set(ENTRY, "sites;introuvable");
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("Vérifiez les identifiants"),
        "unknown map site",
    )?;
    writeln!(file, "offline tour preview missing site refused ok")?;
    pick(app, OPTION, 11)?;
    app.command(PRIMARY)?;
    check(
        app.win.get(ENTRY).contains("RoutingProfile"),
        "tour service settings",
    )?;
    pick(app, OPTION, 12)?;
    app.win.set(
        ENTRY,
        r#"{"RoutingEndpoint":"https://route.invalid/?q=test"}"#,
    );
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("HTTP(S)"),
        "tour provider invalid",
    )?;
    app.win.set(ENTRY,r#"{"RoutingEndpoint":"https://route.invalid/osrm","RoutingProfile":"bike","WeatherEndpoint":"https://weather.invalid/daily"}"#);
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("Aucun envoi"),
        "tour provider saved",
    )?;
    pick(app, OPTION, 11)?;
    app.command(PRIMARY)?;
    check(
        app.win.get(ENTRY).contains("bike"),
        "tour provider reloaded",
    )?;
    for option in [13, 14] {
        pick(app, OPTION, option)?;
        app.win.set(ENTRY, "2026-10-26");
        app.command(PRIMARY)?;
        check(
            app.win.get(OUTPUT).contains("Aucune coordonnée envoyée") && app.sync_job.is_none(),
            "tour consent cancelled",
        )?;
    }
    writeln!(
        file,
        "tour settings encrypted reload rejected query provider consent cancelled no network ok"
    )?;
    pick(app, PANEL, TEAM)?;
    check(
        !app.win.get(OUTPUT).contains("Note locale de contrôle")
            && app.win.get(OUTPUT).contains("Aucun registre"),
        "public/private",
    )?;
    pick(app, OPTION, 15)?;
    check(
        app.win.get(OUTPUT).contains("Calendrier partagé"),
        "calendar display",
    )?;
    for option in 25..=34 {
        pick(app, OPTION, option)?;
        check(
            app.win.get(OUTPUT).contains(if option >= 32 {
                "Identifiant"
            } else {
                "93 jours"
            }),
            "agenda help",
        )?;
    }
    pick(app, OPTION, 16)?;
    check(
        app.win.get(OUTPUT).contains("Europe/Paris"),
        "calendar entry",
    )?;
    pick(app, PANEL, LIBRARY)?;
    check(app.win.get(OUTPUT).contains("0 tickets"), "library initial")?;
    for op in 31..=34 {
        pick(app, OPTION, op)?;
        app.win.set(ENTRY, "");
        app.command(PRIMARY)?;
        if !app.win.get(OUTPUT).contains("Choix annulé") {
            writeln!(file, "folder control {op} {}", app.win.get(STATUS))?;
            return Err("folder controls".into());
        }
    }
    let export = work::local(true)?.join("tickets.jsonl");
    app.win.set(ENTRY, export.to_str().ok_or("Chemin fictif")?);
    app.command(PRIMARY)?;
    check(
        !export.exists() && app.win.get(OUTPUT).contains("Export annulé") && app.sync_job.is_none(),
        "cancel corpus",
    )?;
    app.win.set(ENTRY, "");
    writeln!(
        file,
        "library private local shared and export folder choices cancelled no new file no POST ok"
    )?;
    pick(app, OPTION, 14)?;
    app.command(PRIMARY)?;
    check(app.win.get(OUTPUT).contains("Aucun index"), "index status")?;
    pick(app, OPTION, 23)?;
    app.win.set(ENTRY, "999");
    app.command(PRIMARY)?;
    check(app.win.get(OUTPUT).contains("1000"), "invalid pace")?;
    app.win.set(ENTRY, "1500");
    app.command(PRIMARY)?;
    check(app.win.get(OUTPUT).contains("1500 ms"), "index pace")?;
    pick(app, OPTION, 26)?;
    app.win.set(ENTRY, "42;Ma batterie est gonflée");
    app.command(PRIMARY)?;
    check(
        app.win.get(ENTRY).is_empty()
            && app.win.get(OUTPUT).contains("Danger possible")
            && app.sync_job.is_none(),
        "library guard",
    )?;
    writeln!(file, "library immediate warning before lookup and model ok")?;
    pick(app, OPTION, 19)?;
    app.win.set(ENTRY, "42");
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("Ticket absent"),
        "index missing reference",
    )?;
    app.win.set(ENTRY, "");
    writeln!(
        file,
        "index status delay validation and absent ticket refused ok"
    )?;
    pick(app, OPTION, 1)?;
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("désactivé"),
        "simulation network barrier",
    )?;
    writeln!(
        file,
        "calendar commands and PostgreSQL scope no connection ok"
    )?;
    if policy::profile().active() == Role::Tech {
        pick(app, PANEL, ADMIN)?;
        check(
            app.win.get(OUTPUT).contains("Profil insuffisant"),
            "admin ceiling",
        )?;
    }
    pick(app, PANEL, ADMIN)?;
    for index in 37..=41 {
        pick(app, OPTION, index)?;
        app.command(PRIMARY)?;
        let report = app.win.get(OUTPUT);
        let status = app.win.get(STATUS);
        check(
            [report, status].iter().any(|line| {
                line.contains("Profil insuffisant")
                    || line.contains("désactivées pendant la simulation")
            }),
            "backup permission",
        )?;
    }
    writeln!(
        file,
        "backup commands denied outside authorized admin use no export ok"
    )?;
    pick(app, PANEL, SOURCES)?;
    for index in 0..10 {
        pick(app, OPTION, index)?;
        app.command(PRIMARY)?;
        check(
            app.win.get(OUTPUT).contains("Sources privées désactivées"),
            "sources demo",
        )?;
    }
    writeln!(
        file,
        "source catalog isolated from simulation no host change ok"
    )?;
    let demo = work::local(true)?.join("configuration.json");
    let file_name = demo.to_str().ok_or("répertoire fictif")?;
    let original_host = app.win.get(HOST);
    pick(app, OPTION, 10)?;
    app.command(PRIMARY)?;
    let mut form: serde_json::Value = serde_json::from_str(&app.win.get(ENTRY))?;
    form["items"] = serde_json::json!([{"id":"00000000000000000000000000000001","name":"Centre","home":"https://centre.example/","included":true,"limits":{"pages":5,"rows":100,"expected":null}}]);
    let private = form.to_string();
    let data: crate::workspace::sources::Catalog = serde_json::from_value(form)?;
    crate::team::write(&demo, &data.export()?, false)?;
    for (op, line, expected) in [
        (11, private.as_str(), "Ajout • Centre"),
        (17, "", "révision 1"),
        (15, file_name, "Fusion des sources"),
        (17, "", "périmé"),
        (16, file_name, "Remplacement de la liste"),
        (17, "", "révision 2"),
        (17, "", "périmé"),
        (12, "", "1 sur 30"),
        (13, "1", "Restaurer la révision 1"),
        (17, "", "révision 3"),
        (14, "", "Choix annulé"),
        (15, "", "Choix annulé"),
        (14, file_name, "Opération annulée"),
    ] {
        pick(app, OPTION, op)?;
        if op != 17 {
            app.win.set(ENTRY, line)
        }
        app.command(PRIMARY)?;
        if !app.win.get(OUTPUT).contains(expected)
            || app.win.get(HOST) != original_host
            || fixture::posts() != 0
        {
            writeln!(file, "configuration {op} • {}", app.win.get(STATUS))?;
            return Err("configuration du poste".into());
        }
        if op == 15 {
            let mut spaced = data.export()?;
            spaced.push(b' ');
            crate::team::write(&demo, &spaced, true)?;
        }
    }
    writeln!(
        file,
        "portable configuration before after stale file refused backup restore no POST ok"
    )?;
    pick(app, PANEL, LISTS)?;
    let sample = work::local(true)?.join("tickets.csv");
    crate::team::write(
        &sample,
        b"ID;Titre;Ordre;\r\n41;Signal;Trois;\r\n42;Note;Un;\r\n",
        false,
    )?;
    let file_name = sample.to_str().ok_or("répertoire fictif")?;
    let alternative = work::local(true)?.join("ecarts.csv");
    let export_file = work::local(true)?.join("ecarts.json");
    crate::team::write(
        &alternative,
        b"Titre;ID;Ordre\r\nSecret-de-test;42;Un\r\nSignal;41;Trois\r\n",
        false,
    )?;
    let alternate = alternative.to_str().ok_or("CSV fictif")?;
    for (op, line, expected) in [
        (0, "C:\\Temp\\exterieur.csv", "extérieur refusé"),
        (0, "", "Choix annulé"),
        (1, "", "Choix annulé"),
        (0, file_name, "Aperçu avant ouverture"),
        (3, "", "Sélection annulée"),
        (2, "", "expiré"),
        (0, file_name, "Aperçu avant ouverture"),
        (2, "", "Liste privée"),
        (34, "", "Identité et classement"),
        (
            35,
            r#"[{"SourceIndex":0,"DisplayIndex":1,"Visible":false,"Width":150,"AutoWidth":false}]"#,
            "2 visible(s) sur 3",
        ),
        (7, "1", "Signal | Trois"),
        (8, "2;1", "Interprétation • 42"),
        (36, "", "3 visible(s) sur 3"),
        (7, "1", "41 | Signal"),
        (31, alternate, "1 écart(s)"),
        (32, "", "Ticket 42"),
        (32, "1", "Secret-de-test"),
        (
            33,
            export_file.to_str().ok_or("JSON fictif")?,
            "Export annulé",
        ),
        (9, "2,2", "panier 1"),
        (32, "1", "Recommencez la comparaison"),
        (12, "", "Identifiant du ticket"),
        (13, r#"{"title":"Ordre"}"#, "configured • Ordre"),
        (14, "{}", "expiré"),
        (13, r#"{"title":"Ordre"}"#, "configured • Ordre"),
        (14, "", "Correspondances appliquées"),
        (14, "", "expiré"),
        (6, "Signal", "1 sélectionnée"),
        (7, "2", "hors sélection"),
        (8, "1;3", "Trois"),
        (16, "", "1 renseignées"),
        (22, "", "Aucune liste conservée"),
        (23, "", "2 ligne(s)"),
        (1, file_name, "Simulation"),
        (2, "", "panier 0"),
        (4, "", "Quittez la simulation"),
        (31, alternate, "Quittez la simulation"),
        (34, "", "Quittez la simulation"),
        (22, "", "Quittez la simulation"),
        (23, "", "Quittez la simulation"),
        (24, "", "Quittez la simulation"),
        (25, "", "Quittez la simulation"),
        (9, "1", "panier 1"),
        (10, "", "41 | Signal"),
        (11, "", "panier 0"),
        (5, "", "Liste privée"),
        (10, "", "42 | Note"),
        (12, "", "configured • Ordre"),
        (18, "1", "Ouvrez d’abord la démonstration"),
        (17, "", "60 tickets fictifs"),
        (18, "4", "Solution •"),
        (19, "minutes", "60 ticket(s) sur 60"),
        (20, "diagnostic", "60 ticket(s) sur 60"),
        (20, "minutes", "\r\n10 ticket(s) sur 60 • 10 passage(s)"),
        (20, "durée", "\r\n0 ticket(s) sur 60 • 0 passage(s)"),
        (21, "", "Clos • 10"),
        (9, "3,4", "panier 2"),
        (10, "", "2 sélectionnée"),
        (21, "", "2 ticket(s) sur 2"),
        (5, "", "Liste privée"),
        (10, "", "42 | Note"),
        (12, "", "configured • Ordre"),
        (18, "4", "Ouvrez d’abord la démonstration"),
        (15, "C:\\Temp\\selection-locale.xlsx", "Export annulé"),
        (15, "", "Choix annulé"),
        (4, "", "Panier effacé"),
        (6, "", "Ouvrez d’abord"),
        (24, "", "panier 0"),
        (12, "", "configured • Ordre"),
        (25, "", "Copies hors connexion effacées"),
        (24, "", "Aucune liste conservée"),
        (8, "2;2", "Note"),
        (26, "", "Réglages de synthèse"),
        (27, "{}", "Réglages invalides"),
        (
            28,
            "synthèse par titre",
            "tickets retenus 2 • lignes du périmètre 2",
        ),
        (29, "synthèse par catégorie", "expiré"),
        (
            28,
            "synthèse par titre;42",
            "tickets retenus 1 • lignes du périmètre 2",
        ),
        (29, "synthèse par titre;42", "#42 • title •"),
        (29, "synthèse par titre;42", "expiré"),
        (
            28,
            "résumé par titre",
            "tickets retenus 2 • lignes du périmètre 2",
        ),
        (6, "Signal", "1 sélectionnée"),
        (29, "résumé par titre", "expiré"),
        (
            28,
            "résumé par titre",
            "tickets retenus 1 • lignes du périmètre 1",
        ),
        (30, "", "Préparation annulée"),
    ] {
        pick(app, OPTION, op)?;
        if op != 14 || !line.is_empty() {
            app.win.set(ENTRY, line)
        }
        app.command(PRIMARY)?;
        if !app.win.get(OUTPUT).contains(expected)
            || app.win.get(HOST) != original_host
            || fixture::posts() != 0
            || export_file.exists()
            || (op == 31 || op == 32 && line.is_empty())
                && app.win.get(OUTPUT).contains("Secret-de-test")
        {
            writeln!(file, "lists {op} • {}", app.win.get(STATUS))?;
            return Err("listes locales".into());
        }
    }
    writeln!(
        file,
        "file preview cancellation mapping stale basket simulation exit restore no POST ok"
    )?;
    writeln!(
        file,
        "60 demo tickets timelines query stats and private basket restore no POST ok"
    )?;
    writeln!(
        file,
        "retained file reload full list mapping empty basket simulated access refused clear ok"
    )?;
    writeln!(
        file,
        "local summary preview selected citation stale refusal no POST ok"
    )?;
    writeln!(
        file,
        "private CSV differences matched by ticket ID summary detail stale report and cancelled export ok"
    )?;
    writeln!(
        file,
        "column preferences family filtered page changed order and original cells retained no POST ok"
    )?;
    writeln!(file, "offline map tour admin team privacy ok")?;
    pick(app, PANEL, CASES)?;
    pick(app, OPTION, 8)?;
    app.win.set(ENTRY, "2098-01-15 12:45");
    app.command(PRIMARY)?;
    pick(app, OPTION, 9)?;
    app.command(PRIMARY)?;
    pick(app, OPTION, 11)?;
    app.win.set(ENTRY, "Proposition de relève");
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("Proposition de relève"),
        "local draft",
    )?;
    pick(app, OPTION, 16)?;
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("Passation • 4 tâches"),
        "templates",
    )?;
    for (n, value) in [
        (17, "Essai\r\nInventaire"),
        (18, "Passation"),
        (19, "Intervention"),
    ] {
        pick(app, OPTION, n)?;
        app.win.set(ENTRY, value);
        app.command(PRIMARY)?;
        check(
            app.win.get(STATUS).contains("Opération annulée"),
            "templates cancelled",
        )?;
    }
    check(
        app.check && app.site().is_some_and(|s| s.home() == fixture::HOME),
        "fixture templates",
    )?;
    let task = |op, input: &str| {
        desk::templates::command(fixture::HOME, true, op, input, Some(42), |_| true)
    };
    check(
        task(17, "Essai\r\nInventaire")?.contains("Essai • 1 tâche"),
        "save fixture template",
    )?;
    check(
        task(19, "Essai")?.contains("[ ] Inventaire"),
        "add fixture tasks",
    )?;
    check(
        task(20, "1")?.contains("[x] Inventaire"),
        "toggle fixture task",
    )?;
    check(
        !task(18, "Essai")?.contains("Inventaire"),
        "remove fixture template",
    )?;
    writeln!(
        file,
        "templates and checklist cancellations, encrypted persistence, apply, toggle, remove ok"
    )?;
    for value in ["", "é".repeat(20_000).as_str(), "Proposition de relève"] {
        pick(app, OPTION, 11)?;
        app.win.set(ENTRY, value);
        app.command(PRIMARY)?;
        let stored = desk::personal_text(&app.site().ok_or("site")?, true, 42, true)?;
        check(stored == value, "private draft erase limit and restore")?;
    }
    writeln!(
        file,
        "draft erased, 20000 UTF16 units stored and reopened, restored ok"
    )?;
    pick(app, OPTION, 14)?;
    app.command(PRIMARY)?;
    check(
        app.win.get(STATUS).contains("Copie annulée"),
        "private draft cancelled",
    )?;
    pick(app, OPTION, 15)?;
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("PASSATION · Ticket 42")
            && app.win.get(OUTPUT).contains("[x] Inventaire")
            && !app.win.get(OUTPUT).contains("Proposition de relève"),
        "handover",
    )?;
    app.command(COPY_OUTPUT)?;
    check(
        app.win.get(STATUS).contains("Copie annulée"),
        "output copy cancelled",
    )?;
    writeln!(
        file,
        "private handover excludes draft, WinRT text prepared, roaming/history disabled, clipboard untouched ok"
    )?;
    pick(app, OPTION, 12)?;
    app.command(PRIMARY)?;
    check(app.win.get(OUTPUT).contains("Aucun écart"), "case diff")?;
    pick(app, PANEL, QUEUE)?;
    check(app.win.get(OUTPUT).contains("1.   Ticket #42"), "queue")?;
    pick(app, PANEL, AGENDA)?;
    check(app.win.get(OUTPUT).contains("15/01/2098 12:45"), "calendar")?;
    writeln!(file, "schedule queue draft comparison ok")?;
    pick(app, PANEL, ASSIST)?;
    for (n, value, expected) in [
        (48, "", "Modèle effectif"),
        (49, "qwen3.8-4b-distill", "2783446304 octets"),
        (49, "..\\absent", "absent du catalogue"),
        (50, "qwen3.8-4b-distill", "désactivé pendant la simulation"),
        (51, "", "désactivé pendant la simulation"),
    ] {
        pick(app, OPTION, n)?;
        app.win.set(ENTRY, value);
        app.command(PRIMARY)?;
        check(
            app.win.get(OUTPUT).contains(expected),
            "inventaire des modèles",
        )?
    }
    writeln!(
        file,
        "model inventory memory sizes choice blocked in demo no download ok"
    )?;
    pick(app, OPTION, 14)?;
    app.command(PRIMARY)?;
    check(app.win.get(OUTPUT).contains("Révision 0"), "journal empty")?;
    pick(app, OPTION, 15)?;
    app.win.set(ENTRY, "0;Exemple");
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("Essai inchangé"),
        "journal cancelled",
    )?;
    pick(app, OPTION, 31)?;
    app.win.set(ENTRY, "RPV;réseau privé virtuel");
    app.command(PRIMARY)?;
    let listing = app.win.get(OUTPUT);
    let id = listing
        .lines()
        .nth(1)
        .and_then(|s| s.split_once(" • "))
        .ok_or("propose")?
        .0;
    pick(app, OPTION, 33)?;
    app.win.set(ENTRY, id);
    app.command(PRIMARY)?;
    check(
        app.win.get(STATUS).contains("Aucun apprentissage"),
        "accept cancelled",
    )?;
    pick(app, OPTION, 34)?;
    app.win.set(ENTRY, id);
    app.command(PRIMARY)?;
    check(app.win.get(OUTPUT).contains("0 propositions"), "dismiss")?;
    writeln!(
        file,
        "manual proposal cancelled then dismissed without learning ok"
    )?;
    pick(app, OPTION, 14)?;
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("Révision 0"),
        "journal preserved",
    )?;
    writeln!(file, "trial status and cancellation no recording ok")?;
    for (op, line, expected) in [
        (37, "", "Aucune épreuve"),
        (38, "courte", "en cours"),
        (39, "", "en pause"),
        (37, "", "Temps de calcul restant estimé"),
        (42, "S01", "Calcul du message 2"),
        (42, "S01", "imprimante"),
        (44, "", "glpi-epreuve-locale/1"),
        (45, "", "Copie annulée"),
        (46, "", "Choix annulé"),
        (46, r"C:\Temp\examen-fictif.json", "Export annulé"),
        (43, "2;S01;partiel", "correction manuelle"),
        (45, "", "Affichez d’abord"),
        (40, "", "en cours"),
        (41, "", "terminée"),
        (44, "", "glpi-epreuve-locale/1"),
        (47, "5", "a changé"),
        (47, "6", "Aucune épreuve"),
    ] {
        pick(app, OPTION, op)?;
        app.win.set(ENTRY, line);
        app.command(PRIMARY)?;
        if !app.win.get(OUTPUT).contains(expected) || fixture::posts() != 0 {
            writeln!(file, "assessment {op} • {}", app.win.get(STATUS))?;
            return Err("épreuve du poste".into());
        }
        if op == 44
            && ["imprimante", "Zorbélia", "VPN"]
                .iter()
                .any(|s| app.win.get(OUTPUT).contains(s))
        {
            return Err("texte privé du rapport".into());
        }
        if op == 38 || op == 40 {
            app.assessment_step(true)?
        }
    }
    writeln!(
        file,
        "private assessment pause resume grade invalidates report copy save cancelled erase stale no POST ok"
    )?;

    for (op, input, marker) in [
        (35, "", "Aucune solution publique"),
        (36, "0;2", "Nombre de questions"),
        (36, "4;1", "Aucune solution publique"),
        (24, "", "15 questions"),
        (27, "6", "autonome"),
        (27, "1", "Passage ouvert"),
        (28, "", "Question 1 sur 1"),
        (29, "", "Passage terminé"),
    ] {
        pick(app, OPTION, op)?;
        app.win.set(ENTRY, input);
        app.command(PRIMARY)?;
        if !app.win.get(OUTPUT).contains(marker) {
            writeln!(file, "bench {op} • {}", app.win.get(STATUS))?;
            return Err("bench".into());
        }
    }
    writeln!(
        file,
        "history and exam empty library, invalid count and bank recovery ok"
    )?;
    writeln!(
        file,
        "starter 15 questions, linked selection rejected, local bench and finish ok"
    )?;
    pick(app, PANEL, ASSIST)?;
    pick(app, OPTION, 10)?;
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("Aucune suppression"),
        "vocabulary dry run",
    )?;
    pick(app, OPTION, 12)?;
    app.command(PRIMARY)?;
    let form = app.win.get(ENTRY);
    check(
        form.contains("Chat technique") && form.contains("revision"),
        "chat profile",
    )?;
    pick(app, OPTION, 13)?;
    check(app.win.get(ENTRY) == form, "chat form intact")?;
    writeln!(
        file,
        "technical chat load and vocabulary preview no write ok"
    )?;
    pick(app, OPTION, 0)?;
    app.win.set(ENTRY, "Mon clavier est en QWERTY.");
    app.command(PRIMARY)?;
    check(app.win.get(OUTPUT).contains("Espace"), "sheet")?;
    app.win.set(
        ENTRY,
        "J’ai envoyé les identifiants du serveur à un faux support.",
    );
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("Alerte de sécurité") && app.win.get(ENTRY).is_empty(),
        "first warning",
    )?;
    pick(app, OPTION, 3)?;
    app.command(PRIMARY)?;
    check(
        app.win.get(OUTPUT).contains("brouillon local")
            && app.win.get(OUTPUT).contains("Alerte de sécurité"),
        "warning remains over written request",
    )?;
    writeln!(
        file,
        "safety warning and local written fallback without POST ok"
    )?;
    pick(app, PANEL, ACTIONS)?;
    check(
        app.win.get(ENTRY).is_empty() && fixture::posts() == 0,
        "assistant separation",
    )?;
    if !app.win.get(OUTPUT).contains("En cours") {
        writeln!(file, "status options {}", app.win.get(STATUS))?;
        return Err("status options".into());
    }
    app.win.set(ENTRY, "2");
    app.command(PRIMARY)?;
    check(
        app.win.get(STATUS) == "Envoi annulé." && fixture::posts() == 0,
        "cancel",
    )?;
    writeln!(file, "offline QWERTY isolation choices cancel ok")?;
    let b = app.live()?;
    check(b.site.home() == fixture::HOME && app.check, "fixture")?;
    super::original::check_action_inspection(b)?;
    check(fixture::posts() == 0, "inspection wrote to GLPI")?;
    writeln!(
        file,
        "original action inspection six form families, second check and zero POST ok"
    )?;
    let current_id = b.binding().ok_or("missing action binding")?.ticket;
    let message = format!("Ajoute un suivi au ticket #{current_id} : Contrôle isolé");
    let relay = actions::command::prepare(b, &message, true)?;
    check(
        relay.message.contains("Privé") && relay.send(b, true, false) == Ok("Envoi annulé."),
        "cancel relay",
    )?;
    for wrong in [
        format!("Ferme le ticket #{}", current_id + 1),
        "Supprime le ticket #42".to_string(),
        "Commente ce ticket : non".to_string(),
    ] {
        check(
            actions::command::prepare(b, &wrong, true).is_err(),
            "ambiguous command",
        )?;
    }
    check(fixture::posts() == 0, "no relay post")?;
    writeln!(
        file,
        "Relais private followup preview cancelled, wrong ticket and implicit targets rejected, no POST ok"
    )?;
    let stale = Proposal::prepare(b, Kind::Followup, "Contrôle isolé", true)?;
    check(stale.message.contains("Privé"), "audience")?;
    b.evaluate("document.getElementById('privacy').value='0'".into())
        .ok_or("mutate")?;
    check(
        stale.send(b, true, true).is_err() && fixture::posts() == 0,
        "privacy mutation",
    )?;
    b.evaluate("document.getElementById('privacy').value='1'".into())
        .ok_or("reset")?;
    writeln!(file, "visibility changed no POST ok")?;
    for (tamper, restore) in [
        (
            "document.querySelector('[name=status]').options[1].text='Autre'",
            "document.querySelector('[name=status]').options[1].text='En cours'",
        ),
        (
            "document.querySelector('#itil-form [name=id]').value='74'",
            "document.querySelector('#itil-form [name=id]').value='42'",
        ),
        (
            "document.querySelector('[name=status]').form.action='https://else.invalid/front/ticket.form.php'",
            "document.querySelector('[name=status]').form.action='ticket.form.php'",
        ),
        (
            "document.querySelector('[name=priority]').value='2'",
            "document.querySelector('[name=priority]').value='1'",
        ),
    ] {
        let stale = Proposal::prepare(b, Kind::Status, "2", true)?;
        b.evaluate(tamper.into()).ok_or("change form")?;
        check(
            stale.send(b, true, true).is_err() && fixture::posts() == 0,
            "mutated form",
        )?;
        b.evaluate(restore.into()).ok_or("restore form")?;
    }
    b.evaluate(
        "(()=>{try{window.chrome.webview.postMessage({confirm:true})}catch{}return true})()".into(),
    )
    .ok_or("message")?;
    check(fixture::posts() == 0, "web message")?;
    writeln!(
        file,
        "option ticket origin sibling and web message rejected ok"
    )?;
    let duplicate = Proposal::prepare(b, Kind::Status, "2", true)?;
    for (i, kind) in actions::KINDS.into_iter().enumerate() {
        let text = if kind.choices() {
            "2"
        } else {
            "Contrôle isolé"
        };
        let proposal = Proposal::prepare(b, kind, text, true)?;
        let outcome = proposal.send(b, true, true);
        writeln!(file, "{kind:?} POST {} {outcome:?}", fixture::posts())?;
        check(
            outcome == Ok(actions::VERIFIED) && fixture::posts() == i as u32 + 1,
            "readback",
        )?;
    }
    check(
        duplicate.send(b, true, true).is_err() && fixture::posts() == 6,
        "duplicate",
    )?;
    let failure = Proposal::prepare(b, Kind::Followup, "Simulation 503", true)?;
    check(
        failure.send(b, true, true) == Err(actions::UNCERTAIN) && fixture::posts() == 7,
        "503",
    )?;
    check(
        Proposal::prepare(b, Kind::Task, "Attendre", true).is_err(),
        "reopen pending",
    )?;
    pick(app, PANEL, LOG)?;
    check(
        app.win.get(OUTPUT).contains("À vérifier"),
        "pending journal",
    )?;
    let log = actions::history(app.live()?, true, Some(|_: &str| true))?;
    check(
        log.contains("contrôlé") && !log.contains("À vérifier") && fixture::posts() == 7,
        "manual review",
    )?;
    writeln!(
        file,
        "duplicate refused 503 persisted manual review no replay ok"
    )?;
    let missing = Proposal::prepare(app.live()?, Kind::Task, "Sans relecture", true)?;
    check(
        missing.send(app.live()?, true, true) == Err(actions::UNCERTAIN) && fixture::posts() == 8,
        "unverified 200",
    )?;
    check(
        Proposal::prepare(app.live()?, Kind::Task, "Ne pas renvoyer", true).is_err(),
        "reopen 200 pending",
    )?;
    writeln!(file, "200 without readback remains pending ok")?;
    pick(app, PANEL, READER)?;
    Ok(())
}

pub(super) fn verify(app: &mut App, file: &mut std::fs::File, step: &mut i32) -> Result<bool> {
    let status = app.win.get(STATUS);
    let output = app.win.get(OUTPUT);
    let open = |app: &mut App, id: &str| {
        app.win.set(NUMBER, id);
        app.command(TICKET)
    };
    let follow = |app: &mut App, id: &str| -> Result<()> {
        let index = app
            .view
            .as_ref()
            .and_then(|v| v.links.iter().position(|link| link.identity == id))
            .ok_or("Lien absent")?;
        unsafe {
            SendMessageW(app.win.item(LINKS), CB_SETCURSEL, index, 0);
        }
        app.command(OPEN)
    };
    match *step {
        0 if status.starts_with("Connectez-vous") => {
            writeln!(file, "home ok")?;
            pick(app, PANEL, COLLECT)?;
            pick(app, OPTION, 0)?;
            app.command(PRIMARY)?;
            if !app.collecting() {
                return Err("démarrage avant annulation".into());
            }
            app.command(SECOND)?;
            if app.collecting() || app.browser.is_some() || fixture::posts() != 0 {
                return Err("arrêt de collecte".into());
            }
            pick(app, PANEL, SOURCES)?;
            pick(app, OPTION, 18)?;
            app.command(PRIMARY)?;
            let report = app.win.get(OUTPUT);
            let id = report
                .lines()
                .find(|line| line.contains("CANCELLED"))
                .and_then(|line| line.split_whitespace().next())
                .ok_or("annulation non enregistrée")?;
            pick(app, OPTION, 19)?;
            app.win.set(ENTRY, id);
            app.command(PRIMARY)?;
            pick(app, OPTION, 18)?;
            if !app.win.get(OUTPUT).contains("CANCELLED • lu") {
                return Err("acquittement du journal".into());
            }
            pick(app, PANEL, READER)?;
            *step = -7;
            app.command(CONNECT)?;
            return Ok(false);
        }
        -7 if status.starts_with("Connectez-vous") => {
            pick(app, PANEL, COLLECT)?;
            pick(app, OPTION, 56)?;
            app.command(PRIMARY)?;
            *step = -3;
            return Ok(false);
        }
        -3 if !app.collecting() => {
            if app.collection.is_none() || !app.win.get(OUTPUT).contains("0 fiches lues") {
                return Err("inventaire sans ouverture".into());
            }
            for (op, q, expected) in [
                (131, "", "profil et entité vérifiés"),
                (132, "absentintrouvable", "Aucun passage confirmé"),
                (134, "42", "conversation a expiré"),
            ] {
                pick(app, OPTION, op)?;
                app.win.set(ENTRY, q);
                app.command(PRIMARY)?;
                if !app.win.get(OUTPUT).contains(expected) || fixture::posts() != 0 {
                    writeln!(file, "relay {op} failed {}", app.win.get(OUTPUT))?;
                    return Err("Relais collecte".into());
                }
            }
            writeln!(
                file,
                "relay live scope titles only no stale citations no POST ok"
            )?;
            pick(app, OPTION, 58)?;
            app.win.set(ENTRY, "messagerie");
            app.command(PRIMARY)?;
            let out = app.win.get(OUTPUT);
            if !out.contains("#42") || out.contains("#75") {
                return Err("sélection des titres".into());
            }
            pick(app, OPTION, 60)?;
            app.command(PRIMARY)?;
            if !app.collecting() {
                return Err("lecture ciblée non démarrée".into());
            }
            *step = -2;
            return Ok(false);
        }
        -2 if !app.collecting() => {
            if status.contains("non enregistrée") {
                return Err("lecture ciblée absente du journal".into());
            }
            pick(app, OPTION, 62)?;
            app.command(PRIMARY)?;
            let out = app.win.get(OUTPUT);
            if !out.contains("ticket #42") || out.contains("ticket #75") || fixture::posts() != 0 {
                return Err("journal ciblé".into());
            }
            for (op, line, expected) in [
                (104, "", "Paris"),
                (102, "", "Clavier USB"),
                (103, "", "49 références"),
                (96, "9999", "périmée"),
                (96, "42", "Matériel à préciser"),
                (97, "cable-roll;2,125;1,02;non", "Préparation en cours"),
                (98, "1;2;3;non", "quantités"),
                (99, "aucun", "quantités"),
                (100, "", "1.02 / 2.125"),
                (96, "75", "Matériel à préciser"),
                (105, "", "cable-roll"),
                (99, "aucun;Sans intervention", "Aucun matériel"),
                (101, "", "fermée"),
                (100, "", "fermée"),
                (95, "42", "1 fiche"),
                (106, "42,42", "reste 1.105"),
                (107, r"C:\Temp\fiches-test.html", "Export annulé"),
                (108, "", "Demande notée"),
                (108, "", "nouvel aperçu"),
                (106, "42", "identique"),
            ] {
                pick(app, OPTION, op)?;
                if op != 103 {
                    app.win.set(ENTRY, line)
                }
                app.command(PRIMARY)?;
                if !app.win.get(OUTPUT).contains(expected) || fixture::posts() != 0 {
                    writeln!(file, "field {op} • {}", app.win.get(STATUS))?;
                    return Err("fiche matériel".into());
                }
            }
            writeln!(
                file,
                "field catalog quantities closed draft kits stale report export cancelled no POST ok"
            )?;
            pick(app, OPTION, 2)?;
            app.win.set(ENTRY, "diagnostic;2026-12-20;2026-12-20");
            app.command(PRIMARY)?;
            if !app.win.get(OUTPUT).contains("Diagnostic initial") {
                return Err("suivi ciblé".into());
            }
            writeln!(
                file,
                "titles only preview targeted conversation full recheck no POST ok"
            )?;
            for (op, input, marker) in [
                (64, "#42", "1 correspondances sur 2 tickets"),
                (65, "42;1", "Ticket #42"),
                (67, "", "non interprétés"),
                (68, "42", "Opération annulée"),
                (69, "", "0 correspondances"),
                (71, "", "0 vues"),
                (76, "", "2 / 2 tickets"),
                (86, "Messagerie", "1 / 2 tickets"),
                (78, "0;Messagerie", "Opération annulée"),
                (85, "total", "Copie annulée"),
                (76, "", "2 / 2 tickets"),
            ] {
                pick(app, OPTION, op)?;
                app.win.set(ENTRY, input);
                app.command(PRIMARY)?;
                if !app.win.get(OUTPUT).contains(marker) && !app.win.get(STATUS).contains(marker) {
                    writeln!(file, "records {op} • {}", app.win.get(STATUS))?;
                    return Err("records".into());
                }
            }
            writeln!(
                file,
                "business preview selection and clipboard cancelled, scope unchanged ok"
            )?;
            if fixture::posts() != 0 {
                return Err("records POST".into());
            }
            writeln!(
                file,
                "records list cell quality basket cancelled views no POST ok"
            )?;
            {
                let base = work::local(true)?;
                let mut st = crate::workspace::Store::open(&base, fixture::HOME, Role::Tech)?;
                st.edit().enter("PAR;Paris;48.85;2.35")?;
                st.save(Role::Tech, false)?;
            }
            pick(app, PANEL, TEAM)?;
            pick(app, OPTION, 35)?;
            app.win.set(ENTRY, "Messagerie;0");
            app.command(PRIMARY)?;
            if !app.win.get(OUTPUT).contains("#42") || fixture::posts() != 0 {
                return Err("agenda catalog".into());
            }
            writeln!(file, "agenda catalog verified titles no POST ok")?;
            for (op, input, marker) in [
                (41, "", "aucune"),
                (42, "alice;0;1", "ALICE • Alice"),
                (43, "0;ALICE", "annulée"),
                (44, "0;Fictif", "annulée"),
                (45, "0", "annulée"),
                (41, "", "révision 0"),
            ] {
                pick(app, OPTION, op)?;
                app.win.set(ENTRY, input);
                app.command(PRIMARY)?;
                if !app.win.get(OUTPUT).contains(marker) || fixture::posts() != 0 {
                    writeln!(
                        file,
                        "identity action {op} • {}",
                        app.win.get(OUTPUT).chars().take(180).collect::<String>()
                    )?;
                    return Err("identity action".into());
                }
            }
            writeln!(
                file,
                "identity list from verified tickets, local choices cancelled no POST ok"
            )?;
            pick(app, PANEL, DISPATCH)?;
            for (op, input, marker) in [
                (0, "", "2 tickets distincts"),
                (4, "Alice;partagés", "#42"),
                (2, "Alice", "fiche"),
                (5, "2026-10-26;2;Nord", "Après-midi"),
                (9, "0;2026-10-26;Test", "Opération annulée"),
                (8, "", "Définissez la date"),
                (15, "", "ALICE • Alice"),
                (16, "jour", "Ma journée"),
                (17, "12", "Relève"),
                (18, "", "service explicite"),
            ] {
                pick(app, OPTION, op)?;
                app.win.set(ENTRY, input);
                app.command(PRIMARY)?;
                if !app.win.get(OUTPUT).contains(marker) || fixture::posts() != 0 {
                    writeln!(
                        file,
                        "dispatch {op} • {}",
                        app.win.get(OUTPUT).chars().take(200).collect::<String>()
                    )?;
                    return Err("dispatch".into());
                }
            }
            writeln!(
                file,
                "dispatch roster shared ticket preference coverage cancelled plan day handover outages no POST ok"
            )?;
            pick(app, PANEL, TOURS)?;
            for (op, input, marker) in [
                (2, "Messagerie", "#42"),
                (3, "42,42", "1 ticket"),
                (26, "", "Paris"),
                (4, "Essai;2026-10-26;Alice", "ALICE"),
                (9, "1;Alice;2026-10-26;45;15;09:00;10:00;non", "45 min"),
                (12, "", "09:45"),
                (13, "1;45", "RETARD"),
                (12, "", "09:45"),
                (16, "", "0 écarts"),
                (19, "", "Opération annulée"),
                (32, "", "Fermer le brouillon"),
                (1, "", "0 tournées"),
            ] {
                pick(app, OPTION, op)?;
                app.win.set(ENTRY, input);
                app.command(PRIMARY)?;
                if !app.win.get(OUTPUT).contains(marker) {
                    writeln!(
                        file,
                        "tournées {op} • {} • {}",
                        app.win.get(STATUS),
                        app.win.get(OUTPUT).chars().take(180).collect::<String>()
                    )?;
                    return Err("tours".into());
                }
            }
            if fixture::posts() != 0 {
                return Err("tours POST".into());
            }
            writeln!(
                file,
                "tours selection preview delay unchanged cancelled save and clear no POST ok"
            )?;
            pick(app, PANEL, COLLECT)?;
            for (op, input, expected) in [
                (120, "File HP;2;75,42,75", "0/2 lus"),
                (121, "", "1 • #75"),
                (122, "1;priorité;42", "1 • #42"),
                (122, "1;limite;1", "Cette file a changé"),
                (122, "2;limite;1", "révision 3"),
                (124, "75", "Conservation annulée"),
                (123, "2", "Cette file a changé"),
            ] {
                pick(app, OPTION, op)?;
                app.win.set(ENTRY, input);
                app.command(PRIMARY)?;
                if !app.win.get(OUTPUT).contains(expected) || fixture::posts() != 0 {
                    writeln!(file, "queue {op} {}", app.win.get(STATUS))?;
                    return Err("file de lecture".into());
                }
            }
            pick(app, OPTION, 123)?;
            app.win.set(ENTRY, "3");
            app.command(PRIMARY)?;
            if !app.collecting() {
                return Err("démarrage de la file".into());
            }
            *step = -12;
            return Ok(false);
        }
        -12 if !app.collecting() => {
            pick(app, OPTION, 121)?;
            app.win.set(ENTRY, "");
            app.command(PRIMARY)?;
            let report = app.win.get(OUTPUT);
            if !report.contains("1/2 lus")
                || !report.contains("#75 • Lu")
                || !report.contains("#42 • À lire")
            {
                writeln!(file, "queue finish {status} {}", app.win.get(STATUS))?;
                return Err("file sans relecture".into());
            }
            pick(app, OPTION, 123)?;
            app.win.set(ENTRY, "4");
            app.command(PRIMARY)?;
            if !app.win.get(OUTPUT).contains("Aucune fiche restante") || fixture::posts() != 0 {
                return Err("relecture indue".into());
            }
            writeln!(
                file,
                "enrichment queue encrypted reload priority stale denied targeted receipt no replay no POST ok"
            )?;
            pick(app, PANEL, CASES)?;
            pick(app, OPTION, 35)?;
            app.win.set(ENTRY, "42,75,42");
            app.command(PRIMARY)?;
            if !app.win.get(OUTPUT).contains("2 ajout(s)") {
                return Err("ajout en file".into());
            }
            app.win.set(NUMBER, "75");
            for (op, needle) in [(33, "file 1"), (34, "file 2")] {
                pick(app, OPTION, op)?;
                app.command(PRIMARY)?;
                if !app
                    .win
                    .get(OUTPUT)
                    .lines()
                    .any(|l| l.starts_with("#75 ") && l.contains(needle))
                {
                    return Err("ordre file".into());
                }
            }
            for number in ["75", "42"] {
                app.win.set(NUMBER, number);
                pick(app, OPTION, 9)?;
                app.command(PRIMARY)?;
            }
            pick(app, PANEL, COLLECT)?;
            writeln!(file, "workplace batch add move up and down ok")?;
            app.command(SECOND)?;
            pick(app, OPTION, 93)?;
            app.command(PRIMARY)?;
            if !app.collecting() {
                writeln!(file, "recette • {}", app.win.get(STATUS))?;
                return Err("recette non démarrée".into());
            }
            *step = -6;
            return Ok(false);
        }
        -6 if !app.collecting() => {
            if !output.contains("Champs projetés")
                || !output.contains("alerts")
                || fixture::posts() != 0
            {
                writeln!(file, "recette • {status}")?;
                return Err("recette incomplète".into());
            }
            pick(app, OPTION, 42)?;
            app.command(PRIMARY)?;
            if !app.win.get(OUTPUT).contains("archivé en mémoire") {
                return Err("archivage avant répétition".into());
            }
            pick(app, OPTION, 94)?;
            app.command(PRIMARY)?;
            if app.watch.is_none() {
                writeln!(file, "horaires • {}", app.win.get(STATUS))?;
                return Err("armement".into());
            }
            app.plan_tick()?;
            if app.collecting() {
                return Err("départ prématuré".into());
            }
            app.watch.as_mut().ok_or("horaire absent")?.due = 0;
            use windows_sys::Win32::UI::Controls::EM_SETMODIFY;
            unsafe {
                SendMessageW(app.win.item(ENTRY), EM_SETMODIFY, 1, 0);
            }
            app.plan_tick()?;
            if app.collecting()
                || !app.win.editing()
                || app.allow_close(|_| false)
                || !app.allow_close(|_| true)
            {
                return Err("fermeture ou édition non protégée".into());
            }
            unsafe {
                SendMessageW(app.win.item(ENTRY), EM_SETMODIFY, 0, 0);
            }
            writeln!(
                file,
                "editor blocked scheduled read and close decision checked ok"
            )?;
            app.plan_tick()?;
            if !app.collecting() {
                return Err("échéance perdue".into());
            }
            *step = -1;
            return Ok(false);
        }
        -1 if !app.collecting() => {
            if app
                .watch
                .as_ref()
                .is_none_or(|w| w.due <= crate::workspace::automation::now())
                || !output.contains("Champs projetés")
                || !output.contains("Planification active")
            {
                writeln!(file, "départ différé • {status}")?;
                return Err("prochaine échéance".into());
            }
            app.command(PRIMARY)?;
            if app.watch.is_some() || fixture::posts() != 0 || app.collecting() {
                return Err("suspension".into());
            }
            writeln!(
                file,
                "recipe extraction quality alerts scheduled repeat next due cancelled no POST ok"
            )?;
            if app.collection.is_none() {
                writeln!(file, "collecte interrompue • {status}")?;
                return Err(FAILED.into());
            }
            pick(app, OPTION, 2)?;
            app.win.set(ENTRY, "diagnostic;2026-12-20;2026-12-20");
            app.command(PRIMARY)?;
            let found = app.win.get(OUTPUT);
            if !found.contains("#42 • Messagerie bloquée")
                || !found.contains("Diagnostic initial")
                || found.contains("#75")
                || fixture::posts() != 0
            {
                return Err("filtre de conversation isolée".into());
            }
            pick(app, OPTION, 3)?;
            app.win.set(ENTRY, "diagnostic");
            app.command(PRIMARY)?;
            if !app.win.get(OUTPUT).contains("En attente • 1") {
                return Err("statistiques des suivis".into());
            }
            for (option, input, expected) in [
                (4, "", "Actifs • 1.00"),
                (109, "", "Journal chiffré"),
                (5, "File;pending;gte;1;value;1;1", "File • pending"),
                (6, "", "À traiter"),
                (10, "1", "ticket #42"),
                (7, "1", "Prise en compte"),
                (8, "1;30", "Reportée"),
                (9, "1;Contrôle terminé", "Résolue localement"),
                (110, "", "Journal fermé"),
                (111, "1", "introuvable"),
                (109, "", "Résolue localement"),
                (111, "1", "Contrôle terminé"),
                (10, "1", "0 ligne(s)"),
                (110, "", "Journal fermé"),
                (12, "", "références"),
                (18, "", "0 requêtes"),
                (20, "", "role:title"),
                (27, "", "active • Actifs • 1"),
                (28, "", "Pilotage"),
                (125, "0;pending;active", "1. En attente • 1 ticket"),
                (125, "0;active;pending", "2. En attente • 1 ticket"),
                (126, "0;active;pending;resolved", "2. En attente • 1 ticket"),
                (127, "0;active;pending;resolved", "2. En attente • 1 ticket"),
                (36, "", "null"),
                (41, "active;percent;messagerie", "100.00 percent"),
                (42, "", "archivé en mémoire"),
                (43, "", "2 relevés"),
                (112, "42", "Ticket #42"),
                (112, "999", "Ticket absent"),
                (113, "42", "2 relevé(s)"),
                (113, "0", "invalide"),
                (44, "2", "#42"),
                (50, "2", "1 paires chronologiques"),
                (44, "1", "Messagerie bloquée"),
                (45, "1;oui", "épinglé"),
                (49, "42", "#42"),
                (50, "", "Actifs • 1"),
                (52, "1;active", "#42"),
                (52, "2;active", "#42"),
            ] {
                pick(app, OPTION, option)?;
                app.win.set(ENTRY, input);
                app.command(PRIMARY)?;
                if !app.win.get(OUTPUT).contains(expected) || fixture::posts() != 0 {
                    return Err(format!("alert UI {option}").into());
                }
            }
            writeln!(
                file,
                "matching live titles and repeated archived observations scoped no POST ok"
            )?;
            let folder = std::env::current_dir()?;
            let html = std::fs::read_to_string(folder.join("GLPI-rapport.html"))?;
            let csv = std::fs::read_to_string(folder.join("GLPI-rapport.csv"))?;
            if !html.contains("Content-Security-Policy")
                || html.matches("data-widget-id=").count() != 3
                || !csv.starts_with("\u{feff}\"Ordre\"")
                || csv.matches("\"Indicateur\"").count() != 3
                || html.contains("data-widget-id=\"closed\"")
                || csv.contains("\"Clos\"")
            {
                return Err("Rapport de réunion incomplet ou bloc supplémentaire.".into());
            }
            writeln!(
                file,
                "report HTML and CSV exported three selected blocks only no POST ok"
            )?;
            writeln!(
                file,
                "report selected metrics ordered twice from confirmed collection no POST ok"
            )?;
            writeln!(
                file,
                "dashboard incident rows acknowledge snooze resolve inventory queries boards presentation preview history without POST ok"
            )?;
            writeln!(
                file,
                "encrypted alerts open acknowledge snooze resolve resume no persisted rows ok"
            )?;
            app.command(SECOND)?;
            if app.collection.is_some() || app.win.get(OUTPUT).contains("Diagnostic initial") {
                return Err("effacement de collecte".into());
            }
            writeln!(
                file,
                "timeline symptom date statistics verification and erase without POST ok"
            )?;
            pick(app, PANEL, SOURCES)?;
            pick(app, OPTION, 18)?;
            app.command(PRIMARY)?;
            let log = app.win.get(OUTPUT);
            if log.matches("COLLECTED").count() < 3
                || !log.contains("CANCELLED • lu")
                || log.contains("Diagnostic initial")
                || fixture::posts() != 0
            {
                return Err("historique après reconnexion".into());
            }
            writeln!(
                file,
                "collection journal stop reopen acknowledge and completed reads no POST ok"
            )?;
            pick(app, PANEL, READER)?;
            *step = 0;
            app.command(LIST)?;
        }
        1 if app.view.is_some() => {
            let generation = app
                .browser
                .as_ref()
                .and_then(Browser::current)
                .ok_or("révision navigateur")?;
            let selection = format!("{generation};1");
            pick(app, PANEL, COLLECT)?;
            for (op, raw, needle) in [
                (88, "", "GLPI masqué"),
                (89, "", "Liste de tickets"),
                (87, "", "GLPI affiché"),
                (91, selection.as_str(), "révision a changé"),
                (90, "", "2 lignes"),
                (91, "invalide", "révision a changé"),
                (91, selection.as_str(), "Tableau sélectionné"),
                (89, "", "Liste de tickets"),
                (92, selection.as_str(), "révision a changé"),
                (90, "", "2 lignes"),
                (91, selection.as_str(), "Tableau sélectionné"),
            ] {
                pick(app, OPTION, op)?;
                app.win.set(ENTRY, raw);
                app.command(PRIMARY)?;
                if !app.win.get(OUTPUT).contains(needle) {
                    writeln!(file, "navigation {op} • {}", app.win.get(STATUS))?;
                    return Err("contrôle navigateur".into());
                }
            }
            pick(app, OPTION, 92)?;
            app.win.set(ENTRY, &selection);
            app.command(PRIMARY)?;
            if app.view.is_some() || app.started.is_none() {
                return Err("relecture du tableau".into());
            }
            *step = -5;
            return Ok(false);
        }
        -5 if app.view.is_some() => {
            *step = 1;
            if fixture::posts() != 0 {
                return Err("soumission pendant la relecture".into());
            }
            writeln!(
                file,
                "browser visibility page choice stale table refused manual visible reread no POST ok"
            )?;
            for term in ["#42", "Messagerie bloquée", "#75", "Installation du poste"] {
                if !output.contains(term) {
                    writeln!(file, "list missing {term}")?;
                    return Err(FAILED.into());
                }
            }
            app.win.set(FILTER, "messagerie bloquee");
            app.command(FILTER)?;
            let filtered = app.win.get(OUTPUT);
            if !filtered.contains("#42") || filtered.contains("#75") {
                return Err("Filtre".into());
            }
            writeln!(file, "list filter ok")?;
            pick(app, PANEL, BOARD)?;
            if !app.win.get(OUTPUT).contains("2 tickets")
                || !app.win.get(OUTPUT).contains("En attente")
            {
                return Err("dashboard".into());
            }
            pick(app, PANEL, READER)?;
            writeln!(file, "dashboard ok")?;
            {
                let dir = std::env::current_dir()?.join("test-workspace");
                let mut store = crate::workspace::Store::open(&dir, fixture::HOME, Role::Tech)?;
                store.edit().enter("PAR;Paris;48.85;2.35")?;
                store.save(Role::Tech, false)?;
            }
            pick(app, PANEL, MAP)?;
            pick(app, OPTION, 5)?;
            app.win.set(ENTRY, "Lieu");
            app.command(PRIMARY)?;
            let map = app.win.get(OUTPUT);
            if !map.contains("Paris • 1 ticket(s)")
                || !map.contains("1 sans correspondance")
                || map.contains("Messagerie")
            {
                return Err("Regroupement géographique de la liste".into());
            }
            writeln!(
                file,
                "ticket map explicit column unknown place no private title ok"
            )?;
            pick(app, OPTION, 10)?;
            for input in ["", "PAR;Lieu"] {
                app.win.set(ENTRY, input);
                app.command(PRIMARY)?;
                if app.win.get(OUTPUT) != "Copie annulée." {
                    writeln!(file, "map clipboard scope {}", app.win.get(OUTPUT))?;
                    return Err("map clipboard scope".into());
                }
            }
            app.win.set(ENTRY, "PAR;Titre");
            app.command(PRIMARY)?;
            if !app.win.get(OUTPUT).contains("une seule colonne") {
                return Err("invalid location column".into());
            }
            writeln!(
                file,
                "map scoped IDs copy prepared cancellation no clipboard change ambiguous location rejected ok"
            )?;
            pick(app, PANEL, ANALYSIS)?;
            app.win.set(ENTRY, "tickets en attente par statut");
            app.command(PRIMARY)?;
            if !app.win.get(OUTPUT).contains("Brouillon de requête")
                || !app.win.get(OUTPUT).contains("Regroupement • ")
            {
                return Err("Brouillon absent".into());
            }
            app.win.set(ENTRY, "tickets clos");
            app.command(SECOND)?;
            if !app.win.get(STATUS).starts_with("Question modifiée") {
                return Err("revised draft".into());
            }
            app.win.set(ENTRY, "tickets en attente par statut");
            app.command(PRIMARY)?;
            app.command(SECOND)?;
            if !app.win.get(OUTPUT).contains("En attente • 1") {
                return Err("analytics".into());
            }
            pick(app, PANEL, READER)?;
            writeln!(file, "French local analysis and revised draft ok")?;
            open(app, "42")?;
        }
        2 if app.view.is_some() => {
            for term in [
                "#42",
                "Envoi impossible",
                "Oui",
                "Suivi",
                "Tâche",
                "Solution refusée",
                "30/12/2026",
                "Capture.pdf",
                "Poste lié",
            ] {
                if !output.contains(term) {
                    writeln!(file, "missing {term}")?;
                    return Err(FAILED.into());
                }
            }
            if output.contains("NE_PAS_LIRE") {
                return Err("Exclusion".into());
            }
            writeln!(
                file,
                "fields timeline deadlines documents relations exclusions ok"
            )?;
            app.win.mode(1);
            app.command(SUMMARY)?;
            let summary = app.win.get(OUTPUT);
            if !summary.contains("Suivi · entrées lues")
                || !summary.contains("Tâche · entrées lues")
            {
                return Err("Synthèse".into());
            }
            app.win.mode(4);
            app.command(SUMMARY)?;
            let tasks = app.win.get(OUTPUT);
            if !tasks.contains("Tester le client") || tasks.contains("Relancer Outlook") {
                return Err("Tâches".into());
            }
            app.win.mode(0);
            app.win.set(FILTER, "diagnostic");
            app.command(FILTER)?;
            let hit = app.win.get(OUTPUT);
            if !hit.contains("Contenu : Diagnostic initial") || hit.contains("Relancer Outlook") {
                return Err("Recherche".into());
            }
            app.win.set(FILTER, "");
            app.command(FILTER)?;
            writeln!(file, "summary tasks search ok")?;
            verify_tools(app, file)?;
            follow(app, "8")?;
        }
        3 if app.transfer.is_none() => {
            let name = "ticket-42-document-8.pdf";
            if status != transfer::SAVED || std::fs::read(name)? != b"%PDF-1.6\nfixture\n%%EOF" {
                writeln!(file, "document failed: {status}")?;
                return Err(FAILED.into());
            }
            std::fs::remove_file(name)?;
            writeln!(file, "download ok")?;
            let all = app.view.as_ref().ok_or(FAILED)?.links.len();
            pick(app, LINKS, all)?;
            app.command(OPEN)?;
            *step = 500;
            return Ok(false);
        }
        500 if app.transfer.is_none() => {
            let files = std::fs::read_dir("Ticket-42")?.collect::<std::io::Result<Vec<_>>>()?;
            if !status.starts_with("Transfert refusé")
                || files.len() != 1
                || std::fs::read(files[0].path())? != b"%PDF-1.6\nfixture\n%%EOF"
            {
                writeln!(file, "archive failure {status} count {}", files.len())?;
                return Err(FAILED.into());
            }
            writeln!(
                file,
                "archive saved valid document stopped at invalid response ok"
            )?;
            std::fs::remove_file(files[0].path())?;
            std::fs::remove_dir("Ticket-42")?;
            *step = 3;
            follow(app, "10")?;
        }
        4..=6 if app.transfer.is_none() => {
            if !status.starts_with("Transfert refusé")
                || std::path::Path::new(&format!("ticket-42-document-{}.pdf", *step + 6)).exists()
            {
                return Err(FAILED.into());
            }
            writeln!(
                file,
                "{} refused ok",
                ["html", "oversize", "redirect"][*step as usize - 4]
            )?;
            follow(app, &(*step + 7).to_string())?;
        }
        7 if app.transfer.is_none() => {
            let name = "ticket-42-document-13.pdf";
            if status != transfer::SAVED || std::fs::read(name)? != vec![b'Z'; 580_123] {
                return Err(FAILED.into());
            }
            std::fs::remove_file(name)?;
            writeln!(file, "multi block download ok")?;
            follow(app, "75")?;
        }
        8 if output.contains("Poste ouvert") => {
            writeln!(file, "relation open ok")?;
            open(app, "43")?;
        }
        9 if status.starts_with("La fiche ne correspond") && output.is_empty() => {
            writeln!(file, "identity rejected ok")?;
            open(app, "44")?;
        }
        10 if status == DENIED && output.is_empty() => {
            writeln!(file, "403 rejected ok")?;
            open(app, "45")?;
        }
        11 if status.starts_with("Terminez la connexion") && output.is_empty() => {
            writeln!(file, "authentication required ok")?;
            if fixture::posts() != 8 {
                return Err("navigation replay".into());
            }
            pick(app, PANEL, ACTIONS)?;
            pick(app, OPTION, actions::KINDS.len())?;
            app.command(PRIMARY)?;
            *step = -10;
            return Ok(false);
        }
        -10 if app
            .browser
            .as_ref()
            .and_then(Browser::create_binding)
            .is_some() =>
        {
            use crate::creation::{self, Draft};
            *step = 11;
            if app.win.selected(PANEL) != ACTIONS || !app.win.get(OUTPUT).contains("première ligne")
            {
                return Err("écran de création".into());
            }
            let input = "Création isolée\r\nLigne 1\r\nÉcran";
            app.win.set(ENTRY, input);
            app.command(PRIMARY)?;
            if app.win.get(STATUS) != creation::CANCEL
                || fixture::posts() != 8
                || app.win.get(ENTRY) != input
            {
                writeln!(file, "cancel {}", app.win.get(STATUS))?;
                return Err("aperçu sans accord".into());
            }
            let b = app.browser.as_ref().ok_or(FAILED)?;
            if b.binding().is_some() {
                return Err("création vue comme édition".into());
            }
            for (name, old, new) in [
                ("newprofile", "2", "3"),
                ("active_entity", "0", "2"),
                ("_users_id_requester", "7", "8"),
                ("name", "", "Autre"),
                ("urgency", "3", "4"),
            ] {
                let draft = Draft::prepare(b, input, true)?;
                let set = |s: &str| {
                    b.create_evaluate(format!(
                        "document.getElementsByName('{name}')[0].value='{s}'"
                    ))
                };
                set(new).ok_or(FAILED)?;
                if draft.send(b, true, true).is_ok() || fixture::posts() != 8 {
                    return Err("aperçu périmé".into());
                }
                set(old).ok_or(FAILED)?;
            }
            let stale = Draft::prepare(b, input, true)?;
            let proposal = Draft::prepare(b, input, true)?;
            if !proposal.message.contains("Demandeur • 7") || proposal.message.contains("factice")
            {
                return Err("valeurs du formulaire".into());
            }
            let sent = proposal.send(b, true, true);
            writeln!(
                file,
                "creation POST {} receipt read {} verified {}",
                fixture::posts(),
                fixture::receipt_read(),
                sent.is_ok()
            )?;
            let sent = sent?;
            if !sent.contains("#9001")
                || fixture::posts() != 9
                || stale.send(b, true, true).is_ok()
                || fixture::posts() != 9
            {
                return Err("création unique".into());
            }
            for (title, count) in [("Titre différent", 10), ("Sans réponse", 11)] {
                let q = format!("{title}\r\nLigne 1\r\nÉcran");
                let uncertain = Draft::prepare(b, &q, true)?.send(b, true, true);
                if uncertain != Err(creation::UNKNOWN)
                    || Draft::prepare(b, &q, true).is_ok()
                    || fixture::posts() != count
                {
                    return Err("création incertaine".into());
                }
                let journal = creation::journal(b, true, |_| true)?;
                if !journal.contains("contrôlé") || journal.contains(title) {
                    return Err("journal de création".into());
                }
            }
            writeln!(
                file,
                "creation cancel profile entity defaults stale duplicate refused receipt reread mismatched and unavailable no replay ok"
            )?;
            pick(app, PANEL, COLLECT)?;
            pick(app, OPTION, 115)?;
            app.win.set(ENTRY, "computer");
            app.command(PRIMARY)?;
            *step = -11;
            return Ok(false);
        }
        -11 if app
            .browser
            .as_ref()
            .is_some_and(|b| b.at(&format!("{}front/computer.php", fixture::HOME))) =>
        {
            *step = 11;
            pick(app, PANEL, COLLECT)?;
            for (op, text, needle) in [
                (114, "", "computer • Ordinateurs"),
                (116, "computer", "computer • 2/2"),
                (117, "", "complet"),
                (118, "computer;PARIS", "computer #21"),
                (118, ";COLONNE_EXCLUE", "Aucune archive"),
                (116, "computer", "Recommencer le module"),
                (119, r"computer;C:\objets.jsonl", "Export annulé"),
                (115, "computer;01", "Identifiant GLPI invalide"),
            ] {
                pick(app, OPTION, op)?;
                app.win.set(ENTRY, text);
                app.command(PRIMARY)?;
                let answer = app.win.get(OUTPUT);
                if !answer.contains(needle)
                    || answer.contains("COLONNE_EXCLUE")
                    || answer.contains("Mot de passe")
                    || fixture::posts() != 11
                    || (op == 114 && answer.lines().count() != 1)
                {
                    writeln!(file, "objects {op} {}", app.win.get(STATUS))?;
                    return Err("contrôle des objets".into());
                }
            }
            writeln!(
                file,
                "objects recognized menu scoped list archive and search secret columns excluded no POST ok"
            )?;
            app.command(CONNECT)?;
            if app.browser.is_some() || app.view.is_some() {
                return Err(FAILED.into());
            }
            writeln!(file, "disconnect ok")?;
            if fixture::posts() != 11 {
                return Err("navigation replay".into());
            }
            pick(app, PANEL, CASES)?;
            pick(app, OPTION, 2)?;
            app.win.set(NUMBER, "42");
            app.command(PRIMARY)?;
            if !app.win.get(OUTPUT).contains("Note locale de contrôle") {
                return Err("offline case".into());
            }
            {
                let base = work::local(true)?;
                let site = app.site().ok_or("simulation chat site")?;
                if site.home() != fixture::HOME || policy::profile().active() == Role::User {
                    return Err("simulation chat scope".into());
                }
                let store = crate::workspace::Store::open(&base, fixture::HOME, Role::Tech)?;
                let old = store.chat(Role::Tech)?;
                let mut form: serde_json::Value = serde_json::from_str(&old.form())?;
                form["technical"]["context"] = serde_json::json!("Marqueur interne de test");
                form["user"]["context"] = serde_json::json!("Accueil fictif");
                form["mainContext"] = serde_json::json!("Service de test");
                let next = old.edit(&form.to_string())?;
                store.save_chat(Role::Tech, &old, &next)?;
            }
            pick(app, PANEL, PROFILE_VIEW)?;
            let user = policy::cap().choices().len() - 1;
            pick(app, OPTION, user)?;
            app.command(PRIMARY)?;
            if policy::profile().active() != Role::User {
                return Err("profile".into());
            }
            let shown = app.win.get(OUTPUT);
            if !shown.contains("Accueil fictif")
                || !shown.contains("Service de test")
                || shown.contains("Marqueur interne de test")
                || shown.contains("Chat technique")
            {
                return Err("requester details".into());
            }
            writeln!(file, "requester profile shown, internal profile absent ok")?;
            pick(app, PANEL, CASES)?;
            if app.win.get(STATUS) != PROFILE || !app.win.get(OUTPUT).is_empty() {
                return Err("profile protection".into());
            }
            policy::session(true);
            policy::session(false);
            if !policy::blocked() || !policy::needs_clear() || policy::blocked() {
                return Err("lock reset".into());
            }
            writeln!(
                file,
                "offline case profile isolation lock barrier no navigation replay ok"
            )?;
            pick(app, PANEL, ASSIST)?;
            pick(app, OPTION, 14)?;
            if !app.win.get(OUTPUT).is_empty() || !app.win.get(STATUS).contains("profil technique")
            {
                return Err("trial granted to user".into());
            }
            pick(app, OPTION, 24)?;
            if !app.win.get(OUTPUT).is_empty() || !app.win.get(STATUS).contains("profil technique")
            {
                return Err("bench granted to user".into());
            }
            for op in 37..=51 {
                pick(app, OPTION, op)?;
                app.command(PRIMARY)?;
                if !app.win.get(OUTPUT).is_empty()
                    || !app.win.get(STATUS).contains("profil technique")
                {
                    return Err("épreuve accessible au demandeur".into());
                }
            }
            writeln!(file, "trial and bench access denied for user ok")?;
            pick(app, PANEL, STUDY)?;
            for op in 0..study::CHOICES.len() {
                // The common panel guard disconnects a requester before study_command.
                if app.win.selected(PANEL) != READER
                    || app.win.get(STATUS) != PROFILE
                    || !app.win.get(OUTPUT).is_empty()
                    || !app.win.get(ENTRY).is_empty()
                    || app.browser.is_some()
                {
                    return Err("study requester not disconnected".into());
                }
                if app.study_command(PRIMARY, op, policy::profile().active()) != Err(study::TECH) {
                    return Err("study user".into());
                }
            }
            writeln!(file, "study access denied for user ok")?;
            pick(app, PANEL, ASSIST)?;
            pick(app, OPTION, 52)?;
            app.command(PRIMARY)?;
            if !app.win.get(OUTPUT).contains("Quittez la démonstration") || app.power.sleeping() {
                return Err("demo unload".into());
            }
            pick(app, OPTION, 53)?;
            app.command(PRIMARY)?;
            if !app.win.get(OUTPUT).contains("disponible à la demande") {
                return Err("power resume".into());
            }
            pick(app, OPTION, 54)?;
            app.command(PRIMARY)?;
            *step = -40;
            return Ok(false);
        }
        -40 if !app.power.preparing() => {
            if !output.contains("213 fiches disponibles")
                || !output.contains(if app.check_ai {
                    "poids vérifiés"
                } else {
                    "Pack local absent"
                })
                || fixture::posts() != 11
            {
                writeln!(file, "warm issue {status}")?;
                return Err("prepare model".into());
            }
            writeln!(file, "power warm verified demo refused resume no POST ok")?;
            *step = 11;
            if !app.check_ai {
                return Ok(true);
            }
            pick(app, PANEL, ASSIST)?;
            pick(app, OPTION, 12)?;
            if !app.win.get(OUTPUT).is_empty() || !app.win.get(STATUS).contains("profil technique")
            {
                return Err("chat user access".into());
            }
            writeln!(file, "technical chat command denied for user ok")?;
            pick(app, PANEL, ASSIST)?;
            pick(app, OPTION, 1)?;
            app.win.set(ENTRY, "Mon clavier est en QWERTY.");
            app.command(PRIMARY)?;
            if !app.assistant.busy() {
                return Err("model startup".into());
            }
        }
        12 if !app.assistant.busy() => {
            if !output.contains("Proposition à vérifier")
                || !output.contains("QWERTY")
                || !output.contains("Source •")
            {
                writeln!(file, "generation issue {status}")?;
                return Err("generation".into());
            }
            writeln!(file, "local generation and source ok")?;
            app.command(PRIMARY)?;
        }
        13 if app.assistant.started() => {
            app.command(PRIMARY)?;
            if app.assistant.busy() || fixture::posts() != 11 {
                return Err("model cancellation".into());
            }
            writeln!(file, "local generation cancel no POST ok")?;
            pick(app, OPTION, 2)?;
            app.win.set(ENTRY, "");
            app.command(PRIMARY)?;
        }
        14 if app.ocr.is_none() => {
            if !app.win.get(ENTRY).contains("4257")
                || app.assistant.busy()
                || fixture::posts() != 11
            {
                writeln!(file, "OCR issue {status}")?;
                return Err("OCR".into());
            }
            writeln!(file, "local OCR editable question no action ok")?;
            pick(app, PANEL, PROFILE_VIEW)?;
            pick(app, OPTION, 0)?;
            app.command(PRIMARY)?;
            {
                let base = work::local(true)?;
                let site = app.site().ok_or("simulation chat site")?;
                if site.home() != fixture::HOME || policy::profile().active() == Role::User {
                    return Err("simulation chat scope".into());
                }
                let store = crate::workspace::Store::open(&base, fixture::HOME, Role::Tech)?;
                let old = store.chat(Role::Tech)?;
                let mut form: serde_json::Value = serde_json::from_str(&old.form())?;
                form["technical"]["context"] = serde_json::json!("Poste de démonstration Windows.");
                form["user"]["context"] = serde_json::json!("Accueil fictif");
                form["mainContext"] = serde_json::json!("Service de test");
                form["technical"]["rules"] = serde_json::json!("Réponse courte en français.");
                let next = old.edit(&form.to_string())?;
                store.save_chat(Role::Tech, &old, &next)?;
                if !store.chat(Role::Tech)?.configured() || store.chat(Role::User).is_ok() {
                    return Err("chat role".into());
                }
                let public =
                    crate::workspace::chat::active(&base, fixture::HOME, Role::User)?.summary();
                let private =
                    crate::workspace::chat::active(&base, fixture::HOME, Role::Tech)?.summary();
                if !public.contains("Service de test")
                    || !public.contains("Accueil fictif")
                    || public.contains("Poste de démonstration")
                    || !private.contains("Poste de démonstration")
                    || private.contains("Accueil fictif")
                {
                    return Err("chat separation".into());
                }
                writeln!(
                    file,
                    "two profiles share common context and keep audiences separate ok"
                )?;
                writeln!(file, "technical chat context loaded, user denied ok")?;
            }
            pick(app, PANEL, ASSIST)?;
            pick(app, OPTION, 1)?;
            app.win.set(ENTRY, "Mon clavier est en QWERTY.");
            app.command(PRIMARY)?;
            if !app.assistant.busy() {
                return Err("model startup".into());
            }
        }
        15 if !app.assistant.busy() => {
            if !output.contains("Proposition à vérifier")
                || !output.contains("Source •")
                || !output.contains("QWERTY")
                || fixture::posts() != 11
            {
                writeln!(file, "technical response issue {status}")?;
                return Err("technical generation".into());
            }
            writeln!(
                file,
                "configured technical generation with source no POST ok"
            )?;
            pick(app, PANEL, LIBRARY)?;
            pick(app, OPTION, 26)?;
            let question = "Quelle manipulation a résolu le problème ?";
            app.win.set(ENTRY, &format!("42;{question}"));
            let source = crate::library::resolution::Evidence {
                number: 42,
                revision: 7,
                title: "Clavier de test".into(),
                solution: "Le clavier a été rebranché.".into(),
            };
            app.start_solution(fixture::HOME, source, question.into())?;
        }
        16 if app.sync_job.is_none() => {
            if !output.contains("Proposition à vérifier")
                || !output.contains("Source locale • #42 • R7")
                || !output.contains("Le clavier a été rebranché.")
                || fixture::posts() != 11
            {
                writeln!(file, "library solution issue {status}")?;
                return Err("solution generation".into());
            }
            writeln!(
                file,
                "local solution generation revision and original no POST ok"
            )?;
            pick(app, PANEL, GUIDES)?;
            app.verify_guide_answer()?;
        }
        17 if !app.guide_pending() => {
            if !output.contains("Proposition locale à vérifier")
                || !output.contains("Extrait original")
                || !output.contains("Le clavier de test est configure en AZERTY.")
                || fixture::posts() != 11
            {
                writeln!(file, "guide generation issue {status}")?;
                return Err("guide generation".into());
            }
            writeln!(
                file,
                "local guide generation and verified original no POST ok"
            )?;
            pick(app, PANEL, FILES)?;
            app.copy_check = Some(app.verify_copy_model()?);
        }
        18 if app
            .copy_check
            .as_ref()
            .is_some_and(std::thread::JoinHandle::is_finished) =>
        {
            let used = app
                .copy_check
                .take()
                .ok_or(FAILED)?
                .join()
                .map_err(|_| FAILED)??;
            if policy::blocked() || app.win.selected(PANEL) != FILES || fixture::posts() != 11 {
                return Err("copy role".into());
            }
            writeln!(file, "copy proposal model accepted {used}")?;
            writeln!(
                file,
                "local copy suggestion headers only mask retained no POST ok"
            )?;
            return Ok(true);
        }
        _ => {
            if matches!(*step, 1 | 2)
                && app.started.is_none()
                && status != "Chargement…"
                && !status.starts_with("Chargement du portail")
                && !status.starts_with("La page a changé")
                && !status.starts_with("Lecture des éléments")
            {
                writeln!(file, "stage {}: {status}", step)?;
                return Err(FAILED.into());
            }
            return Ok(false);
        }
    }
    *step += 1;
    Ok(false)
}
