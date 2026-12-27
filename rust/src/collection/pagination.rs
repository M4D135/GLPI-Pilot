//! NativeTicketPageLimitPolicy.cs. Evidence must come from an unambiguous,
//! complete native list. Refusals never echo ticket IDs or search values.

use std::collections::HashSet;

#[derive(Clone, Debug, PartialEq, Eq, serde::Deserialize)]
#[serde(deny_unknown_fields)]
pub struct NativeTicketPageLimitEvidence {
    pub scope: String,
    pub count: i32,
    pub start: i32,
    pub limit: i32,
    pub headers: Vec<String>,
    pub ids: Vec<String>,
}

pub fn may_compare(
    ready: bool,
    document_ready: bool,
    pending: bool,
    response_observed: bool,
) -> bool {
    ready && document_ready && !pending && response_observed
}

impl NativeTicketPageLimitEvidence {
    /// Equality includes both header order and row order.
    pub fn same_observation(&self, after: &Self) -> bool {
        self == after
    }

    pub fn scope_refusal(&self, after: &Self) -> Option<&'static str> {
        if self.scope != after.scope {
            return Some(
                "Le filtre ou le périmètre GLPI a changé pendant le réglage de la pagination.",
            );
        }
        if after.start != 0 {
            return Some(
                "La liste GLPI ne commence plus à la première page après le réglage de la pagination.",
            );
        }
        if self.headers != after.headers {
            return Some(
                "Les colonnes de la liste GLPI ont changé pendant le réglage de la pagination.",
            );
        }
        let current: HashSet<_> = after.ids.iter().collect();
        if current.len() != after.ids.len()
            || self.ids.iter().collect::<HashSet<_>>().len() != self.ids.len()
            || self.ids.iter().any(|id| !current.contains(id))
        {
            return Some(
                "Des tickets présents avant le changement de pagination ne figurent plus dans la page reçue.",
            );
        }
        None
    }

    pub fn refusal(&self, after: &Self) -> Option<&'static str> {
        self.scope_refusal(after).or_else(|| (self.count!=after.count).then_some("Le total de tickets annoncé par GLPI a changé pendant le réglage de la pagination."))
    }

    /// The caller supplies a baseline only for an all-status inventory before
    /// its first page. Growth is stricter than a change of page size alone.
    pub fn verified_growth(
        &self,
        after: &Self,
        inventory_total: Option<i32>,
        requested_limit: i32,
    ) -> bool {
        if inventory_total != Some(self.count)
            || after.count <= self.count
            || self.start != 0
            || after.limit != requested_limit
            || after.limit <= self.limit
            || self.ids.is_empty()
            || usize::try_from(self.limit.min(self.count)) != Ok(self.ids.len())
            || usize::try_from(after.limit.min(after.count)) != Ok(after.ids.len())
            || self.scope_refusal(after).is_some()
            || !after.ids.starts_with(&self.ids)
        {
            return false;
        }
        let mut previous = 0;
        for id in &after.ids {
            let Ok(current) = id.trim().parse::<u64>() else {
                return false;
            };
            if current <= previous {
                return false;
            }
            previous = current;
        }
        true
    }
}
