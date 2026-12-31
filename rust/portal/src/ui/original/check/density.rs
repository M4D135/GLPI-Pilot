//! Exercise a real WebView2 viewport without changing the user’s Windows settings.
use super::*;

#[derive(Default)]
pub(super) struct Density {
    bounds: Option<Bounds>,
    phase: u8,
    host_scale: f64,
}

const SWITCH: &str = r#"(()=>{
 const btn=[...document.querySelectorAll('.tickets-search-rail button')].find(b=>b.textContent.trim()==='Outils du tableau');
 if(!btn||btn.disabled)return false;
 btn.click();
 const option=document.querySelector('dialog[open] [data-pilot-density=toggle]');
 if (!option) return false;
 option.click();
 return !document.querySelector('dialog[open]');
})()"#;

impl Density {
    pub(super) fn ready(&mut self, web: &Original, f: &mut std::fs::File) -> Result<bool> {
        match self.phase {
            0 => {
                web.capture("tickets.png")?;
                let rect = web.test_bounds()?;
                if web.probe("document.documentElement.classList.contains('pilot-dense-tickets')")
                    != Some(json!(false))
                    || web.probe(SWITCH) != Some(json!(true))
                {
                    return Err("Activation de l’affichage compact impossible.".into());
                }
                self.bounds = Some(rect);
                // WebView2 bounds are in physical pixels. Normalize only this
                // disposable controller, including on a 150% Windows desktop.
                let ratio = web
                    .probe("window.devicePixelRatio")
                    .and_then(|v| v.as_f64())
                    .filter(|n| n.is_finite() && *n > 0.0)
                    .ok_or("Échelle Windows inconnue.")?;
                self.host_scale = ratio;
                web.test_scale(Some(1.0))?;
                writeln!(f, "compact host scale {ratio}")?;
                web.resize(Bounds {
                    left: 0,
                    top: 0,
                    right: 1366,
                    bottom: 768,
                })?;
            }
            1 => {
                let layout=web.probe(r#"(()=>{
 const table=document.querySelector('.tickets-record-grid .table-scroll');
 if(!table)return null;
 const max=Math.min(table.getBoundingClientRect().bottom,document.querySelector('.statusbar')?.getBoundingClientRect().top??innerHeight,innerHeight);
 const first=table.querySelector('tbody tr');
 const rows=[...table.querySelectorAll('tbody tr')].filter(el=>{const r=el.getBoundingClientRect();return r.height>0&&r.top>=0&&r.bottom<=max+1;});
 const rail=document.querySelector('.tickets-search-rail');
 const bands=new Set([...rail.children].map(c=>Math.round(c.getBoundingClientRect().y+c.getBoundingClientRect().height/2)));
 const more=first.querySelector('details.pilot-row-details');
 const opened=!!more&&!more.open;
 more?.querySelector('summary').click();
 const restored=more?.open&&!!more.querySelector('button');
 if(more?.open)more.querySelector('summary').click();
 return {width:innerWidth,height:innerHeight,scale:devicePixelRatio,total:rows.length,first:first.getBoundingClientRect().y,
 heightRow:first.offsetHeight,limit:max,bands:bands.size,access:opened&&restored&&!more.open,
 dense:document.documentElement.classList.contains('pilot-dense-tickets')};
})()"#).ok_or("Dimensions de la liste inaccessibles.")?;
                writeln!(f, "compact 1366 {layout}")?;
                web.capture("compact-1366.png")?;
                if layout["dense"] != true
                    || layout["access"] != true
                    || layout["width"] != 1366
                    || layout["height"] != 768
                    || layout["total"].as_u64().unwrap_or_default() < 6
                    || layout["bands"].as_u64().unwrap_or(3) > 2
                {
                    return Err("Liste compacte de six tickets non vérifiée.".into());
                }
                web.test_scale(Some(2.0))?;
            }
            2 => {
                let fits = web.probe(
                    r#"(()=>{
 const list=document.querySelector('.tickets-list-pane');
 return {width:innerWidth,height:innerHeight,scale:devicePixelRatio,list:list.clientWidth,content:list.scrollWidth,
   viewport:document.documentElement.scrollWidth,open:!!list.querySelector('[data-focus-key=open-3]')};
})()"#,
                );
                let fits = fits.ok_or("Repli indisponible.")?;
                writeln!(f, "compact 200% {fits}")?;
                if fits["width"] != 683
                    || fits["height"] != 384
                    || fits["open"] != true
                    || fits["content"].as_u64().unwrap_or(u64::MAX)
                        > fits["list"].as_u64().unwrap_or(0) + 1
                    || fits["viewport"].as_u64().unwrap_or(u64::MAX) > 683
                {
                    return Err("Repli sur petite largeur invalide.".into());
                }
                if web.probe(SWITCH) != Some(json!(true)) {
                    return Err("Sortie du mode compact impossible.".into());
                }
                web.test_scale(Some(self.host_scale))?;
                web.test_scale(None)?;
                web.resize(self.bounds.take().ok_or("Dimensions initiales absentes.")?)?;
            }
            3 => {
                if web.probe("!document.documentElement.classList.contains('pilot-dense-tickets')&&!document.querySelector('.pilot-row-details')")!=Some(json!(true)){
                    return Err("La présentation initiale n’a pas été rétablie.".into());
                }
                writeln!(
                    f,
                    "original compact 1366 six complete rows, details disclosure, 683 reflow and restore ok"
                )?;
                if web.probe(include_str!("desk.js")) != Some(json!(true)) {
                    return Err("Impossible de lancer l’essai Appel.".into());
                }
            }
            _ => {
                let step = web.probe("window.pilotDeskCheck").unwrap_or(Value::Null);
                writeln!(f, "desk controls {step}")?;
                if step != "ok" {
                    if self.phase < 9 && !step.as_str().unwrap_or("").starts_with("failed") {
                        self.phase += 1;
                        return Ok(false);
                    }
                    return Err("Le parcours local Appel a échoué.".into());
                }
                writeln!(
                    f,
                    "original call palette mock user denied tech preview confirm draft review abort ok"
                )?;
                return Ok(true);
            }
        }
        self.phase += 1;
        Ok(false)
    }
}
