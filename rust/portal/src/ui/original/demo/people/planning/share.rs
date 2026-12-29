//! Only canonical application-generated ticket references can enter the local exercise.
use super::*;
const DOC: &str = "Les références ne correspondent pas au relevé de l’exercice.";
const DUP: &str = "Une référence du scénario est dupliquée.";
fn envelope(s: &Scenario) -> Value {
    let refs=s.assignments.iter().map(|p|json!({"id":p.ticket_id,"url":format!("{INSTALLATION}/front/ticket.form.php?id={}",p.ticket_id)})).collect::<Vec<_>>();
    json!({"scenario":s,"references":refs,"schema":"glpi-pilot.business-document","format":1,"installation":INSTALLATION})
}
fn title(s: &Scenario) -> String {
    format!("Répartition · {}", s.name)
}
fn description(s: &Scenario) -> Local<String> {
    Ok(format!(
        "{}\n{} · {} propositions locales.\nAucune affectation n’est envoyée dans GLPI.",
        s.name,
        s.day()?,
        s.assignments.len()
    ))
}
fn assignment(s: &Scenario, k: &str) -> String {
    s.assignments
        .iter()
        .find(|p| p.ticket_key == k)
        .map_or_else(
            || "Aucune proposition".into(),
            |p| {
                let suffix = if p.note.is_empty() {
                    String::new()
                } else {
                    format!("\n{}", p.note)
                };
                format!("{} · {} min{suffix}", p.technician_key, p.estimated_minutes)
            },
        )
}
impl Demo {
    fn check_scenario(&self, s: &Scenario) -> Local<()> {
        s.validate(self)?;
        let table = self.candidates()?;
        if !s.assignments.iter().all(|p| {
            table
                .iter()
                .any(|t| t["key"] == p.ticket_key && t["id"] == p.ticket_id)
        }) {
            return Err(MISSING);
        }
        if team::wire(&envelope(s), false)?.len() > 2 * 1024 * 1024 {
            return Err("Le scénario dépasse 2 Mo.");
        }
        Ok(())
    }
    pub(super) fn publish_plan(&mut self) -> Local<Value> {
        let s = &self.scenario;
        self.check_scenario(s)?;
        let item =
            team::Item::publication("dispatch", &title(s), &description(s)?, "", &envelope(s))?;
        Ok(json!(self.space.save(item, None)?))
    }
    fn incoming(&self, item: &Value) -> Local<Scenario> {
        let doc = &item["payload"];
        let s: Scenario = serde_json::from_value(doc["scenario"].clone()).map_err(|_| DOC)?;
        self.check_scenario(&s)?;
        let mut seen = BTreeSet::new();
        for r in doc["references"].as_array().ok_or(DOC)? {
            if !seen.insert(r["id"].as_str().ok_or(DOC)?) {
                return Err(DUP);
            }
        }
        if item["kind"] != "dispatch"
            || item["ticketKey"] != ""
            || *doc != envelope(&s)
            || item["title"] != title(&s)
            || item["body"] != description(&s)?
        {
            return Err(DOC);
        }
        Ok(s)
    }
    pub(in super::super::super) fn preview_dispatch(
        &self,
        item: &Value,
        token: &str,
    ) -> Local<Value> {
        let s = self.incoming(item)?;
        let current = &self.scenario;
        let mut changes = vec![
            json!({"label":"Scénario","current":current.name,"incoming":s.name}),
            json!({"label":"Date","current":current.day()?.to_string(),"incoming":s.day()?.to_string()}),
            json!({"label":"Propositions","current":current.assignments.len().to_string(),"incoming":s.assignments.len().to_string()}),
        ];
        let mut seen = BTreeSet::new();
        for p in s.assignments.iter().chain(&current.assignments) {
            if seen.insert(&p.ticket_key) && seen.len() <= 80 {
                changes.push(json!({"label":format!("Ticket {}",p.ticket_id),"current":assignment(current,&p.ticket_key),"incoming":assignment(&s,&p.ticket_key)}))
            }
        }
        let warnings = if seen.len() > 80 {
            vec!["Seules les 80 premières propositions sont affichées."]
        } else {
            vec![]
        };
        Ok(
            json!({"kind":"dispatch","token":token,"title":"Reprendre la répartition partagée","destinationLabel":"Remplacer mon scénario local","changes":changes,"warnings":warnings,"canApply":true,"summary":description(&s)?}),
        )
    }
    pub(in super::super::super) fn apply_dispatch(&mut self, item: &Value) -> Local<Value> {
        let s = self.incoming(item)?;
        self.previous_scenario = Some(std::mem::replace(&mut self.scenario, s));
        Ok(
            json!({"route":"planning","message":"Répartition reprise dans l’exercice. Aucune modification dans GLPI.","params":{},"backupName":""}),
        )
    }
}
