//! A tour yields each stop in itinerary order, then linked tickets once.
//! Nothing is committed while preparing these projections.
use super::*;
const LIMIT: &str = "La tournée et ses fiches de tickets dépassent 200 fiches ou 12 Mio. Utilisez une sélection plus petite ; aucune fiche n’est omise silencieusement.";
const MISSING_STOP: &str = "L’horaire de la visite ne peut pas être confirmé. Vérifiez la tournée avant de préparer le départ.";
const WARNING: &str = "Matériel commun à cette visite non renseigné. À renseigner avant le départ ; les préparations de tickets liées figurent séparément lorsqu’elles existent.";
impl Source {
    fn printable(&self, row: &Sheet) -> Local<Value> {
        let obs = self.observe(row)?;
        Ok(
            json!({"id":row.id,"revision":row.revision,"conflicts":row.conflicts,"document":obs.doc,"verified":obs.verified,"message":obs.message}),
        )
    }
    pub fn for_print(&self, db: &Register, a: &Value) -> Local<(Vec<Value>, Option<Value>)> {
        let id = text(a, "tourId", 100)?;
        if id.is_empty() {
            let ids = list(a, "selections")
                .iter()
                .map(|v| s(v, "id"))
                .collect::<BTreeSet<_>>();
            let plans = db
                .items
                .values()
                .filter(|row| row.kind == PLAN && ids.contains(row.id.as_str()))
                .map(|row| self.printable(row))
                .collect::<Local<Vec<_>>>()?;
            return Ok((plans, None));
        }
        let tour = self
            .tours
            .iter()
            .find(|t| t["id"] == id)
            .ok_or("La tournée sélectionnée n’existe plus.")?;
        let stops = list(tour, "stops");
        if !(1..=200).contains(&stops.len()) {
            return Err(
                "Une impression accepte de 1 à 200 visites ; aucune tournée n’est tronquée silencieusement.",
            );
        }
        let mut keys = BTreeSet::new();
        let mut rows = Vec::new();
        let mut bytes = 0;
        let mut add = |value: Value| -> Local<()> {
            bytes += team::wire(&value["document"], false)?.len();
            if bytes > 12 * 1024 * 1024 || rows.len() >= 200 {
                return Err(LIMIT);
            }
            rows.push(value);
            Ok(())
        };
        for stop in stops {
            let key = format!("tour:{id}:stop:{}", stop.as_str().ok_or(MISSING_STOP)?);
            if !self.visits.contains_key(&key) {
                return Err(MISSING_STOP);
            }
            let mut current = self.document("intervention", &key)?;
            keys.extend(
                list(&current, "tickets")
                    .iter()
                    .map(|v| s(v, "key").to_owned()),
            );
            let sheet = s(&current["plan"], "id").to_owned();
            let row = if let Some(row) = db.items.get(&sheet) {
                if row.conflicts != 0 {
                    return Err(
                        "Une visite possède des versions à examiner ; aucune impression partielle de la tournée n’est produite.",
                    );
                }
                let row = self.printable(row)?;
                if row["verified"] != true {
                    return Err(MISSING_STOP);
                }
                row
            } else {
                current["plan"]["preparationNote"] = json!(WARNING);
                json!({"id":sheet,"revision":0,"conflicts":0,"document":current,"verified":true,"message":""})
            };
            add(row)?;
        }
        for key in keys {
            let sheet = records::plan_id(&json!({"kind":"ticket","key":key,"occurrenceKey":""}))?;
            if let Some(item) = db.items.get(&sheet) {
                if item.conflicts != 0 {
                    return Err(
                        "La préparation d’un ticket de la tournée est en conflit. Comparez ses versions avant l’impression.",
                    );
                }
                let row = self.printable(item)?;
                if row["verified"] != true && !flag(a, "archive", false)? {
                    return Err(
                        "La tournée contient une préparation de ticket dont la source n’est plus vérifiable. Actualisez le relevé ou choisissez explicitement l’impression des archives non vérifiées.",
                    );
                }
                add(row)?;
            }
        }
        let mut routed = a.clone();
        let args = routed.as_object_mut().ok_or(INVALID)?;
        args.remove("tourId");
        args.entry("title")
            .or_insert_with(|| json!("Fiches de tournée"));
        let selected = rows
            .iter()
            .map(|row| json!({"id":row["id"],"expectedRevision":row["revision"]}))
            .collect();
        args.insert("selections".into(), Value::Array(selected));
        Ok((rows, Some(routed)))
    }
}
