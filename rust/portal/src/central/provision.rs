//! Explicit PostgreSQL preparation from the original administrator dialog.
//! The credentials and connections belong to this operation, never to the workspace.
use super::*;
use postgres::{GenericClient, error::SqlState};
use serde_json::{Value, json};

const WRONG: &str = "Vérifiez le serveur, le port, la base et les deux comptes distincts.";
const PRIVILEGES: &str = "Compte technique non dédié, sans connexion ou doté de privilèges de gestion. Aucun droit existant n’a été retiré.";
const FAILED: &str = "Préparation PostgreSQL incomplète. Vérifiez le certificat TLS, les droits et la version du schéma. Les objets déjà créés sont conservés.";
const PASSWORD: &str = "Indiquez le mot de passe du nouveau compte technique.";
const TABLES: &[&str] = &[
    "glpi_pilot_library_schema",
    "glpi_pilot_library_tickets",
    "glpi_pilot_library_changes",
    "glpi_pilot_library_receipts",
    "glpi_pilot_library_conflicts",
    "glpi_pilot_library_history",
    "gp_shared_metadata",
    "gp_shared_items",
    "gp_shared_changes",
    "gp_shared_conflicts",
    "gp_shared_receipts",
    "gp_shared_batch_receipts",
];
// Produced by TicketLibraryKnowledge.BuildSchema(true) in the reference program.
const KNOWLEDGE: &str = include_str!("knowledge.sql");
const TEAM: &str = include_str!("../team/team.sql");

pub(crate) struct Request {
    agent: Endpoint,
    maintenance: Endpoint,
    admin: Zeroizing<String>,
    password: Zeroizing<String>,
}

fn name(input: &Value) -> Result<&str> {
    let s = input.as_str().ok_or(WRONG)?.trim();
    if s.is_empty()
        || s.len() > 63
        || !s
            .bytes()
            .all(|c| c.is_ascii_alphanumeric() || b"._-@".contains(&c))
    {
        return Err(WRONG);
    }
    Ok(s)
}
fn secret(v: &Value) -> Result<Zeroizing<String>> {
    let s = if v.is_null() {
        ""
    } else {
        v.as_str().ok_or(WRONG)?
    };
    if s.encode_utf16().count() > 8000 || s.contains('\0') {
        return Err(WRONG);
    }
    Ok(Zeroizing::new(s.to_owned()))
}
fn checked_role(c: &mut impl GenericClient, user: &str) -> Result<bool> {
    let Some(row)=c.query_opt("SELECT rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls OR NOT rolcanlogin OR EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members WHERE member=r.oid) FROM pg_catalog.pg_roles r WHERE rolname=$1::text",&[&user]).map_err(|_|FAILED)? else{return Ok(false)};
    if row.try_get::<_, bool>(0).map_err(|_| FAILED)? {
        return Err(PRIVILEGES);
    }
    Ok(true)
}
fn check_rights(tx: &mut Transaction<'_>, user: &str) -> Result<()> {
    if !checked_role(tx, user)? {
        return Err(PRIVILEGES);
    }
    let blocked:bool=tx.query_one("SELECT has_database_privilege($1::name,current_database(),'CREATE')
        OR has_schema_privilege($1::name,'public','CREATE')
        OR EXISTS(SELECT 1 FROM pg_namespace n JOIN pg_roles r ON r.oid=n.nspowner WHERE r.rolname=$1::name)
        OR EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace JOIN pg_roles r ON r.oid=c.relowner
            WHERE n.nspname='public' AND (r.rolname=$1::name OR (c.relname::text=ANY($2::text[]) AND (c.relkind NOT IN ('r','p') OR
            has_table_privilege($1::name,c.oid,'TRUNCATE,TRIGGER,REFERENCES,SELECT WITH GRANT OPTION,INSERT WITH GRANT OPTION,UPDATE WITH GRANT OPTION,DELETE WITH GRANT OPTION')))))",
        &[&user,&TABLES]).map_err(|_|FAILED)?.try_get(0).map_err(|_|FAILED)?;
    if blocked {
        return Err(PRIVILEGES);
    }
    Ok(())
}
fn schema(tx: &mut Transaction<'_>) -> Result<()> {
    tx.batch_execute("SET LOCAL search_path=public,pg_catalog")
        .map_err(|_| FAILED)?;
    tx.batch_execute(SCHEMA).map_err(|_| FAILED)?;
    tx.execute("INSERT INTO public.glpi_pilot_library_schema(singleton,version,identity) VALUES(1,1,$1::text::uuid) ON CONFLICT(singleton) DO NOTHING",&[&team::guid()?]).map_err(|_|FAILED)?;
    head(tx)?;
    tx.batch_execute(KNOWLEDGE).map_err(|_| FAILED)?;
    tx.query_one("SELECT pg_advisory_xact_lock($1)", &[&0x47504C50544Di64])
        .map_err(|_| FAILED)?;
    let existing: bool = tx
        .query_one(
            "SELECT to_regclass('public.gp_shared_metadata') IS NOT NULL",
            &[],
        )
        .map_err(|_| FAILED)?
        .try_get(0)
        .map_err(|_| FAILED)?;
    if existing {
        let id:String=tx.query_one("SELECT value FROM public.gp_shared_metadata WHERE name='identity' AND (SELECT value FROM public.gp_shared_metadata WHERE name='schema')='1'",&[]).map_err(|_|ID)?.try_get(0).map_err(|_|ID)?;
        if !team::identifier(&id) {
            return Err(ID);
        }
        // Do not replace an existing team's presentation view or its identity.
        tx.batch_execute(TEAM.split_once("CREATE VIEW ").ok_or(ID)?.0)
            .map_err(|_| FAILED)?;
    } else {
        tx.batch_execute(TEAM).map_err(|_| FAILED)?;
        tx.execute("INSERT INTO public.gp_shared_metadata(name,value) VALUES('schema','1'),('identity',$1)",&[&team::guid()?]).map_err(|_|FAILED)?;
    }
    tx.batch_execute("SET LOCAL search_path=pg_catalog,public; SELECT ticket_key,incoming_json FROM public.glpi_pilot_library_changes LIMIT 0; SELECT id,document_json FROM public.gp_shared_items LIMIT 0").map_err(|_|ID)?;
    Ok(())
}

impl Request {
    pub(crate) fn parse(a: &Value) -> Result<Self> {
        let s = &a["settings"];
        if s["syncMode"] != "postgres" {
            return Err(WRONG);
        }
        let account = name(&s["username"])?;
        let user = name(&a["adminUsername"])?;
        let database = name(&s["database"])?;
        let maintenance = match a["maintenanceDatabase"].as_str() {
            None if a["maintenanceDatabase"].is_null() => "postgres",
            Some(v) if v.trim().is_empty() => "postgres",
            _ => name(&a["maintenanceDatabase"])?,
        };
        if user.eq_ignore_ascii_case(account) || account.to_ascii_lowercase().starts_with("pg_") {
            return Err(WRONG);
        }
        let host = s["host"].as_str().ok_or(WRONG)?.trim();
        let port = s["port"].as_u64().ok_or(WRONG)?;
        let agent =
            Endpoint::parse(&format!("{host};{port};{database};{account}")).map_err(|_| WRONG)?;
        let maintenance = Endpoint {
            database: maintenance.into(),
            user: user.into(),
            ..agent.clone()
        };
        let admin = secret(&a["adminPassword"])?;
        if admin.is_empty() {
            return Err("Saisissez le mot de passe administrateur PostgreSQL.");
        }
        Ok(Self {
            agent,
            maintenance,
            admin,
            password: secret(&a["password"])?,
        })
    }
    pub(crate) fn prompt(&self) -> String {
        format!(
            "Préparer PostgreSQL sur {} ?\nBase de maintenance : {}\nCompte administrateur : {}\nCréer la base et le compte technique s’ils sont absents, puis initialiser les tables et leurs droits métier. Les mots de passe ne seront pas enregistrés sur le poste.",
            self.agent.label(),
            self.maintenance.database,
            self.maintenance.user
        )
    }
    pub(crate) fn run(self, check: impl Fn() -> Result<()>) -> Result<Value> {
        check()?;
        let mut c = self
            .maintenance
            .connect(self.admin.clone())
            .map_err(|_| FAILED)?;
        c.batch_execute(
            "SET search_path=pg_catalog; SET lock_timeout='8s'; SET statement_timeout='60s'",
        )
        .map_err(|_| FAILED)?;
        let user = &self.agent.user;
        let db = &self.agent.database;
        let exists = checked_role(&mut c, user)?;
        if !exists && self.password.is_empty() {
            return Err(PASSWORD);
        }
        let present = c
            .query_opt("SELECT 1 FROM pg_database WHERE datname=$1::text", &[db])
            .map_err(|_| FAILED)?
            .is_some();
        let mut created = false;
        if !present {
            check()?;
            match c.batch_execute(&format!(
                "CREATE DATABASE \"{db}\" TEMPLATE template0 ENCODING 'UTF8'"
            )) {
                Ok(()) => created = true,
                Err(e) if e.code() == Some(&SqlState::DUPLICATE_DATABASE) => {}
                Err(_) => return Err(FAILED),
            }
        }
        if !exists {
            check()?;
            // Use the server's own quoting, never interpolate the supplied password.
            let sql:Zeroizing<String>=Zeroizing::new(c.query_one("SELECT format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS PASSWORD %L',$1::text,$2::text)",&[user,&self.password.as_str()]).map_err(|_|FAILED)?.try_get(0).map_err(|_|FAILED)?);
            check()?;
            c.batch_execute(&sql).map_err(|_| FAILED)?;
        }
        drop(c);
        check()?;
        let target = Endpoint {
            database: db.clone(),
            ..self.maintenance
        };
        let mut c = target.connect(self.admin).map_err(|_| FAILED)?;
        let mut tx = c.transaction().map_err(|_| FAILED)?;
        tx.batch_execute(LOCK).map_err(|_| FAILED)?;
        check()?;
        if created {
            tx.batch_execute("REVOKE CREATE ON SCHEMA public FROM PUBLIC")
                .map_err(|_| FAILED)?
        }
        check_rights(&mut tx, user)?;
        schema(&mut tx)?;
        check()?;
        let grants = grants(db, user);
        tx.batch_execute(&grants).map_err(|_| FAILED)?;
        check_rights(&mut tx, user)?;
        check()?;
        tx.commit().map_err(|_| FAILED)?;
        Ok(
            json!({"databaseCreated":created,"accountCreated":!exists,"database":db,"account":user,"message":if created{"Base créée, tables et droits métier préparés."}else{"Base existante conservée, tables et droits métier vérifiés."}}),
        )
    }
}
fn grants(db: &str, user: &str) -> String {
    let mut sql = format!(
        "GRANT CONNECT ON DATABASE \"{db}\" TO \"{user}\"; GRANT USAGE ON SCHEMA public TO \"{user}\";"
    );
    for table in TABLES {
        sql.push_str(&format!(
            "GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public.{table} TO \"{user}\";"
        ));
    }
    for view in KNOWLEDGE.lines().filter_map(|line| {
        line.strip_prefix("CREATE OR REPLACE VIEW ")?
            .strip_suffix(" AS")
    }) {
        sql.push_str(&format!(
            "GRANT SELECT ON TABLE public.{view} TO \"{user}\";"
        ));
    }
    sql.push_str(&format!(
        "GRANT USAGE, SELECT ON SEQUENCE public.gp_shared_changes_sequence_seq TO \"{user}\";"
    ));
    sql
}

// Called only after Check-Postgres.ps1 has verified the loopback cluster and its data directory.
#[cfg(test)]
pub(super) fn check_existing_cluster(client: &mut Client) {
    let mut tx = client.transaction().unwrap();
    tx.batch_execute(LOCK).unwrap();
    let before = head(&mut tx).unwrap();
    let agent = "glpi_setup_fixture";
    tx.batch_execute("CREATE ROLE glpi_setup_fixture LOGIN NOINHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS").unwrap();
    check_rights(&mut tx, agent).unwrap();
    schema(&mut tx).unwrap();
    tx.batch_execute(&grants("postgres", agent)).unwrap();
    check_rights(&mut tx, agent).unwrap();
    schema(&mut tx).unwrap();
    let after = head(&mut tx).unwrap();
    assert_eq!(
        (before.identity, before.revision),
        (after.identity, after.revision)
    );
    tx.batch_execute("GRANT TRUNCATE ON public.gp_shared_items TO glpi_setup_fixture")
        .unwrap();
    assert_eq!(check_rights(&mut tx, agent), Err(PRIVILEGES));
    tx.rollback().unwrap();
    assert_eq!(checked_role(client, agent), Ok(false));
}
#[cfg(test)]
mod tests {
    use super::*;
    fn form() -> Value {
        json!({"settings":{"syncMode":"postgres","host":"db.invalid","port":5432,"database":"tickets","username":"pilot-reader"},
            "adminUsername":"provisioner","adminPassword":"fictif-test-admin","password":"fictif-test-agent","maintenanceDatabase":""})
    }
    #[test]
    fn original_dialog_keeps_the_two_roles_distinct_and_confirmation_redacted() {
        let value = form();
        let request = Request::parse(&value).unwrap();
        assert_eq!(request.maintenance.database, "postgres");
        let text = request.prompt();
        assert!(
            text.contains("db.invalid")
                && text.contains("pilot-reader")
                && text.contains("provisioner")
        );
        assert!(!text.contains("fictif-test"));
        assert_eq!(request.run(|| Err("stop")).unwrap_err(), "stop");
    }
    #[test]
    fn invalid_role_destination_or_identifier_never_reaches_a_connection() {
        for (ptr, v) in [
            ("/settings/syncMode", json!("local")),
            ("/settings/username", json!("PROVISIONER")),
            ("/settings/username", json!("pg_monitor")),
            ("/settings/port", json!(65536)),
            ("/settings/host", json!("bad;host")),
            ("/settings/database", json!("bad\"db")),
            ("/maintenanceDatabase", json!("x".repeat(64))),
            ("/adminUsername", json!("")),
            ("/adminPassword", Value::Null),
        ] {
            let mut a = form();
            *a.pointer_mut(ptr).unwrap() = v;
            assert!(Request::parse(&a).is_err(), "{ptr}")
        }
    }
    #[test]
    fn technical_grants_match_the_reference_table_and_view_sets() {
        let text = grants("tickets", "agents");
        assert_eq!(
            text.matches("GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE")
                .count(),
            12
        );
        assert_eq!(
            text.matches("GRANT SELECT ON TABLE public.glpi_pilot_library_knowledge_v1_")
                .count(),
            12
        );
        for table in TABLES {
            assert!(text.contains(&format!("public.{table} TO \"agents\";")));
            assert!(format!("{SCHEMA}\n{TEAM}").contains(&format!("TABLE IF NOT EXISTS {table}")));
        }
        assert!(
            text.contains("GRANT USAGE, SELECT ON SEQUENCE public.gp_shared_changes_sequence_seq")
        );
        for permission in [
            "TRUNCATE",
            "TRIGGER",
            "REFERENCES",
            "WITH GRANT OPTION",
            "GRANT ALL",
            "GRANT CREATE",
            "REVOKE",
            "OWNER TO",
        ] {
            assert!(!text.contains(permission))
        }
    }
}
