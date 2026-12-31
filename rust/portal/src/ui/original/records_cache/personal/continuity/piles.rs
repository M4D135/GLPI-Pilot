//! Session-only. The native window owns the board. No title, text, URL or
//! owner identifier is retained, no network request or assignment is issued.
use super::*;
use glpi_pilot::copies::lists::mapping::norm;
use std::collections::VecDeque;

const FULL: &str = "Cinq tickets sont déjà épinglés. Libérez une place avant de continuer.";
const CHANGED: &str = "Le tri ou le relevé a changé. Rouvrez les piles.";
const LIMIT: usize = 5;

#[derive(Clone, Copy, PartialEq, Eq)]
enum Pile {
    Take,
    Clarify,
    Pass,
    Watch,
}
impl Pile {
    fn parse(name: &str) -> Local<Option<Self>> {
        Ok(match name {
            "take" => Some(Self::Take),
            "clarify" => Some(Self::Clarify),
            "pass" => Some(Self::Pass),
            "watch" => Some(Self::Watch),
            "" => None,
            _ => return Err(BAD),
        })
    }
    fn name(self) -> &'static str {
        match self {
            Self::Take => "take",
            Self::Clarify => "clarify",
            Self::Pass => "pass",
            Self::Watch => "watch",
        }
    }
}
enum Gesture {
    Moved(u64, Option<Pile>),
    Pinned(u64),
    Released(u64, usize, String),
}
impl Gesture {
    fn number(&self) -> u64 {
        match self {
            Self::Moved(n, _) | Self::Pinned(n) | Self::Released(n, _, _) => *n,
        }
    }
}
#[derive(Default)]
pub(in crate::ui::original::records_cache::personal) struct Desk {
    binding: String,
    observation: Option<u64>,
    version: u64,
    piles: BTreeMap<u64, Pile>,
    focus: Vec<(u64, String)>,
    undo: VecDeque<Gesture>,
    urgent: BTreeSet<u64>,
    incoming: BTreeSet<u64>,
    gone: usize,
}

impl Desk {
    fn assign(&mut self, n: u64, pile: Option<Pile>) {
        if let Some(p) = pile {
            self.piles.insert(n, p);
        } else {
            self.piles.remove(&n);
        }
    }
    fn act(&mut self, n: u64, kind: &str, target: &Value, stamp: &str) -> Local<()> {
        let change = match kind {
            "move" => {
                let pile = Pile::parse(target.as_str().ok_or(BAD)?)?;
                let before = self.piles.get(&n).copied();
                if before == pile {
                    return Ok(());
                }
                self.assign(n, pile);
                Gesture::Moved(n, before)
            }
            "pin" => {
                if self.focus.iter().any(|(id, _)| *id == n) {
                    return Ok(());
                }
                if self.focus.len() >= LIMIT {
                    return Err(FULL);
                }
                self.focus.push((n, stamp.into()));
                Gesture::Pinned(n)
            }
            "release" => {
                let i = self
                    .focus
                    .iter()
                    .position(|(id, _)| *id == n)
                    .ok_or(CHANGED)?;
                Gesture::Released(n, i, self.focus.remove(i).1)
            }
            "undo" => {
                if self.undo.back().is_none_or(|g| g.number() != n) {
                    return Err(CHANGED);
                }
                match self.undo.pop_back().ok_or(CHANGED)? {
                    Gesture::Moved(id, old) => self.assign(id, old),
                    Gesture::Pinned(id) => self.focus.retain(|(n, _)| *n != id),
                    Gesture::Released(id, i, stamp) => self.focus.insert(i, (id, stamp)),
                }
                self.version += 1;
                return Ok(());
            }
            _ => return Err(BAD),
        };
        if self.undo.len() >= 100 {
            self.undo.pop_front();
        }
        self.undo.push_back(change);
        self.version += 1;
        Ok(())
    }

    fn observe(
        &mut self,
        binding: String,
        observation: u64,
        visible: &BTreeSet<u64>,
        urgent: BTreeSet<u64>,
    ) {
        if self.binding != binding {
            *self = Self {
                binding,
                ..Default::default()
            };
        }
        if self.observation == Some(observation) {
            return;
        }
        self.gone = self
            .focus
            .iter()
            .filter(|(n, _)| !visible.contains(n))
            .count();
        self.focus.retain(|(n, _)| visible.contains(n));
        self.piles.retain(|n, _| visible.contains(n));
        self.undo.clear();
        self.incoming = if self.observation.is_some() {
            urgent.difference(&self.urgent).copied().collect()
        } else {
            BTreeSet::new()
        };
        self.observation = Some(observation);
        self.urgent = urgent;
        self.version += 1;
    }

    pub(in crate::ui::original::records_cache::personal) fn request(
        &mut self,
        work: &Work<'_>,
        a: &Value,
        epoch: i64,
    ) -> Local<Value> {
        let file = source(work, a)?;
        if work.identity.trim().is_empty() {
            return Err(WHO);
        }
        let scope = file
            .calendar_scope()
            .filter(|v| !v.trim().is_empty())
            .ok_or(PROFILE)?;
        let owner = crate::hash(
            json!([
                archives::site(work.settings)?,
                scope,
                work.identity,
                epoch,
                work.role,
                work.settings["activeSourceId"]
            ])
            .to_string(),
        );
        let keys = ticket_indices(file, work.settings)?;
        let cols = file.mapping.indices(&file.table.headers);
        let all = file.table.rows();
        let kind = a["verb"].as_str().ok_or(BAD)?;
        let index = |n: u64| keys.get(&n).copied().flatten().ok_or(REMOVED);
        let fingerprint = |i: usize| crate::hash(json!([file.table.headers, all[i]]).to_string());
        let filter = a["filter"].as_str().unwrap_or("all");
        if !matches!(filter, "all" | "incoming" | "urgent") {
            Pile::parse(filter)?;
        }
        let page = a["page"].as_u64().unwrap_or_default();
        if page > 100_000 {
            return Err(BAD);
        }
        if self.observation != Some(file.observation_id) || self.binding != owner {
            if kind != "read" {
                return Err(CHANGED);
            }
            let mut visible = BTreeSet::new();
            let mut urgent = BTreeSet::new();
            for (&n, &i) in &keys {
                let Some(i) = i else { continue };
                visible.insert(n);
                let read = |field: &str| {
                    cols.get(field)
                        .map(|&col| file.mapping.normalize(field, all[i][col].trim()))
                        .unwrap_or("")
                };
                if matches!(crate::signals::status(read("status")), 1..=4)
                    && matches!(
                        norm(read("priority")).as_str(),
                        "5" | "6" | "majeure" | "tres haute" | "major" | "very high"
                    )
                {
                    urgent.insert(n);
                }
            }
            self.observe(owner, file.observation_id, &visible, urgent);
        }
        if kind != "read" {
            if a["version"] != self.version {
                return Err(CHANGED);
            }
            let n = if kind == "undo" {
                self.undo.back().ok_or(CHANGED)?.number()
            } else {
                a["ticket"]
                    .as_str()
                    .and_then(|v| v.parse::<u64>().ok())
                    .ok_or(BAD)?
            };
            let i = index(n)?;
            let row = queue::resolve(file, work.settings, i)?;
            opening::verified(work.settings, &row)?;
            self.act(n, kind, &a["pile"], &fingerprint(i))?;
        }
        let describe = |n: u64, i: usize| {
            let title = cols
                .get("title")
                .map(|&col| all[i][col].chars().take(100).collect::<String>());
            json!({"ticket":n.to_string(),"rowIndex":i,"title":title,"pile":self.piles.get(&n).map(|p|p.name()),
              "urgent":self.urgent.contains(&n),"incoming":self.incoming.contains(&n),"pinned":self.focus.iter().any(|(id,_)|*id==n)})
        };
        let mut focus = Vec::new();
        for (n, stamp) in &self.focus {
            let i = index(*n)?;
            let mut ticket = describe(*n, i);
            ticket["changed"] = json!(*stamp != fingerprint(i));
            focus.push(ticket);
        }
        let mut rows = Vec::new();
        let mut count = 0u64;
        // A ticket's urgency is derived solely from the current status
        // and priority. A stable number, never a title, breaks ties.
        let class = |n: &u64| {
            if self.incoming.contains(n) {
                0
            } else if self.urgent.contains(n) {
                1
            } else {
                2
            }
        };
        let ordered = (0..3).flat_map(|tier| keys.iter().filter(move |(n, _)| class(n) == tier));
        for (&n, &i) in ordered {
            let Some(i) = i else { continue };
            let include = match filter {
                "all" => true,
                "incoming" => self.incoming.contains(&n),
                "urgent" => self.urgent.contains(&n),
                name => self.piles.get(&n).copied() == Pile::parse(name)?,
            };
            if !include {
                continue;
            }
            if count / 20 == page {
                let mut row = describe(n, i);
                row["rank"] = json!(count + 1);
                row["sortClass"] = json!(class(&n));
                rows.push(row)
            }
            count += 1;
        }
        Ok(
            json!({"focus":focus,"gone":self.gone,"rows":rows,"page":page,"count":count,
            "urgent":self.urgent.len(),"incoming":self.incoming.len(),"version":self.version,"undo":!self.undo.is_empty()}),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn piles_twenty_moves_undo_and_focus_preserve_order_on_refresh() {
        let mut d = Desk::default();
        let mut visible = (1..=20).collect::<BTreeSet<_>>();
        d.observe("one".into(), 10, &visible, BTreeSet::from([5]));
        for n in 1..=20 {
            let pile = ["take", "clarify", "pass", "watch"][n as usize % 4];
            d.act(n, "move", &json!(pile), "").unwrap();
        }
        assert_eq!(d.piles.len(), 20);
        for n in 1..=5 {
            d.act(n, "pin", &Value::Null, "before").unwrap();
        }
        assert_eq!(d.act(6, "pin", &Value::Null, ""), Err(FULL));
        d.act(2, "release", &Value::Null, "").unwrap();
        d.act(2, "undo", &Value::Null, "").unwrap();
        assert_eq!(d.focus[1], (2, "before".to_owned()));
        d.act(5, "undo", &Value::Null, "").unwrap();
        assert_eq!(d.focus.len(), 4);
        d.act(1, "move", &json!("watch"), "").unwrap();
        d.act(1, "undo", &Value::Null, "").unwrap();
        assert_eq!(d.piles[&1].name(), "clarify");
        visible.remove(&2);
        d.observe("one".into(), 11, &visible, BTreeSet::from([5, 7]));
        assert_eq!(d.gone, 1);
        assert_eq!(
            d.focus.iter().map(|(n, _)| *n).collect::<Vec<_>>(),
            [1, 3, 4]
        );
        assert!(!d.piles.contains_key(&2));
        assert_eq!(d.incoming, BTreeSet::from([7]));
        assert!(d.undo.is_empty());
        d.observe("two".into(), 11, &visible, BTreeSet::from([5, 7]));
        assert!(d.focus.is_empty() && d.piles.is_empty() && d.incoming.is_empty());
    }
    #[test]
    fn piles_rank_across_pages_keeps_focus_order_and_hides_lost_tickets() {
        let mut settings = crate::ui::original::preferences::defaults();
        let home = "https://centre.example.invalid/glpi/";
        settings["portalUrl"] = json!(home);
        let sample = |updated: bool| {
            let rows = (1..=25)
                .rev()
                .filter(|n| !updated || *n != 2)
                .map(|id| {
                    let title = if updated && id == 3 {
                        "Révisé"
                    } else {
                        "Incident"
                    };
                    let high = matches!(id, 20 | 25) || (updated && id == 22);
                    vec![
                        id.to_string(),
                        title.into(),
                        "Nouveau".into(),
                        if high { "Majeure" } else { "Moyenne" }.into(),
                    ]
                })
                .collect();
            let columns = ["ID", "Titre", "Statut", "Priorité"]
                .into_iter()
                .map(String::from)
                .collect();
            let mut file = LocalFileState::new(
                "source".into(),
                List::from_snapshot(columns, rows).unwrap(),
                false,
            );
            file.browser = Some(home.into());
            file.fingerprint = Some("confirmed".into());
            file
        };
        let mut board = Desk::default();
        let mut run = |file: &LocalFileState, revision: u64, args: Value| {
            let work = Work {
                file: Some(file),
                identity: "Personne fictive",
                role: Role::Tech,
                revision,
                now: "2026-12-30T12:00:00+01:00".parse().unwrap(),
                settings: &settings,
                auto_read: false,
            };
            board.request(&work, &args, 1).unwrap()
        };
        let original = sample(false);
        let mut first = run(&original, 4, json!({"revision":4,"verb":"read"}));
        let tickets = |list: &Value| {
            list.as_array()
                .unwrap()
                .iter()
                .map(|t| t["ticket"].as_str().unwrap().parse::<usize>().unwrap())
                .collect::<Vec<_>>()
        };
        assert_eq!(&tickets(&first["rows"])[..4], &[20, 25, 1, 2]);
        let last = run(&original, 4, json!({"revision":4,"verb":"read","page":1}));
        assert_eq!(tickets(&last["rows"]), [19, 21, 22, 23, 24]);
        assert_eq!(last["rows"][0]["rank"], 21);
        for id in ["3", "2", "1"] {
            first = run(
                &original,
                4,
                json!({"revision":4,"verb":"pin","ticket":id,"version":first["version"]}),
            );
        }
        let changed = sample(true);
        let read = json!({"revision":5,"verb":"read"});
        let second = run(&changed, 5, read.clone());
        assert_eq!(second, run(&changed, 5, read));
        assert_eq!(tickets(&second["focus"]), [3, 1]);
        assert_eq!(second["gone"], 1);
        assert_eq!(second["focus"][0]["changed"], true);
        assert_eq!(second["focus"][1]["changed"], false);
        assert_eq!(&tickets(&second["rows"])[..4], &[22, 20, 25, 1]);
        assert_eq!(second["rows"][0]["sortClass"], 0);
        assert_eq!(second["rows"][1]["sortClass"], 1);
        assert_eq!(second["rows"][3]["sortClass"], 2);
    }
    #[test]
    fn piles_real_request_rejects_stale_roles_and_ambiguous_numbers() {
        let mut settings = crate::ui::original::preferences::defaults();
        let home = "https://centre.example.invalid/glpi/";
        settings["portalUrl"] = json!(home);
        let mut f = LocalFileState::new(
            "source".into(),
            List::from_snapshot(
                ["ID", "Titre", "Statut", "Priorité"]
                    .into_iter()
                    .map(String::from)
                    .collect(),
                ["1", "2", "2"]
                    .into_iter()
                    .map(|n| vec![n.into(), "Test".into(), "Nouveau".into(), "Majeure".into()])
                    .collect(),
            )
            .unwrap(),
            false,
        );
        f.browser = Some(home.into());
        f.fingerprint = Some("confirmed".into());
        let before = f.table.rows().to_owned();
        let mut board = Desk::default();
        let mut run = |role, a: &Value| {
            let work = Work {
                file: Some(&f),
                identity: "Personne fictive",
                role,
                revision: 4,
                now: "2026-12-30T12:00:00+01:00".parse().unwrap(),
                settings: &settings,
                auto_read: false,
            };
            board.request(&work, a, 1)
        };
        let read = json!({"revision":4,"verb":"read"});
        assert!(run(Role::User, &read).is_err());
        let result = run(Role::Tech, &read).unwrap();
        assert_eq!(result["count"], 1);
        assert_eq!(result["urgent"], 1);
        assert_eq!(result["rows"][0]["rank"], 1);
        assert_eq!(result["rows"][0]["sortClass"], 1);
        let mut q = json!({"revision":4,"verb":"pin","version":result["version"],"ticket":"2"});
        assert!(run(Role::Tech, &q).is_err());
        q["ticket"] = json!("1");
        assert_eq!(run(Role::Tech, &q).unwrap()["focus"][0]["ticket"], "1");
        assert_eq!(run(Role::Tech, &q), Err(CHANGED));
        q["revision"] = json!(5);
        assert_eq!(run(Role::Tech, &q), Err(PROFILE));
        assert_eq!(run(Role::Admin, &read).unwrap()["focus"], json!([]));
        assert_eq!(before, f.table.rows());
    }
}
