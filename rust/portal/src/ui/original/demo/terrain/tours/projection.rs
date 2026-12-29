use super::*;
type Scope = (String, bool);
#[derive(Default)]
pub(super) struct Order {
    pub(super) current: Option<(u64, Scope, Vec<usize>, String)>,
    saved: BTreeMap<Scope, Vec<usize>>,
}
pub(super) fn lookup(d: &Demo, a: &Value) -> Local<Value> {
    let kind = field(a, "kind", 30)?;
    let parent = field(a, "parent", 50)?;
    let query = field(a, "search", 120)?.to_uppercase();
    let mut choices = vec![];
    let mut add = |id: String, label: String, detail: String| {
        if label.to_uppercase().contains(&query) || detail.to_uppercase().contains(&query) {
            choices.push(json!({"value":id,"label":label,"detail":detail}));
        }
    };
    match kind {
        "city" | "site" | "place" => {
            for l in sites() {
                if kind == "city" {
                    add(l.city_id(), l.city(), String::new())
                }
                if kind == "site" && (parent.is_empty() || parent == l.city_id()) {
                    add(l.site_id(), l.name(), l.city())
                }
                if kind == "place" {
                    add(format!("city:{}", l.city_id()), l.city(), "Ville".into());
                    add(place_key(l), l.name(), l.city());
                }
            }
        }
        "technician" => {
            for (key, label) in technicians(&d.table) {
                let count = d.table.rows().iter().filter(|r| r[7] == label).count();
                add(key, label, format!("{count} lignes"))
            }
        }
        "header" => {
            for h in &d.table.headers {
                add(h.clone(), h.clone(), "Colonne du relevé".into())
            }
        }
        _ => return Err("Liste de choix inconnue."),
    }
    choices.sort_by_key(|v| v["label"].to_string().to_uppercase());
    page(a, choices)
}
pub(super) fn point(a: &Value) -> Local<Value> {
    let key = field(a, "place", 50)?;
    for l in sites() {
        for loc in [
            l,
            Location {
                city_only: true,
                ..l
            },
        ] {
            if key == place_key(loc) {
                return Ok(
                    json!({"label":loc.label(),"latitude":loc.point().lat,"longitude":loc.point().lon}),
                );
            }
        }
    }
    Ok(json!(Point::default()))
}
#[derive(Default)]
struct Group {
    total: usize,
    active: usize,
    high: usize,
    overdue: usize,
    due: Option<NaiveDateTime>,
    priority: String,
}
impl Demo {
    pub(super) fn project(&mut self, op: &str, a: &Value, rev: u64) -> Local<Value> {
        let prior = self
            .terrain
            .tours
            .projection
            .current
            .as_ref()
            .filter(|c| c.0 == rev);
        if op == "terrain.tours.projectionSave" {
            let (_, scope, order, _) = prior.ok_or(STALE)?.clone();
            let cities = order.len();
            self.terrain.tours.projection.saved.insert(scope, order);
            return Ok(json!({"saved":true,"cities":cities}));
        }
        let moving = op == "terrain.tours.projectionMove";
        let scope = if moving {
            prior.ok_or(STALE)?.1.clone()
        } else {
            (
                field(a, "technician", 400)?.trim().to_uppercase(),
                flag(a, "allStatuses", false)?,
            )
        };
        let term = field(a, "search", 120)?.trim().to_uppercase();
        let city = field(a, "cityId", 40)?;
        let selected_only = flag(a, "selectedOnly", false)?;
        let mut tickets = vec![];
        let mut groups = BTreeMap::<usize, Group>::new();
        let mut excluded = 0;
        for (i, r) in self.table.rows().iter().enumerate() {
            if !scope.0.is_empty() && r[7].to_uppercase() != scope.0 {
                continue;
            }
            let [active, high, late, ..] = classify(r, self.opened)?;
            if !active && !scope.1 {
                excluded += 1;
                continue;
            }
            let l = self.terrain.at(r)?.0;
            if op == "terrain.tours.basket" {
                let selected = self.terrain.tours.basket.contains(&i);
                if (city.is_empty() || city == l.city_id())
                    && (!selected_only || selected)
                    && (r[0].to_uppercase().contains(&term) || r[1].to_uppercase().contains(&term))
                {
                    tickets.push(json!({"row":i,"id":r[0],"title":r[1],"status":r[2],"priority":r[5],"due":r[21],"city":l.city(),"site":l.name(),"selected":selected}));
                }
                continue;
            }
            let g = groups.entry(l.index).or_default();
            g.total += 1;
            g.active += usize::from(active);
            g.high += usize::from(high);
            g.overdue += usize::from(late);
            if active && let Ok(t) = time(&r[21]) {
                g.due = Some(g.due.map_or(t, |dt| dt.min(t)))
            }
            if high {
                g.priority.clone_from(&r[5])
            }
        }
        if op == "terrain.tours.basket" {
            let mut v = page(a, tickets)?;
            v["revision"] = json!(rev);
            v["selected"] = json!(self.terrain.tours.basket.len());
            v["message"] = json!("");
            return Ok(v);
        }
        let mut order = groups.keys().copied().collect::<Vec<_>>();
        let mode = if moving {
            "current"
        } else {
            field(a, "order", 20)?
        };
        let title = match mode {
            "saved" | "" => {
                if let Some(saved) = self.terrain.tours.projection.saved.get(&scope) {
                    order.sort_by_key(|k| saved.iter().position(|v| v == k).unwrap_or(usize::MAX));
                    "Ordre mémorisé"
                } else {
                    "Ordre alphabétique"
                }
            }
            "alphabetical" => "Ordre alphabétique",
            "priority" => {
                order.sort_by_key(|i| std::cmp::Reverse((groups[i].high, groups[i].overdue)));
                "Priorités"
            }
            "due" => {
                order.sort_by_key(|i| groups[i].due.unwrap_or(NaiveDateTime::MAX));
                "Échéances"
            }
            "proximity" => {
                let first = field(a, "firstCity", 40)?;
                if !first.is_empty() {
                    let i = order
                        .iter()
                        .position(|&i| Location::site(i).city_id() == first)
                        .ok_or(STALE)?;
                    order.swap(0, i);
                }
                for i in 1..order.len() {
                    let km = |j: usize| {
                        distance(&[
                            Location::site(order[i - 1]).point(),
                            Location::site(order[j]).point(),
                        ])
                    };
                    let nearest = (i..order.len())
                        .min_by(|&a, &b| km(a).total_cmp(&km(b)))
                        .ok_or(BAD)?;
                    order.swap(i, nearest);
                }
                "Proximité"
            }
            "current" => {
                let (_, _, prev, title) = prior.filter(|c| c.1 == scope).ok_or(STALE)?;
                if prev.len() != order.len() || prev.iter().any(|k| !groups.contains_key(k)) {
                    return Err(STALE);
                }
                order.clone_from(prev);
                if moving {
                    let i = order
                        .iter()
                        .position(|&i| Location::site(i).city_id() == city)
                        .ok_or(STALE)?;
                    let j = bounds(i, order.len(), a)?;
                    order.swap(i, j);
                    "Ordre manuel"
                } else {
                    title.as_str()
                }
            }
            _ => return Err(BAD),
        }
        .to_owned();
        let points = order
            .iter()
            .map(|&i| Location::site(i).point())
            .collect::<Vec<_>>();
        let rows=order.iter().enumerate().map(|(n,&i)|{
 let l=Location::site(i);let g=&groups[&i];let due=g.due.map(|t|t.format("%Y-%m-%dT%H:%M:%S").to_string());
 json!({"number":n+1,"cityId":l.city_id(),"cityName":l.city(),"postalCode":"","count":g.total,"activeCount":g.active,"highPriorityCount":g.high,"overdueCount":g.overdue,"unknownStatusCount":0,"prioritySample":g.priority,"dueSample":due,"firstActiveDue":due,"latitude":l.point().lat,"longitude":l.point().lon})
 }).collect();
        let mut v = page(a, rows)?;
        let fields = json!({"revision":rev,"scopeLabel":if scope.0.is_empty(){"Tous les techniciens".to_owned()}else{person(self,&scope.0)},"statusLabel":if scope.1{"Tous les statuts"}else{"Tickets actifs"},"orderLabel":title,"available":true,"message":"Distances indicatives à vol d’oiseau.","tickets":groups.values().map(|g|g.total).sum::<usize>(),"unlocated":0,"ambiguous":0,"unknownStatus":0,"completedExcluded":excluded,"sourceComplete":true,"grain":"ticket","straightLineDistanceKm":(points.len()>1).then(||distance(&points)),"canUseProximity":points.len()>1});
        v.as_object_mut()
            .ok_or(BAD)?
            .extend(fields.as_object().ok_or(BAD)?.clone());
        self.terrain.tours.projection.current = Some((rev, scope, order, title));
        Ok(v)
    }
}
