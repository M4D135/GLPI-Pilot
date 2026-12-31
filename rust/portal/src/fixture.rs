//! Intercept every request from the isolated Windows smoke test. No listener.
use webview2_com::{Microsoft::Web::WebView2::Win32::*, *};
use windows::{
    Win32::UI::Shell::SHCreateMemStream,
    core::{PWSTR, w},
};

pub const HOME: &str = "https://glpi.invalid/support/";
thread_local! {
    static TEST_LIBRARY:std::cell::Cell<bool>=const{std::cell::Cell::new(false)};
    static READ:std::cell::Cell<bool>=const{std::cell::Cell::new(false)};
    static POSTS:std::cell::Cell<u32>=const{std::cell::Cell::new(0)};
    static UPDATED:std::cell::RefCell<Option<String>>=const{std::cell::RefCell::new(None)};
}
pub(crate) fn library_pages(active: bool) {
    TEST_LIBRARY.set(active);
}
pub fn receipt_read() -> bool {
    READ.get()
}
pub fn posts() -> u32 {
    POSTS.get()
}
fn write_result(uri: &str, data: &[u8]) -> Option<String> {
    let s = std::str::from_utf8(data).ok()?;
    let field = |name: &str| -> Option<&str> {
        let part = s.split_once(&format!("name=\"{name}\"\r\n\r\n"))?.1;
        Some(part.split_once("\r\n--")?.0)
    };
    let path = uri.strip_prefix(HOME)?.strip_prefix("front/")?;
    if path == "ticket.form.php" {
        if field("id")? == "0" {
            if field("add")? == "ok"
                && field("_glpi_csrf_token")? == "factice"
                && field("_users_id_requester")? == "7"
                && field("content")? == "Ligne 1\r\nÉcran"
                && matches!(field("name")?, "Création isolée" | "Titre différent")
            {
                return Some(RECEIPT.to_owned());
            }
            return None;
        }
        if field("id")? != "42" || field("update")? != "save" {
            return None;
        }
        let (name, value) = match (
            field("status")?,
            field("priority")?,
            field("_users_id_assign")?,
        ) {
            ("2", "1", "1") => ("status", "2"),
            ("1", "2", "1") => ("priority", "2"),
            ("1", "1", "2") => ("_users_id_assign", "2"),
            _ => return None,
        };
        return Some(format!(
            "<form id=itil-form><input name=id value=42><select name={name}><option selected value={value}>OK</option></select></form>"
        ));
    }
    if field("tickets_id")? != "42" || field("add")? != "ok" {
        return None;
    }
    let class = match path {
        "itilfollowup.form.php" if field("is_private")? == "1" => "ITILFollowup",
        "tickettask.form.php" if field("is_private")? == "0" => "TicketTask",
        "itilsolution.form.php" => "ITILSolution",
        _ => return None,
    };
    let content = field("content")?;
    if !content.starts_with("Contrôle isolé") || !content.contains("[Référence GLPI Pilot : ") {
        return None;
    }
    Some(format!(
        "<form id=itil-form><input name=id value=42></form><div class=timeline_history><div class='h_content {class}'>{content}</div></div>"
    ))
}
pub fn install(web: &ICoreWebView2, env: ICoreWebView2Environment) -> windows::core::Result<()> {
    unsafe {
        web.AddWebResourceRequestedFilter(w!("*"), COREWEBVIEW2_WEB_RESOURCE_CONTEXT_ALL)?;
        let mut token = 0;
        web.add_WebResourceRequested(&WebResourceRequestedEventHandler::create(Box::new(move|_,args|{
            if let Some(a)=args{
                let mut uri=PWSTR::null();
                a.Request()?.Uri(&mut uri)?;
                let uri=CoTaskMemPWSTR::from(uri).to_string();
                let mut method=PWSTR::null();
                a.Request()?.Method(&mut method)?;
                let method=CoTaskMemPWSTR::from(method).to_string();
                let (code,text)=if method=="POST"{
                    POSTS.set(posts()+1);
                    let mut data=[0u8;16384];
                    let mut read=0;
                    if let Ok(stream)=a.Request()?.Content(){
                        let _=stream.Read(data.as_mut_ptr().cast(),data.len() as u32,Some(&mut read));
                    }
                    let data=&data[..read as usize];
                    let response=write_result(&uri,data);
                    let ok=response.is_some();
                    UPDATED.set(response);
                    if ok && uri==format!("{HOME}front/ticket.form.php") && UPDATED.with(|v|v.borrow().as_deref()==Some(RECEIPT)){
                        (201,r#"<div class="alert-success"><a href="ticket.form.php?id=9001">créé</a></div>"#.into())
                    }else if data.windows(b"Sans relecture".len()).any(|x|x==b"Sans relecture"){(200,"accepted".into())}else if !ok{(503,"unknown".into())}else{(200,"done".into())}
                }else if UPDATED.with(|v|v.borrow().as_ref().is_some_and(|html| {
                      let id=if html==RECEIPT{9001}else{42};
                      uri==format!("{HOME}front/ticket.form.php?id={id}")
                    })){
                    if uri.ends_with("?id=9001"){READ.set(true)}
                    (200,UPDATED.take().unwrap())
                }else{let(code,html)=response(&uri);(code,html.to_owned())};
                let binary=uri==format!("{HOME}front/document.send.php?docid=8&tickets_id=42");
                let headers=if uri==format!("{HOME}front/report.dynamic.php?display_type=-2&item_type=Ticket"){w!("Content-Type: text/csv; charset=utf-8\r\nCache-Control: no-store")}else if binary{w!("Content-Type: application/pdf\r\nCache-Control: no-store")}else{
                  w!("Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; connect-src 'self'; form-action 'none'")};
                let oversized=uri==format!("{HOME}front/document.send.php?docid=11&tickets_id=42");
                let redirect=uri==format!("{HOME}front/document.send.php?docid=12&tickets_id=42");
                let multi=uri==format!("{HOME}front/document.send.php?docid=13&tickets_id=42");
                let headers=if oversized{w!("Content-Type: application/pdf\r\nContent-Length: 52428801")}
                     else if redirect{w!("Location: https://glpi.invalid/support/front/document.send.php?docid=8&tickets_id=42")}
                     else if multi{w!("Content-Type: application/pdf")} else {headers};
                let content=if multi{vec![b'Z';580_123]}else{text.as_bytes().to_vec()};
                let body=SHCreateMemStream(Some(&content));
                let response=env.CreateWebResourceResponse(body.as_ref(),code,w!("Fixture"),headers)?;
                a.SetResponse(&response)?;
            }
            Ok(())
        })),&mut token)?;
    }
    Ok(())
}
fn response(uri: &str) -> (i32, &'static str) {
    match uri.strip_prefix(HOME).unwrap_or_default() {
        "" => (200, "<h1>GLPI • Vérification locale</h1>"),
        "front/report.dynamic.php?display_type=-2&item_type=Ticket" => (
            200,
            "ID;Titre;Statut;Lieu;Attribué à - Technicien;Catégorie\r\n42;Messagerie suspendue;En attente;Paris;\"Alice; Bruno\";Réseau\r\n75;Installation du poste;Résolu;Sans référence;Bruno;Matériel\r\n",
        ),
        path if path.starts_with("front/ticket.php?") && TEST_LIBRARY.get() => (
            200,
            r#"
<!doctype html><meta charset="utf-8"><h1>Tickets</h1><input type="hidden" name="active_entity" value="0"><input type="hidden" name="newprofile" value="2">
<form><select name="criteria[0][field]"><option value="12" selected>Statut</option></select>
<select name="criteria[0][searchtype]"><option value="equals" selected>est</option></select>
<select name="criteria[0][value]"><option value="all" selected>Tous</option></select></form>
<form data-search-itemtype="Ticket" data-count="2" data-start="0"><table class="tab_cadre_fixehov"><thead><tr><th>ID</th><th>Titre</th><th>Statut</th><th>Dernière modification</th></tr></thead>
<tbody><tr><td>42</td><td>Messagerie bloquée</td><td>En attente</td><td>2026-03-26T14:37:05+01:00</td></tr>
<tr><td>75</td><td>Installation du poste</td><td>Résolu</td><td>2026-03-25T13:03:00+01:00</td></tr></tbody></table></form>"#,
        ),
        path if path.starts_with("front/ticket.php?") => (
            200,
            r#"
<!doctype html><meta charset="utf-8"><h1>Tickets</h1><input type="hidden" name="active_entity" value="0"><input type="hidden" name="newprofile" value="2">
<a href="report.dynamic.php?display_type=-2&amp;item_type=Ticket">CSV toutes pages</a>
<a hidden href="report.dynamic.php?display_type=-2&amp;update=1">CSV</a>
<a href="report.dynamic.php?display_type=2">CSV page</a>
<form><select name="criteria[0][field]"><option value="12" selected>Statut</option></select>
<select name="criteria[0][searchtype]"><option value="equals" selected>est</option></select>
<select name="criteria[0][value]"><option value="all" selected>Tous</option></select></form>
<form data-search-itemtype="Ticket" data-count="2" data-start="0"><table class="tab_cadre_fixehov"><thead><tr><th>ID</th><th>Titre</th><th>Statut</th><th>Lieu</th><th>Attribué à - Technicien</th><th>Catégorie</th></tr></thead>
<tbody><tr><td>42</td><td>Messagerie bloquée</td><td>En attente</td><td>Paris</td><td>Alice; Bruno</td><td>Réseau</td></tr>
<tr><td>75</td><td>Installation du poste</td><td>Résolu</td><td>Sans référence</td><td>Bruno</td><td>Matériel</td></tr></tbody></table></form>"#,
        ),
        "front/document.send.php?docid=8&tickets_id=42" => (200, "%PDF-1.6\nfixture\n%%EOF"),
        "front/document.send.php?docid=10&tickets_id=42" => (200, "<html>Login</html>"),
        "front/computer.php" => (200, OBJECTS),
        "front/ticket.form.php" => (200, CREATE),
        "front/ticket.form.php?id=75"
            if std::env::args_os()
                .nth(1)
                .is_some_and(|x| x == "--check-live") =>
        {
            (
                200,
                r#"<meta charset="utf-8"><input type="hidden" name="active_entity" value="0"><input type="hidden" name="newprofile" value="2">
            <div role="tablist"><button type="button" role="tab" aria-selected="true" aria-controls="itil-form">Fiche</button></div>
            <form id="itil-form" role="tabpanel" name="form"><input type="hidden" name="id" value="75">
            <div class="form-field"><label>Titre</label><div class="field-container"><input name="name" value="Installation du poste"></div></div>
            <div class="timeline_history"><div class="h_item" data-visibility="public"><div class="h_content ITILFollowup">
            <span class="h_date">20/12/2026 15:10</span><span class="h_user_name">A</span>
            <div class="rich_text_container">Bobine remplacée</div></div></div></div></form>"#,
            )
        }
        "front/ticket.form.php?id=75" => (
            200,
            r#"<input type="hidden" name="active_entity" value="0"><input type="hidden" name="newprofile" value="2"><form id="itil-form" name="form"><input type="hidden" name="id" value="75"><div class="form-field"><label>Titre</label><div class="field-container"><input name="name" value="Poste ouvert"></div></div></form>"#,
        ),
        "front/document.send.php?docid=11&tickets_id=42" => (200, "x"),
        "front/document.send.php?docid=12&tickets_id=42" => (302, ""),
        "front/document.send.php?docid=13&tickets_id=42" => (200, ""),
        "front/computer.form.php?id=21" => (200, "<h1>Poste A</h1>"),
        "front/ticket.form.php?id=42" => (200, DETAIL),
        "front/ticket.form.php?id=43" => (200, DETAIL),
        "front/ticket.form.php?id=44" => (403, DETAIL),
        "front/ticket.form.php?id=45" => (200, "<form id='login'><input type='password'></form>"),
        _ => (404, "<h1>Page inconnue</h1>"),
    }
}
const OBJECTS: &str = r#"<!doctype html><meta charset="utf-8">
<input type="hidden" name="active_entity" value="0"><input type="hidden" name="newprofile" value="2">
<nav><a href="computer.php">Ordinateurs</a><a href="plugin.php">Extension</a>
<a href="computer.php">Doublon</a><a href="user.php?id=1">Exclu</a>
<a href="https://other.invalid/support/front/network.php">Externe</a></nav>
<form data-search-itemtype="Computer" data-start="0" data-count="2" data-limit="50">
<table class="search-results"><thead><tr><th>Nom</th><th>Ville</th><th>Mot de passe</th></tr></thead>
<tbody><tr><td><a href="computer.form.php?id=21">Poste A</a></td><td>Paris</td><td>COLONNE_EXCLUE</td></tr>
<tr><td><a href="computer.form.php?id=7">Poste B</a></td><td>Tours</td><td>COLONNE_EXCLUE</td></tr></tbody></table>
</form>"#;
const CREATE: &str = r#"<!doctype html><meta charset="utf-8">
<input type="hidden" name="active_entity" value="0"><input type="hidden" name="newprofile" value="2">
<form method="post" action="ticket.form.php">
<input type="hidden" name="_glpi_csrf_token" value="factice">
<input type="hidden" name="id" value="0"><input type="hidden" name="_users_id_requester" value="7">
<input type="hidden" name="urgency" value="3">
<input type="text" name="name" required><textarea name="content" required></textarea>
<button type="submit" name="add" value="ok">Créer</button>
</form>"#;
const RECEIPT: &str = r#"<!doctype html><meta charset="utf-8">
<input type="hidden" name="active_entity" value="0"><input type="hidden" name="newprofile" value="2">
<form id="itil-form"><input name="id" value="9001"><input name="name" value="Création isolée">
<textarea name="content">Ligne 1
Écran</textarea></form>"#;
const DETAIL: &str = r#"<!doctype html><meta charset="utf-8"><input type="hidden" name="active_entity" value="0"><input type="hidden" name="newprofile" value="2">
<h1>Messagerie bloquée</h1>
<form id="itil-form" name="form">
<input type="hidden" name="id" value="42">
<input type="hidden" name="invisible" value="NE_PAS_LIRE">
<div class="form-field"><label>Titre</label><div class="field-container"><input name="name" value="Messagerie bloquée"></div></div>
<div class="form-field"><label>Description</label><div class="field-container"><textarea name="content">Envoi impossible</textarea></div></div>
<div class="form-field"><label>Urgent</label><div class="field-container"><input type="checkbox" checked></div></div>
<a href="ticket.form.php?id=75">Poste lié</a>
<a href="document.send.php?docid=8&amp;tickets_id=42">Capture.pdf</a>
<a href="document.send.php?docid=10&amp;tickets_id=42">Erreur.pdf</a>
<a href="document.send.php?docid=11&amp;tickets_id=42">Volume.pdf</a>
<a href="document.send.php?docid=12&amp;tickets_id=42">Redirection.pdf</a>
<a href="document.send.php?docid=13&amp;tickets_id=42">Blocs.pdf</a>
<a href="document.send.php?docid=9&amp;tickets_id=43">NE_PAS_LIRE</a>
<a href="computer.form.php?id=21">Poste A</a>
<div class="timeline_history">
<div class="h_item"><div class="h_content ITILFollowup"><span class="h_date">20/12/2026 15:10</span><div class="rich_text_container">Diagnostic initial</div></div></div>
<div class="h_item"><div class="h_content TicketTask"><div class="rich_text_container">Tester le client</div><span class="task-due">30/12/2026</span></div></div>
<div class="h_item"><div class="h_content ITILSolution refused"><div class="rich_text_container">Relancer Outlook</div></div></div>
</div></form>
<form action="ticket.form.php" method="post">
<input type="hidden" name="id" value="42">
<select name="status"><option value="1">Nouveau</option><option value="2">En cours</option></select>
<select name="priority"><option value="1">Basse</option><option value="2">Haute</option></select>
<select name="_users_id_assign"><option value="1">Agent A</option><option value="2">Agent B</option></select>
<button name="update" type="submit" value="save">Modifier</button></form>
<form action="itilfollowup.form.php" method="post"><input type="hidden" name="tickets_id" value="42">
<input id="privacy" type="hidden" name="is_private" value="1">
<textarea name="content"></textarea><button type="submit" name="add" value="ok">Ajouter</button></form>
<form action="tickettask.form.php" method="post"><input type="hidden" name="tickets_id" value="42">
<input type="hidden" name="is_private" value="0">
<textarea name="content"></textarea><button type="submit" name="add" value="ok">Ajouter</button></form>
<form action="itilsolution.form.php" method="post"><input type="hidden" name="tickets_id" value="42">
<textarea name="content"></textarea><button type="submit" name="add" value="ok">Ajouter</button></form>"#;
