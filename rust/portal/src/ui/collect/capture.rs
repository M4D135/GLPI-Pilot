//! Original grid values are collected only on an explicit full-history request.
//! Run checks identities, details, header order, pagination and GLPI scope.
//! Keep every other displayed column under the same two-pass guarantee.
use super::{INTERRUPT, Run, Step};
use glpi_pilot::copies::lists::List;
type Result<T> = std::result::Result<T, &'static str>;
const DRIFT: &str =
    "Les cellules du tableau GLPI ont changé pendant la collecte. Relancez l’actualisation.";
const LIMIT: &str =
    "Le tableau GLPI dépasse la capacité de la grille. Réduisez les colonnes affichées.";
#[derive(Default)]
pub(super) struct Capture {
    rows: Vec<Vec<String>>,
    bytes: usize,
    verifying: bool,
    cursor: usize,
    checked: bool,
    total: Option<usize>,
}
impl Capture {
    pub(super) fn page(
        &mut self,
        start: usize,
        rows: Vec<Vec<String>>,
        total: Option<usize>,
        more: bool,
    ) -> Result<()> {
        if self.checked || rows.is_empty() || self.cursor != start {
            return Err(DRIFT);
        }
        if !self.verifying && start == 0 {
            self.total = total;
        }
        if self.total != total {
            return Err(DRIFT);
        }
        let end = start.checked_add(rows.len()).ok_or(LIMIT)?;
        if self.verifying {
            if self.rows.get(start..end) != Some(rows.as_slice()) || more != (end < self.rows.len())
            {
                return Err(DRIFT);
            }
            self.checked = !more;
        } else {
            if end.saturating_mul(rows[0].len()) > 1_000_000 {
                return Err(LIMIT);
            }
            let bytes = rows
                .iter()
                .flatten()
                .try_fold(self.bytes, |size, c| size.checked_add(c.len()))
                .ok_or(LIMIT)?;
            if bytes > 64 * 1024 * 1024 {
                return Err(LIMIT);
            }
            self.bytes = bytes;
            self.rows.extend(rows);
            self.verifying = !more;
        }
        self.cursor = if more { end } else { 0 };
        Ok(())
    }
    // Only the library collector consumes a single pass. It never publishes it
    // as a complete grid. A second independent pass verifies every saved body.
    pub(super) fn index(self, run: &Run) -> Result<List> {
        if !matches!(run.step(), Step::Ticket(_))
            || !self.verifying
            || self.checked
            || self.total != Some(self.rows.len())
            || self.cursor != 0
        {
            return Err(INTERRUPT);
        }
        List::from_snapshot(run.schema(), self.rows).map_err(|_| LIMIT)
    }
    pub(super) fn finish(self, run: &Run) -> Result<List> {
        if run.step() != Step::Done
            || !self.checked
            || self.rows.len() != run.entries().len()
            || self.total != Some(self.rows.len())
        {
            return Err(INTERRUPT);
        }
        List::from_snapshot(run.schema(), self.rows).map_err(|_| LIMIT)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn row(id: &str, custom: &str) -> Vec<Vec<String>> {
        vec![vec![id.into(), "PC".into(), custom.into()]]
    }
    #[test]
    fn retain_all_columns_only_after_two_complete_passes() {
        let mut run = Run::default();
        let mut c = Capture::default();
        let headers = ["ID", "Titre", "Champ métier"].map(String::from);
        let rows = [row("5", "Urgent"), row("9", "Attente")].concat();
        run.page(&headers, &rows, Some(2), false).unwrap();
        c.page(0, rows.clone(), Some(2), false).unwrap();
        run.detail(5, &[], false).unwrap();
        run.detail(9, &[], false).unwrap();
        for (i, r) in rows.iter().enumerate() {
            run.page(&headers, std::slice::from_ref(r), Some(2), i == 0)
                .unwrap();
            c.page(i, vec![r.clone()], Some(2), i == 0).unwrap();
        }
        let table = c.finish(&run).unwrap();
        assert_eq!(table.headers, headers);
        assert_eq!(table.rows(), rows);
    }
    #[test]
    fn unverified_or_drifting_columns_never_reach_the_grid() {
        let start = || {
            let mut c = Capture::default();
            c.page(0, row("5", "Avant"), None, false).unwrap();
            c
        };
        assert!(start().finish(&Run::default()).is_err());
        assert_eq!(start().page(0, row("5", "Après"), None, false), Err(DRIFT));
        assert_eq!(start().page(1, row("5", "Avant"), None, false), Err(DRIFT));
        assert_eq!(
            start().page(0, row("5", "Avant"), Some(1), false),
            Err(DRIFT)
        );
        assert_eq!(start().page(0, row("5", "Avant"), None, true), Err(DRIFT));
        let mut c = start();
        c.page(0, row("5", "Avant"), None, false).unwrap();
        assert_eq!(c.page(0, row("5", "Avant"), None, false), Err(DRIFT));
        assert!(c.finish(&Run::default()).is_err());
    }
}
