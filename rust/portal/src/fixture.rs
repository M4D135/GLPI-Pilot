//! Intercept every request from the isolated Windows smoke test. No listener.
use webview2_com::{Microsoft::Web::WebView2::Win32::*, *};
use windows::{
    Win32::UI::Shell::SHCreateMemStream,
    core::{PWSTR, w},
};

pub const HOME: &str = "https://glpi.invalid/support/";
pub fn install(web: &ICoreWebView2, env: ICoreWebView2Environment) -> windows::core::Result<()> {
    unsafe {
        web.AddWebResourceRequestedFilter(w!("*"), COREWEBVIEW2_WEB_RESOURCE_CONTEXT_ALL)?;
        let mut token = 0;
        web.add_WebResourceRequested(&WebResourceRequestedEventHandler::create(Box::new(move|_,args|{
            if let Some(a)=args{
                let mut uri=PWSTR::null();
                a.Request()?.Uri(&mut uri)?;
                let uri=CoTaskMemPWSTR::from(uri).to_string();
                let (code,text)=response(&uri);
                let binary=uri==format!("{HOME}front/document.send.php?docid=8&tickets_id=42");
                let headers=if binary{w!("Content-Type: application/pdf\r\nCache-Control: no-store")}else{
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
        path if path.starts_with("front/ticket.php?") => (
            200,
            r#"
<!doctype html><meta charset="utf-8"><h1>Tickets</h1>
<table class="tab_cadre_fixehov"><thead><tr><th>ID</th><th>Titre</th><th>Statut</th></tr></thead>
<tbody><tr><td>42</td><td>Messagerie bloquée</td><td>En attente</td></tr>
<tr><td>75</td><td>Installation du poste</td><td>Résolu</td></tr></tbody></table>"#,
        ),
        "front/document.send.php?docid=8&tickets_id=42" => (200, "%PDF-1.6\nfixture\n%%EOF"),
        "front/document.send.php?docid=10&tickets_id=42" => (200, "<html>Login</html>"),
        "front/ticket.form.php?id=75" => (
            200,
            r#"<form id="itil-form" name="form"><input type="hidden" name="id" value="75"><div class="form-field"><label>Titre</label><div class="field-container"><input name="name" value="Poste ouvert"></div></div></form>"#,
        ),
        "front/document.send.php?docid=11&tickets_id=42" => (200, "x"),
        "front/document.send.php?docid=12&tickets_id=42" => (302, ""),
        "front/document.send.php?docid=13&tickets_id=42" => (200, ""),
        "front/ticket.form.php?id=42" => (200, DETAIL),
        "front/ticket.form.php?id=43" => (200, DETAIL),
        "front/ticket.form.php?id=44" => (403, DETAIL),
        "front/ticket.form.php?id=45" => (200, "<form id='login'><input type='password'></form>"),
        _ => (404, "<h1>Page inconnue</h1>"),
    }
}
const DETAIL: &str = r#"<!doctype html><meta charset="utf-8">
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
<div class="timeline_history">
<div class="h_item"><div class="h_content ITILFollowup"><div class="rich_text_container">Diagnostic initial</div></div></div>
<div class="h_item"><div class="h_content TicketTask"><div class="rich_text_container">Tester le client</div><span class="task-due">30/12/2026</span></div></div>
<div class="h_item"><div class="h_content ITILSolution refused"><div class="rich_text_container">Relancer Outlook</div></div></div>
</div></form>"#;
