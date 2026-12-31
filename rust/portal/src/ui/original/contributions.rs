//! Team view for the original UI. Site and display name come from native
//! settings. No connection, publication or download is initiated here.
use super::*;
use crate::{
    library::{Library, sharing::Settings},
    site::Site,
    workspace::Store,
};

impl Host {
    pub(super) fn contribution_request(
        &self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User {
            return Err(records_cache::personal::DENIED);
        }
        if self.check || self.demo.is_some() || self.records_cache.testing() {
            return Err(PROFILE);
        }
        let epoch = policy::generation();
        let base = work::local(false)?;
        let root = archives::site(&self.settings.value)?;
        let home = Site::parse(&root).ok_or(PROFILE)?;
        let prefs = Settings::load(&base, &root, role)?;
        let db = Store::open(&base, home.home(), role)?;
        let author = prefs.calendar_author(&db)?;
        let guard = || {
            if policy::blocked()
                || policy::profile() != self.profile
                || policy::generation() != epoch
            {
                return Err(PROFILE);
            }
            let current = Settings::load(&base, &root, role)?;
            if current.calendar_author(&db)? != author {
                return Err(PROFILE);
            }
            Ok(())
        };
        guard()?;
        if op == "workspace.export" {
            if args.as_object().is_none_or(|o| !o.is_empty()) {
                return Err(PROFILE);
            }
            let path = match files::dialog(
                win,
                Some("jsonl"),
                "GLPI-Pilot-equipe.jsonl",
                "Contributions JSONL\0*.jsonl\0",
            ) {
                Ok(p) => p,
                Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                Err(e) => return Err(e),
            };
            let file = path.to_str().ok_or(team::IO)?;
            let target = metrics::file_path(file, "jsonl")?;
            if !web.confirming(id,||win.confirm(&format!("Créer un nouveau fichier en clair avec les contributions d’équipe de {root} ?\n{file}"))){
                return Ok(json!({"cancelled":true}))
            }
            guard()?;
            team::write_checked(target, &db.contribution_export(role)?, false, guard)?;
            return Ok(json!({"cancelled":false,"path":file}));
        }
        // Shared changes are queued under the existing sync policy. This
        // confirmation is separate from changing a private local draft.
        if db.calendar_cache().1 != "local" && matches!(op, "workspace.save" | "workspace.remove") {
            let action = if op == "workspace.save" {
                "Enregistrer"
            } else {
                "Retirer"
            };
            let target = if db.calendar_cache().1 == "folder" {
                "dossier d’équipe"
            } else {
                "serveur PostgreSQL"
            };
            let label = if op == "workspace.save" {
                args["item"]["title"].as_str()
            } else {
                args["id"].as_str()
            }
            .unwrap_or_default()
            .chars()
            .filter(|c| {
                !c.is_control() && !matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}')
            })
            .take(120)
            .collect::<String>();
            let prompt = format!(
                "{action} « {label} » pour l’équipe de {root} ?\nLa prochaine synchronisation pourra transmettre le contenu intégral au {target}, même s’il est marqué comme brouillon."
            );
            if !web.confirming(id, || win.confirm(&prompt)) {
                return Err("Choix annulé.");
            }
        }
        db.contribution(
            role,
            author,
            op,
            args,
            |key| {
                let Some(library) = Library::existing_local(&base, &root, role)? else {
                    return Ok(false);
                };
                library.contains_team_ticket(key)
            },
            guard,
        )
    }
}
