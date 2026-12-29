//! Isolated lifecycle of the original exercise. It owns no installer handle,
//! real archive path, persisted trust record or capability to close the client.
use super::*;
const BACKUP: &str = "Sauvegarde virtuelle de la simulation";
const INVALID_PLAN: &str = "Confirmez le pack de simulation préparé et sa version.";
const MISSING: &str = "Choisissez d’abord le pack de démonstration.";
const WRONG: &str = "Les références saisies ne correspondent pas au pack de simulation. Reprenez les références affichées à sa sélection.";
const CONFIRM: &str = "Confirmez la préparation du retour arrière simulé.";

pub(in super::super) struct Exercise {
    actual: String,
    installed: String,
    previous: Option<String>,
    archive: Option<String>,
    policy: Policy,
    plan: Value,
    outcome: Value,
}
impl Default for Exercise {
    fn default() -> Self {
        Self::at(env!("CARGO_PKG_VERSION"))
    }
}
impl Exercise {
    fn at(version: &str) -> Self {
        Self {
            actual: version.into(),
            installed: version.into(),
            previous: None,
            archive: None,
            policy: Policy::default(),
            plan: Value::Null,
            outcome: Value::Null,
        }
    }
    fn version(&self, next: bool) -> Local<String> {
        let items: Vec<_> = self.installed.split('.').collect();
        if items.len() < 3 {
            return Err(INVALID);
        }
        let patch = items[2].parse::<u32>().map_err(|_| INVALID)?;
        let patch = if next {
            patch.checked_add(1).ok_or(INVALID)?
        } else {
            patch.saturating_sub(1)
        };
        Ok(format!("{}.{}.{patch}", items[0], items[1]))
    }
    fn state(&self) -> Value {
        json!({"version":self.installed,"actualVersion":self.actual,"installRoot":"Installation virtuelle · simulation",
            "policy":{"requireSignature":self.policy.require_signature,"trustedPublisherSha256":self.policy.trusted_publisher_sha256},"windows":true,
            "archive":self.archive.as_ref().map(|name|json!({"name":name})),"prepared":self.plan,"outcome":self.outcome,"automatic":false,"simulation":true})
    }
    pub(in super::super) fn run(&mut self, op: &str, args: &Value) -> Local<Value> {
        let sha = "1".repeat(64);
        let commit = "2".repeat(40);
        match op {
            "update.state" => Ok(self.state()),
            "update.policy" => {
                let raw = &args["policy"];
                let policy = Policy {
                    require_signature: raw["requireSignature"].as_bool().ok_or(INVALID)?,
                    trusted_publisher_sha256: raw["trustedPublisherSha256"]
                        .as_str()
                        .ok_or(INVALID)?
                        .into(),
                };
                policy.validate()?;
                self.policy = policy;
                self.plan = Value::Null;
                Ok(self.state())
            }
            "update.selectArchive" => {
                self.plan = Value::Null;
                self.archive = Some(format!(
                    "GLPI-Pilot_{}_PROD_SIMULATION.zip",
                    self.version(true)?
                ));
                Ok(
                    json!({"name":self.archive,"bytes":4096,"sha256":sha,"commit":commit,"simulation":true}),
                )
            }
            "update.prepareLocal" | "update.prepareRollback" => {
                let undo = op == "update.prepareRollback";
                let version = if undo {
                    if args["confirmed"] != true {
                        return Err(CONFIRM);
                    }
                    self.previous.clone().unwrap_or(self.version(false)?)
                } else {
                    if self.archive.is_none() {
                        return Err(MISSING);
                    }
                    if args["sha256"] != sha || args["commit"] != commit {
                        return Err(WRONG);
                    }
                    self.version(true)?
                };
                self.plan = json!({"token":team::guid()?,"version":version,"edition":"PROD","commit":commit,"archiveSha256":sha,
                 "files":0,"isRollback":undo,"simulation":true,"signature":{"status":"simulation","publisher":"Exemple local","certificateSha256":"","description":"Scénario simulé · aucune signature ni archive réelle contrôlée"},"backup":BACKUP});
                Ok(self.plan.clone())
            }
            "update.install" => {
                if self.plan.is_null()
                    || args["confirmed"] != true
                    || args["token"] != self.plan["token"]
                    || args["version"] != self.plan["version"]
                {
                    return Err(INVALID_PLAN);
                }
                let undo = self.plan["isRollback"] == true;
                let version = self.plan["version"]
                    .as_str()
                    .ok_or(INVALID_PLAN)?
                    .to_owned();
                self.previous = Some(std::mem::replace(&mut self.installed, version));
                self.outcome = json!({"at":team::stamp(),"state":if undo{"simulation-rolled-back"}else{"simulation-installed"},"version":self.installed,"detail":if undo{"Retour arrière simulé terminé. L’installation réelle est inchangée."}else{"Mise à jour simulée terminée. Une sauvegarde d’exemple est disponible pour essayer le retour arrière."},"backupPath":BACKUP,"simulation":true});
                self.plan = Value::Null;
                Ok(
                    json!({"closing":false,"version":self.installed,"simulation":true,"state":self.state()}),
                )
            }
            _ => Err("Les partages réels restent inaccessibles depuis la démonstration."),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_simulation_upgrade_rollback_single_use() {
        let r: Value =
            serde_json::from_str(include_str!("../../../../../parity/update-exercise.json"))
                .unwrap();
        let mut app = Exercise::at(r["initial"].as_str().unwrap());
        let none = json!({});
        assert_eq!(
            app.run("update.prepareLocal", &none).unwrap_err(),
            r["missing"]
        );
        let a = app.run("update.selectArchive", &none).unwrap();
        assert_eq!(a, r["archive"]);
        assert_eq!(app.run("update.prepareLocal", &none).unwrap_err(), r["bad"]);
        let mut p = app.run("update.prepareLocal", &a).unwrap();
        assert_eq!(p["signature"], r["signature"]);
        assert_eq!(app.run("update.install", &p).unwrap_err(), r["unapproved"]);
        p["confirmed"] = json!(true);
        let result = app.run("update.install", &p).unwrap();
        assert_eq!(result["state"]["outcome"]["state"], r["installed"]);
        assert_eq!(result["version"], r["next"]);
        assert_eq!(result["closing"], false);
        assert_eq!(app.run("update.install", &p).unwrap_err(), r["replay"]);
        assert_eq!(
            app.run("update.prepareRollback", &none).unwrap_err(),
            r["undo"]
        );
        let mut back = app.run("update.prepareRollback", &p).unwrap();
        back["confirmed"] = json!(true);
        let result = app.run("update.install", &back).unwrap();
        assert_eq!(result["version"], r["previous"]);
        assert_eq!(result["state"]["outcome"]["state"], r["rolled"]);
        let mut stale = app.run("update.prepareLocal", &a).unwrap();
        stale["confirmed"] = json!(true);
        app.run(
            "update.policy",
            &json!({"policy":{"requireSignature":true,"trustedPublisherSha256":"a".repeat(64)}}),
        )
        .unwrap();
        assert!(app.run("update.install", &stale).is_err());
        assert!(app.run("update.shared.find", &none).is_err());
    }
}
