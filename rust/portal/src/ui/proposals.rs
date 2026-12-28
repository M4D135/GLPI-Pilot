//! A pending definition lives in the current window only, protected with DPAPI.
use super::*;
use crate::{team, workspace::Store};
use std::time::{Duration, Instant};
const GONE: &str = "Proposition absente ou expirée. Rechargez la liste.";
struct Suggestion {
    id: String,
    site: String,
    role: Role,
    expires: Instant,
    data: Vec<u8>,
}
#[derive(Default)]
pub(super) struct Proposals(Vec<Suggestion>);
impl Proposals {
    fn ours(&mut self, site: &str, role: Role) -> team::Result<()> {
        crate::workspace::require(role, false)?;
        self.0
            .retain(|p| p.expires > Instant::now() && p.role == role && p.site == site);
        Ok(())
    }
    fn add(&mut self, site: &str, role: Role, input: &str) -> team::Result<String> {
        self.ours(site, role)?;
        if input.chars().any(|c| c.is_control()) || input.encode_utf16().count() > 200 {
            return Err("Utilisez une seule ligne courte.");
        }
        let mut words = crate::vocabulary::Vocabulary::new(site);
        words.edit(input, false)?;
        if self.0.len() >= 20 {
            return Err("Vingt propositions en attente. Acceptez ou écartez une proposition.");
        }
        let id = team::guid()?;
        let data = desk::protect(input.as_bytes(), true)?;
        self.0.push(Suggestion {
            id: id.clone(),
            role,
            site: site.into(),
            expires: Instant::now() + Duration::from_secs(43200),
            data,
        });
        Ok(id)
    }
    fn get(&self, id: &str) -> team::Result<String> {
        let item = self
            .0
            .iter()
            .find(|p| p.id == id && p.expires > Instant::now())
            .ok_or(GONE)?;
        String::from_utf8(desk::protect(&item.data, false)?).map_err(|_| GONE)
    }
    fn dismiss(&mut self, id: &str) -> bool {
        let n = self.0.len();
        self.0.retain(|item| item.id != id);
        self.0.len() != n
    }
    fn list(&self) -> team::Result<String> {
        let mut result = format!(
            "{} propositions dans cette fenêtre. Aucune définition apprise automatiquement.",
            self.0.len()
        );
        for p in &self.0 {
            result.push_str(&format!("\r\n{} • {}", p.id, self.get(&p.id)?))
        }
        Ok(result)
    }
}
pub const ACTIONS: &[&str] = &[
    "Propositions • préparer une définition",
    "Propositions • afficher",
    "Propositions • accepter…",
    "Propositions • écarter",
];
impl App {
    pub(super) fn proposals(
        &mut self,
        cmd: usize,
        op: usize,
        role: Role,
        line: &str,
    ) -> team::Result<()> {
        let win = &self.win;
        let site = self.site().ok_or("Choisissez une installation.")?;
        let home = site.home();
        if policy::blocked() || self.check && home != fixture::HOME {
            return Err(GONE);
        }
        self.suggestions.ours(home, role)?;
        if cmd != PRIMARY {
            win.set(PRIMARY, if op == 33 { "Retenir…" } else { "Appliquer" });
            win.set(ENTRY, "");
            win.set(OUTPUT,match op{
                31=>"Mot ; sens. La proposition reste dans cette fenêtre pendant 12 h au plus. Aucune définition enregistrée sans confirmation.",
                32=>"Afficher les propositions de cette session pour ce site.",
                _=>"Saisissez l’identifiant affiché dans les propositions. Écarter une proposition ne touche pas aux définitions retenues."
            });
            return Ok(());
        }
        let id = line.trim();
        let message = match op {
            31 => {
                self.suggestions.add(home, role, id)?;
                "Proposition préparée. Aucun apprentissage."
            }
            32 => "Propositions de la session.",
            33 => {
                let text = self.suggestions.get(id)?;
                let store = Store::open(&work::local(self.check)?, home, role)?;
                let mut words = store.vocabulary(role)?;
                let preview = words.edit(&text, false)?;
                if self.check || !win.confirm(&format!("{home}\n{preview}")) {
                    return Err("Proposition conservée. Aucun apprentissage.");
                }
                if policy::blocked()
                    || policy::profile().active() != role
                    || self.site().is_none_or(|s| s.home() != home)
                    || win.selected(PANEL) != ASSIST
                    || win.selected(OPTION) != op
                    || win.get(ENTRY) != line
                    || self.suggestions.get(id)? != text
                {
                    return Err(GONE);
                }
                store.keep_vocabulary(role, &words)?;
                self.suggestions.dismiss(id);
                "Définition retenue sur le poste."
            }
            34 if self.suggestions.dismiss(id) => {
                "Proposition écartée. Mémoire enregistrée inchangée."
            }
            _ => return Err(GONE),
        };
        win.set(ENTRY, "");
        win.set(OUTPUT, &self.suggestions.list()?);
        win.status(message);
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn dismissal_expiry_and_profile_isolation() {
        let mut pending = Proposals::default();
        assert!(
            pending
                .add("a", Role::User, "RPV;réseau privé virtuel")
                .is_err()
        );
        let id = pending
            .add("a", Role::Tech, "RPV;réseau privé virtuel")
            .unwrap();
        assert!(pending.get(&id).unwrap().starts_with("RPV;"));
        assert!(!pending.dismiss("other"));
        assert!(pending.dismiss(&id) && !pending.dismiss(&id));
        pending
            .add("a", Role::Tech, "RPV;réseau privé virtuel")
            .unwrap();
        pending.0[0].expires = Instant::now();
        pending.ours("a", Role::Tech).unwrap();
        assert!(pending.0.is_empty());
        pending
            .add("a", Role::Tech, "RPV;réseau privé virtuel")
            .unwrap();
        pending.ours("b", Role::Tech).unwrap();
        assert!(pending.0.is_empty());
    }
}
