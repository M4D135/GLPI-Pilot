//! A local copy never replaces the source and lives only for the current technical session.
pub mod public;
use crate::{codec, team::Result};
use glpi_pilot::copies::{LIMIT, Table};
fn parse(bytes: &[u8], ext: &str) -> Result<Table> {
    const BAD: &str = "Texte illisible ou tableau mal formé. Vérifiez le séparateur, les guillemets et l’encodage.";
    if bytes.is_empty() || bytes.len() > LIMIT {
        return Err(BAD);
    }
    if ext == "xlsx" {
        return Table::from_workbook(bytes);
    }
    if ext == "docx" {
        return from_word(bytes);
    }
    if !matches!(ext, "txt" | "log" | "csv" | "md" | "tsv") {
        return Err("Choisissez un CSV, TSV, TXT, LOG, Markdown, DOCX ou XLSX.");
    }
    let (body, legacy) = match codec::decode(bytes, false) {
        Some(s) => (s, false),
        None if bytes.starts_with(&[255, 254])
            || bytes.starts_with(&[254, 255])
            || bytes.starts_with(&[239, 187, 191]) =>
        {
            return Err(BAD);
        }
        None => (codec::legacy(bytes), true),
    };
    Table::parse(&body, ext, legacy).map_err(|e| {
        if e.starts_with("Limites de la copie") {
            e
        } else {
            BAD
        }
    })
}
fn from_word(bytes: &[u8]) -> Result<Table> {
    let (parts, images) = crate::guides::text::docx(bytes)
        .map_err(|_| "Document Word illisible, protégé ou sans texte extractible.")?;
    let text = parts
        .iter()
        .map(|p| p.text.as_str())
        .collect::<Vec<_>>()
        .join("\n");
    let mut table = Table::parse(&text, "txt", false)?;
    table.warnings.insert(0,"Seul le texte extractible est repris. Les images, la pagination et la disposition d’origine sont perdues. Des passages peuvent être séparés.");
    if images {
        table.warnings.insert(
            1,
            "Certains éléments n’ont pas pu être lus, notamment les images ou pages sans texte.",
        )
    }
    Ok(table)
}
#[cfg(test)]
mod tests;

use crate::{guides, team, workspace};
use glpi_pilot::{
    copies::{FORMATS, Plan},
    permissions::Role,
};
use std::{
    path::{Path, PathBuf},
    time::{Duration, Instant},
};
use zeroize::Zeroizing;
pub const STALE: &str =
    "Le fichier ou son aperçu a changé ou a expiré. Rouvrez le fichier pour continuer.";
pub const DEMO: &str = "Copies désactivées pendant la simulation.";
const PATH: &str = "Choisissez un fichier inédit, sur un disque local sans lien ni téléchargement.";
const OPTIONS: &str = "Format (csv, tsv, md, txt, xlsx, docx) ; numéros des colonnes à vider séparés par des virgules ; nettoyage oui ou non.";
const TTL: Duration = Duration::from_secs(1200);
#[derive(Clone, PartialEq, Eq)]
pub struct Owner {
    pub site: String,
    pub role: Role,
    pub generation: Option<u64>,
}
impl Owner {
    pub fn new(site: &str, role: Role, blocked: bool, demo: bool) -> Result<Self> {
        if demo {
            return Err(DEMO);
        }
        workspace::require(role, false)?;
        if blocked || site.is_empty() {
            return Err("Choisissez un site GLPI et déverrouillez le poste.");
        }
        Ok(Self {
            site: site.into(),
            generation: None,
            role,
        })
    }
}
enum Stage {
    Reading {
        table: Table,
        approval: Option<(String, Plan)>,
    },
    Saved(PathBuf),
}
pub struct Session {
    owner: Owner,
    until: Instant,
    stage: Stage,
}
fn display(v: &str) -> String {
    let mut text = String::new();
    for (i, c) in v.chars().enumerate() {
        if i == 200 {
            text.push('…');
            break;
        }
        if c.is_control() || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}') {
            text.push(' ')
        } else {
            text.push(c)
        }
    }
    text
}
impl Session {
    pub fn load(owner: Owner, path: &Path) -> Result<Self> {
        let ext = path
            .extension()
            .and_then(|v| v.to_str())
            .ok_or(PATH)?
            .to_ascii_lowercase();
        let data = Zeroizing::new(
            guides::local_read(path, LIMIT)
                .map_err(|_| "Fichier inaccessible, vide ou supérieur à 16 Mio.")?,
        );
        Ok(Self::new(owner, parse(&data, &ext)?))
    }
    pub fn paste(owner: Owner, text: &str) -> Result<Self> {
        Ok(Self::new(owner, Table::parse(text, "", false)?))
    }
    fn new(owner: Owner, table: Table) -> Self {
        Self {
            owner,
            until: Instant::now() + TTL,
            stage: Stage::Reading {
                table,
                approval: None,
            },
        }
    }
    pub fn check(&self, current: &Owner) -> Result<()> {
        if *current != self.owner || Instant::now() >= self.until {
            Err(STALE)
        } else {
            Ok(())
        }
    }
    fn table(&self) -> Result<&Table> {
        let Stage::Reading { table, .. } = &self.stage else {
            return Err(STALE);
        };
        Ok(table)
    }
    pub(crate) fn original_info(&self, id: &str, name: &str) -> Result<serde_json::Value> {
        let t = self.table()?;
        Ok(
            serde_json::json!({"id":id,"name":name,"rows":t.count(),"headers":t.headers,"suggested":t.suggested,"tabular":t.tabular,"warnings":t.warnings}),
        )
    }
    pub(crate) fn original_preview(
        &mut self,
        owner: &Owner,
        args: &serde_json::Value,
    ) -> Result<serde_json::Value> {
        self.invalidate();
        self.check(owner)?;
        let Stage::Reading { table, approval } = &mut self.stage else {
            return Err(STALE);
        };
        let format = match args.get("format") {
            None | Some(serde_json::Value::Null) => "",
            Some(s) => s
                .as_str()
                .filter(|s| s.encode_utf16().count() <= 8)
                .ok_or("Champ texte invalide : format")?,
        };
        if !FORMATS.contains(&format) {
            return Err("Format de sortie non pris en charge.");
        }
        let options = "Vérifiez les options de masquage.";
        let columns = args["columns"]
            .as_array()
            .filter(|v| v.len() <= table.headers.len() && args.get("scrub").is_some())
            .ok_or(options)?;
        let columns = columns
            .iter()
            .map(|n| {
                n.as_u64()
                    .and_then(|n| usize::try_from(n).ok())
                    .ok_or("La sélection de colonnes est invalide.")
            })
            .collect::<Result<Vec<_>>>()?;
        let plan = table.plan(format, columns, args["scrub"].as_bool().ok_or(options)?)?;
        let rows = table.preview(&plan)?;
        let token = team::guid()?;
        let result = serde_json::json!({"token":token,"preview":rows});
        *approval = Some((token, plan));
        Ok(result)
    }
    pub(crate) fn original_suggestion(&self) -> Result<serde_json::Value> {
        let table = self.table()?;
        Ok(
            serde_json::json!({"format":if table.tabular{"xlsx"}else{"txt"},"columns":table.suggested,"scrub":true,
            "message":"Détection locale uniquement. La proposition du modèle est absente ou non conforme."}),
        )
    }
    pub fn overview(&self) -> Result<String> {
        let t = self.table()?;
        let labels = t
            .headers
            .iter()
            .enumerate()
            .map(|(i, h)| {
                format!(
                    "{} • {}{}",
                    i + 1,
                    display(h),
                    if t.suggested.contains(&i) {
                        "  [à masquer]"
                    } else {
                        ""
                    }
                )
            })
            .collect::<Vec<_>>()
            .join("\r\n");
        Ok(format!(
            "{} lignes, {} colonnes • fichier en mémoire 20 minutes\r\n{}\r\n\r\n{labels}",
            t.count(),
            t.headers.len(),
            t.warnings.join("\r\n")
        ))
    }
    pub fn outline(&self) -> Result<String> {
        let t = self.table()?;
        let mut cols = Vec::new();
        for (i, h) in t.headers.iter().take(64).enumerate() {
            let v = display(h).chars().take(55).collect::<String>();
            if cols.len() * 64 + v.len() > 3000 {
                break;
            }
            cols.push((i + 1, v));
        }
        Ok(serde_json::json!({"lignes":t.count(),"entêtes":cols}).to_string())
    }
    pub fn suggest(&self, reply: &str) -> Result<(String, bool)> {
        #[derive(serde::Deserialize)]
        #[serde(deny_unknown_fields)]
        struct Answer {
            columns: Vec<usize>,
            format: String,
        }
        let t = self.table()?;
        let mut mask = t.suggested.clone();
        let mut format = if t.tabular { "xlsx" } else { "txt" }.to_owned();
        let mut model = false;
        if reply.len() <= 4096
            && let Ok(p) = serde_json::from_str::<Answer>(reply)
            && FORMATS.contains(&p.format.as_str())
            && p.columns.len() <= 256
            && p.columns.iter().all(|i| *i > 0 && *i <= t.headers.len())
        {
            format = p.format;
            mask.extend(p.columns.into_iter().map(|i| i - 1));
            mask.sort_unstable();
            mask.dedup();
            model = true;
        }
        let cols = mask
            .iter()
            .map(|i| (i + 1).to_string())
            .collect::<Vec<_>>()
            .join(",");
        Ok((format!("{format};{cols};oui"), model))
    }
    pub fn invalidate(&mut self) {
        if let Stage::Reading { approval, .. } = &mut self.stage {
            *approval = None;
        }
    }
    pub fn preview(&mut self, current: &Owner, raw: &str) -> Result<(String, String)> {
        self.invalidate();
        self.check(current)?;
        let Stage::Reading { table, approval } = &mut self.stage else {
            return Err(STALE);
        };
        if raw.len() > 2000 {
            return Err(OPTIONS);
        }
        let parts: Vec<_> = raw.split(';').map(str::trim).collect();
        let [fmt, cols, scrub] = parts.as_slice() else {
            return Err(OPTIONS);
        };
        let clean = match *scrub {
            "oui" => true,
            "non" => false,
            _ => return Err(OPTIONS),
        };
        let columns = if cols.is_empty() {
            vec![]
        } else {
            cols.split(',')
                .map(|s| {
                    s.trim()
                        .parse::<usize>()
                        .ok()
                        .and_then(|i| i.checked_sub(1))
                        .ok_or(OPTIONS)
                })
                .collect::<Result<Vec<_>>>()?
        };
        let plan = table.plan(fmt, columns, clean)?;
        let rows = table
            .preview(&plan)?
            .iter()
            .map(|row| {
                row.iter()
                    .map(|s| format!("« {} »", display(s)))
                    .collect::<Vec<_>>()
                    .join(" | ")
            })
            .collect::<Vec<_>>()
            .join("\r\n");
        let code = team::guid()?;
        let report = format!(
            "Aperçu limité à 5 lignes, 20 colonnes et 200 caractères par case.\r\nFormat {fmt} • colonnes vidées [{}] • nettoyage {scrub}\r\n{}\r\n\r\n{rows}\r\n\r\nPour enregistrer cette copie, choisissez « Enregistrer l’aperçu » puis confirmez.",
            if cols.is_empty() { "aucune" } else { cols },
            table.warnings.join("\r\n")
        );
        *approval = Some((code.clone(), plan));
        Ok((code, report))
    }
    pub fn format(&self, token: &str) -> Result<&str> {
        match &self.stage {
            Stage::Reading {
                approval: Some((id, plan)),
                ..
            } if id == token => Ok(&plan.format),
            _ => Err(STALE),
        }
    }
    pub fn save(
        &mut self,
        path: &Path,
        token: &str,
        confirm: bool,
        current: impl Fn() -> Result<Owner>,
    ) -> Result<()> {
        if !confirm {
            return Err("Confirmez l’aperçu pour enregistrer une copie.");
        }
        self.check(&current()?)?;
        let format = self.format(token)?;
        if !path
            .extension()
            .is_some_and(|s| s.eq_ignore_ascii_case(format))
        {
            return Err(match format {
                "csv" => "Choisissez un nouveau nom terminé par .csv.",
                "tsv" => "Choisissez un nouveau nom terminé par .tsv.",
                "xlsx" => "Choisissez un nouveau nom terminé par .xlsx.",
                "txt" => "Choisissez un nouveau nom terminé par .txt.",
                "md" => "Choisissez un nouveau nom terminé par .md.",
                "docx" => "Choisissez un nouveau nom terminé par .docx.",
                _ => OPTIONS,
            });
        }
        guides::validate(path).map_err(|_| PATH)?;
        if path.try_exists().map_err(|_| PATH)? {
            return Err("Ce nom existe déjà. Choisissez un autre nom pour créer la copie.");
        }
        let Stage::Reading {
            table,
            approval: Some((_, plan)),
        } = &self.stage
        else {
            return Err(STALE);
        };
        let data = Zeroizing::new(table.export(plan)?);
        self.check(&current()?)?;
        let parent = path.parent().ok_or(PATH)?.to_owned();
        team::write_checked(path, &data, false, || {
            self.check(&current()?)?;
            guides::validate(path).map_err(|_| PATH)
        })?;
        self.stage = Stage::Saved(parent);
        self.until = Instant::now() + TTL;
        Ok(())
    }
    pub fn folder(&self, current: &Owner) -> Result<&Path> {
        self.check(current)?;
        let Stage::Saved(path) = &self.stage else {
            return Err(STALE);
        };
        guides::validate(&path.join("copy.txt")).map_err(|_| PATH)?;
        Ok(path)
    }
}
