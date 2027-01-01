//! PostgreSQL v1 central store, sharing the reference transaction lock.
//! Server errors stay here. No server message or SQL parameter reaches the UI.
pub(crate) mod provision;
use crate::{
    document::{self, BAD, Doc, Merge, hash},
    team::{self, Result},
    workspace,
};
use glpi_pilot::permissions::Role;
use postgres::{Client, Config, Transaction, config::SslMode};
use serde::{Deserialize, Serialize};
use std::time::Duration;
use zeroize::Zeroizing;
pub(crate) const DB: &str = "PostgreSQL indisponible, accès refusé ou schéma incompatible. La file locale reste récupérable.";
const ID: &str = "Identité centrale ou révision inattendue. Aucune bascule automatique.";
const LOCK: &str = "SET LOCAL search_path=pg_catalog,public; SET LOCAL lock_timeout='8s'; SET LOCAL statement_timeout='30s'; SELECT pg_advisory_xact_lock(7273459411307858)";
const SCHEMA: &str = include_str!("library.sql");

#[derive(Serialize, Deserialize, Clone, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
pub struct Endpoint {
    host: String,
    port: u16,
    database: String,
    user: String,
}
impl Endpoint {
    pub fn parse(line: &str) -> Result<Self> {
        const MSG: &str =
            "Indiquez hôte ; port ; base ; utilisateur. Le mot de passe sera demandé par Windows.";
        let parts: Vec<_> = line.split(';').map(str::trim).collect();
        let [host, port, db, user] = parts[..] else {
            return Err(MSG);
        };
        let port = port.parse::<u16>().map_err(|_| MSG)?;
        if port == 0
            || [host, db, user].iter().any(|s| {
                s.is_empty()
                    || s.len() > 253
                    || !s
                        .bytes()
                        .all(|c| c.is_ascii_alphanumeric() || b"._-@".contains(&c))
            })
            || host.contains('@')
            || host.starts_with('.')
            || host.contains("..")
        {
            return Err(MSG);
        }
        Ok(Self {
            host: host.to_ascii_lowercase(),
            port,
            database: db.into(),
            user: user.into(),
        })
    }
    pub fn label(&self) -> String {
        format!(
            "{} • {} • {} • {}",
            self.host, self.port, self.database, self.user
        )
    }
    fn config(&self, password: &str) -> Config {
        let mut c = Config::new();
        c.host(&self.host)
            .port(self.port)
            .dbname(&self.database)
            .user(&self.user)
            .password(password)
            .application_name("GLPI-Pilot Rust")
            .connect_timeout(Duration::from_secs(8))
            .tcp_user_timeout(Duration::from_secs(30));
        c
    }
    pub fn connect(&self, password: Zeroizing<String>) -> Result<Client> {
        let tls = native_tls::TlsConnector::new().map_err(|_| DB)?;
        self.config(&password)
            .ssl_mode(SslMode::Require)
            .connect(postgres_native_tls::MakeTlsConnector::new(tls))
            .map_err(|_| DB)
    }
    pub fn prompt(&self, hwnd: windows_sys::Win32::Foundation::HWND) -> Result<Zeroizing<String>> {
        use crate::ui::wide;
        use windows_sys::Win32::Security::Credentials::*;
        let title = wide("GLPI Pilot • Connexion PostgreSQL");
        let caption = wide(&format!(
            "Serveur et compte vérifiés par vos soins\n{}\nIdentifiants temporaires.",
            self.label()
        ));
        let name = wide(&format!("PostgreSQL/{}:{}", self.host, self.port));
        let info = CREDUI_INFOW {
            cbSize: std::mem::size_of::<CREDUI_INFOW>() as u32,
            hwndParent: hwnd,
            pszMessageText: caption.as_ptr(),
            pszCaptionText: title.as_ptr(),
            hbmBanner: std::ptr::null_mut(),
        };
        let mut user = wide(&self.user);
        user.resize(514, 0);
        let mut password = Zeroizing::new([0u16; 257]);
        let mut save = 0;
        let code = unsafe {
            CredUIPromptForCredentialsW(
                &info,
                name.as_ptr(),
                std::ptr::null(),
                0,
                user.as_mut_ptr(),
                user.len() as u32,
                password.as_mut_ptr(),
                password.len() as u32,
                &mut save,
                CREDUI_FLAGS_ALWAYS_SHOW_UI
                    | CREDUI_FLAGS_GENERIC_CREDENTIALS
                    | CREDUI_FLAGS_DO_NOT_PERSIST,
            )
        };
        if code != 0
            || user.split(|c| *c == 0).next()
                != Some(self.user.encode_utf16().collect::<Vec<_>>().as_slice())
        {
            return Err("Connexion annulée ou utilisateur modifié.");
        }
        let value = password.split(|c| *c == 0).next().ok_or(DB)?;
        if value.is_empty() {
            return Err(DB);
        }
        Ok(Zeroizing::new(String::from_utf16(value).map_err(|_| DB)?))
    }
}
pub struct Head {
    pub identity: String,
    pub revision: i64,
}
fn head(tx: &mut Transaction) -> Result<Head> {
    let row=tx.query_one("SELECT version,replace(identity::text,'-',''),last_revision FROM public.glpi_pilot_library_schema WHERE singleton=1",&[]).map_err(|_|DB)?;
    let version: i32 = row.try_get(0).map_err(|_| DB)?;
    let identity: String = row.try_get(1).map_err(|_| DB)?;
    let revision: i64 = row.try_get(2).map_err(|_| DB)?;
    if version != 1 || !team::identifier(&identity) || revision < 0 {
        return Err(ID);
    }
    Ok(Head { identity, revision })
}
pub fn inspect(client: &mut Client, create: bool, role: impl Fn() -> Role) -> Result<Head> {
    workspace::require(role(), create)?;
    let mut tx = client.transaction().map_err(|_| DB)?;
    tx.batch_execute(LOCK).map_err(|_| DB)?;
    if create {
        workspace::require(role(), true)?;
        tx.batch_execute("SET LOCAL search_path=public,pg_catalog")
            .map_err(|_| DB)?;
        tx.batch_execute(SCHEMA).map_err(|_| DB)?;
        tx.execute("INSERT INTO public.glpi_pilot_library_schema(singleton,version,identity) VALUES(1,1,$1::text::uuid) ON CONFLICT(singleton) DO NOTHING",&[&team::guid()?]).map_err(|_|DB)?;
    }
    let info = head(&mut tx)?;
    tx.batch_execute("SELECT ticket_key,content_hash,document_json FROM public.glpi_pilot_library_tickets LIMIT 0; SELECT revision,incoming_json FROM public.glpi_pilot_library_changes LIMIT 0; SELECT mutation_id,receipt_json FROM public.glpi_pilot_library_receipts LIMIT 0").map_err(|_|DB)?;
    workspace::require(role(), create)?;
    tx.commit().map_err(|_| DB)?;
    Ok(info)
}
#[derive(Serialize, Deserialize, Clone)]
pub struct Proposal {
    pub id: String,
    pub raw: String,
}
#[derive(Serialize, Deserialize)]
pub struct Receipt {
    pub revision: i64,
    pub outcome: String,
    pub conflict: bool,
    pub document: Doc,
}
pub fn publish(
    client: &mut Client,
    identity: &str,
    site: &str,
    proposal: &Proposal,
    role: impl Fn() -> Role,
) -> Result<Receipt> {
    workspace::require(role(), false)?;
    let incoming = Doc::parse(&proposal.raw, site)?;
    let id = &proposal.id;
    if !team::identifier(id) {
        return Err(BAD);
    }
    let request = hash(&proposal.raw).to_ascii_uppercase();
    let key = &incoming.key;
    let mut tx = client.transaction().map_err(|_| DB)?;
    tx.batch_execute(LOCK).map_err(|_| DB)?;
    let info = head(&mut tx)?;
    if info.identity != identity {
        return Err(ID);
    }
    if let Some(row)=tx.query_opt("SELECT ticket_key,request_hash,receipt_json FROM public.glpi_pilot_library_receipts WHERE mutation_id=$1::text::uuid",&[id]).map_err(|_|DB)?{
    if row.try_get::<_,&str>(0).map_err(|_|DB)?!=key||row.try_get::<_,&str>(1).map_err(|_|DB)?!=request{return Err("Identifiant de publication réutilisé avec un contenu différent.")}
    let receipt:Receipt=serde_json::from_str(row.try_get(2).map_err(|_|DB)?).map_err(|_|BAD)?;
    receipt.document.validate(site)?;
    if receipt.document.key!=*key||receipt.document.central_revision!=receipt.revision||receipt.revision>info.revision{return Err(BAD)}
    workspace::require(role(),false)?;
    return Ok(receipt)
 }
    let old=tx.query_opt("SELECT document_json,content_hash,revision FROM public.glpi_pilot_library_tickets WHERE ticket_key=$1 FOR UPDATE",&[key]).map_err(|_|DB)?.map(|row|{
    let d=Doc::parse(row.try_get(0).map_err(|_|DB)?,site)?;
    if &d.key!=key||d.content_hash!=row.try_get::<_,&str>(1).map_err(|_|DB)?||d.central_revision!=row.try_get::<_,i64>(2).map_err(|_|DB)?||d.central_revision>info.revision{return Err(BAD)}Ok(d)
 }).transpose()?;
    let Merge(mut saved, outcome, competing) = document::merge(old.clone(), &incoming)?;
    let changed = old.as_ref().is_none_or(|x| x.changed(&saved));
    let mut conflict = false;
    if competing && let Some(a) = old.as_ref() {
        let cid = hash(format!(
            "{key}\n{outcome}\n{}\n{}",
            a.content_hash, incoming.content_hash
        ));
        conflict=tx.execute("INSERT INTO public.glpi_pilot_library_conflicts(conflict_id,ticket_key,reason,current_json,incoming_json) VALUES($1,$2,$3,$4,$5) ON CONFLICT(conflict_id) DO NOTHING",&[&cid,key,&outcome,&a.encode()?,&proposal.raw]).map_err(|_|DB)?>0;
    }
    if changed || conflict {
        if changed && let Some(a) = old.as_ref() {
            tx.execute("INSERT INTO public.glpi_pilot_library_history(ticket_key,revision,document_json,reason) VALUES($1,$2,$3,$4) ON CONFLICT DO NOTHING",&[key,&a.central_revision,&a.encode()?,&outcome]).map_err(|_|DB)?;
        }
        let rev:i64=tx.query_one("UPDATE public.glpi_pilot_library_schema SET last_revision=last_revision+1 WHERE singleton=1 RETURNING last_revision",&[]).map_err(|_|DB)?.try_get(0).map_err(|_|DB)?;
        saved.central_revision = rev;
        saved.local_revision = 0;
        saved.pending = false;
        saved.validate(site)?;
        let raw = saved.encode()?;
        tx.execute("INSERT INTO public.glpi_pilot_library_tickets(ticket_key,document_json,content_hash,revision) VALUES($1,$2,$3,$4) ON CONFLICT(ticket_key) DO UPDATE SET document_json=excluded.document_json,content_hash=excluded.content_hash,revision=excluded.revision",&[key,&raw,&saved.content_hash,&rev]).map_err(|_|DB)?;
        let other = conflict.then_some(&proposal.raw);
        tx.execute("INSERT INTO public.glpi_pilot_library_changes(revision,ticket_key,document_json,incoming_json,reason) VALUES($1,$2,$3,$4,$5)",&[&rev,key,&raw,&other,&outcome]).map_err(|_|DB)?;
    }
    let receipt = Receipt {
        revision: saved.central_revision,
        outcome: outcome.into(),
        conflict,
        document: saved,
    };
    let data = serde_json::to_string(&receipt).map_err(|_| BAD)?;
    tx.execute("INSERT INTO public.glpi_pilot_library_receipts(mutation_id,ticket_key,request_hash,receipt_json) VALUES($1::text::uuid,$2,$3,$4)",&[id,key,&request,&data]).map_err(|_|DB)?;
    workspace::require(role(), false)?;
    tx.commit().map_err(|_| DB)?;
    Ok(receipt)
}
pub struct Change {
    pub document: Doc,
    pub incoming: Option<Doc>,
    pub reason: String,
}
// A read-only portal keeps a consistent snapshot while transferring one pair
// of documents at a time. Never materialize one hundred large tickets in RAM.
pub fn read_page(
    client: &mut Client,
    identity: &str,
    site: &str,
    first: i64,
    last: i64,
    mut apply: impl FnMut(i64, Change) -> Result<()>,
) -> Result<()> {
    if first <= 0 || last < first || last - first >= 100 {
        return Err(BAD);
    }
    let mut tx = client
        .build_transaction()
        .read_only(true)
        .isolation_level(postgres::IsolationLevel::RepeatableRead)
        .start()
        .map_err(|_| DB)?;
    tx.batch_execute("SET LOCAL search_path=pg_catalog,public; SET LOCAL statement_timeout='30s'")
        .map_err(|_| DB)?;
    let h = head(&mut tx)?;
    if h.identity != identity || h.revision < last {
        return Err(ID);
    }
    let prefix = format!("{}:ticket:", &hash(site)[..24]);
    let portal=tx.bind("SELECT ticket_key,CASE WHEN starts_with(ticket_key,$3) THEN document_json END,CASE WHEN starts_with(ticket_key,$3) THEN incoming_json END,reason,revision FROM public.glpi_pilot_library_changes WHERE revision BETWEEN $1 AND $2 ORDER BY revision",&[&first,&last,&prefix]).map_err(|_|DB)?;
    for revision in first..=last {
        let row = tx
            .query_portal(&portal, 1)
            .map_err(|_| DB)?
            .pop()
            .ok_or(ID)?;
        if row.try_get::<_, i64>(4).map_err(|_| DB)? != revision {
            return Err(ID);
        }
        let key: &str = row.try_get(0).map_err(|_| DB)?;
        if !key.starts_with(&prefix) {
            continue;
        }
        let document = Doc::parse(row.try_get(1).map_err(|_| BAD)?, site)?;
        let incoming = row
            .try_get::<_, Option<&str>>(2)
            .map_err(|_| DB)?
            .map(|s| Doc::parse(s, site))
            .transpose()?;
        let reason: String = row.try_get(3).map_err(|_| DB)?;
        if document.central_revision != revision
            || document.key != key
            || incoming.as_ref().is_some_and(|x| x.key != key)
            || reason.len() > 1024
        {
            return Err(BAD);
        }
        apply(
            revision,
            Change {
                document,
                incoming,
                reason,
            },
        )?;
    }
    tx.commit().map_err(|_| DB)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{library::Library, read::View};
    use glpi_pilot::ticket::treatment::Section;
    use std::{fs, process::Command};
    const SITE: &str = "https://fixture.example/glpi";
    fn capture(id: u64, content: &str) -> Doc {
        Doc::capture(
            SITE,
            id,
            &View {
                evidence: Default::default(),
                title: format!("Ticket numéro {id}"),
                rows: vec![],
                table: None,
                links: vec![],
                sections: vec![Section {
                    name: "Équipe".into(),
                    kind: "text".into(),
                    headers: vec!["Description".into()],
                    rows: vec![vec![content.into()]],
                }],
            },
        )
        .unwrap()
    }
    // Called only after postgres_roundtrip has checked the loopback cluster,
    // its canonical scratch directory and exact isolation marker.
    fn queue_incoming(cache: &mut team::Cache, id: &str) {
        let group = &cache.clashes.groups[id];
        let current = group.latest(cache).unwrap();
        let items = group
            .members
            .iter()
            .zip(current)
            .map(|(member, old)| {
                let original = serde_json::to_value(&old).unwrap();
                let mut item = serde_json::to_value(&member.incoming).unwrap();
                let revision = old.local_revision() + 1;
                item["revision"] = revision.into();
                item["centralRevision"] = old.central_revision.into();
                item["pending"] = true.into();
                item["conflicts"] = original["conflicts"].clone();
                item["createdAt"] = original["createdAt"].clone();
                item["updatedAt"] = team::stamp().into();
                if item["kind"] == "calendar-intervention" && item["deleted"] == false {
                    item["payload"]["revision"] = revision.into();
                }
                serde_json::from_str::<team::Item>(&item.to_string()).unwrap()
            })
            .collect();
        cache.queue_resolution(id, items).unwrap();
    }
    fn pg_calendar_batch(pg: &mut Client, writer: &mut team::Cache, peer: &mut team::Cache) {
        // Reuse a real, two-member review from the disposable 6.4 fixture as
        // the initial LOCAL queue. Seed ordinary appointments on the server
        // only through Cache::server. No fabricated server receipt or SQL write.
        let source: serde_json::Value =
            serde_json::from_str(include_str!("../../parity/calendarclashes-session.json"))
                .unwrap();
        let mut sample = source["snapshots"][2]["group"].clone();
        sample.as_object_mut().unwrap().remove("latest");
        let initial: team::clashes::Group = serde_json::from_str(&sample.to_string()).unwrap();
        assert_eq!(initial.members.len(), 2);
        let first = initial.members[0].item_id.clone();
        let second = initial.members[1].item_id.clone();
        let tech = || Role::Tech;
        let open = |cache: &team::Cache| {
            cache
                .clashes
                .groups
                .values()
                .filter(|g| !g.resolved)
                .map(|g| g.id.clone())
                .collect::<Vec<_>>()
        };
        assert!(open(writer).is_empty() && open(peer).is_empty());
        assert!(writer.pending.is_empty() && peer.pending.is_empty());
        for member in &initial.members {
            let mut item = member.current.clone();
            assert!(!writer.items.contains_key(&item.id));
            item.central_revision = 0;
            writer
                .stage(team::Change {
                    mutation_id: team::guid().unwrap(),
                    base_revision: 0,
                    item,
                })
                .unwrap();
        }
        writer.server(pg, false, true, tech).unwrap();
        peer.server(pg, false, false, tech).unwrap();
        let initial_id = initial.id.clone();
        assert!(
            peer.clashes
                .groups
                .insert(initial_id.clone(), initial)
                .is_none()
        );
        queue_incoming(peer, &initial_id);
        assert_eq!(peer.pending.len(), 2);
        assert!(peer.items[&second].deleted && !peer.pending[&second].item.deleted);
        // Only the first item changes remotely. The second revival must also
        // be held for review, never published on its own.
        let mut current = serde_json::to_value(&writer.items[&first]).unwrap();
        let title = "Visite concurrente du poste A";
        current["title"] = title.into();
        current["payload"]["title"] = title.into();
        let item: team::Item = serde_json::from_str(&current.to_string()).unwrap();
        writer
            .stage(team::Change {
                mutation_id: team::guid().unwrap(),
                base_revision: item.central_revision,
                item,
            })
            .unwrap();
        writer.server(pg, false, true, tech).unwrap();
        peer.server(pg, false, true, tech).unwrap();
        writer.server(pg, false, false, tech).unwrap();
        let ids = open(peer);
        assert_eq!(ids.len(), 1);
        assert_eq!(ids, open(writer));
        let id = &ids[0];
        assert_ne!(id, &initial_id);
        for side in [&*writer, &*peer] {
            let review = &side.clashes.groups[id];
            assert_eq!(review.members.len(), 2);
            assert_eq!(review.members[0].item_id, first);
            assert_eq!(review.members[1].item_id, second);
            assert_eq!(review.members[0].current.title, title);
            assert!(review.members[1].current.deleted);
            assert!(!review.members[1].incoming.deleted);
            assert_eq!(side.items[&first].title, title);
            assert!(side.items[&second].deleted);
            assert!(side.pending.is_empty());
            assert!(side.conflicts.contains_key(&first) && side.conflicts.contains_key(&second));
        }
        let count = |db: &mut Client| -> i64 {
            db.query_one("SELECT count(*) FROM public.gp_shared_changes", &[])
                .unwrap()
                .get(0)
        };
        let before = count(pg);
        assert!(writer.resolve(&first, true).is_err());
        queue_incoming(writer, id);
        assert_eq!(writer.pending.len(), 2);
        let snapshot = workspace::sealed(writer).unwrap();
        let checks = std::cell::Cell::new(0);
        assert!(
            writer
                .server(pg, false, true, || {
                    checks.set(checks.get() + 1);
                    if checks.get() < 3 {
                        Role::Tech
                    } else {
                        Role::User
                    }
                })
                .is_err()
        );
        assert_eq!(count(pg), before);
        assert_eq!(writer.pending.len(), 2);
        writer.server(pg, false, true, tech).unwrap();
        assert_eq!(count(pg), before + 2);
        // Lose the post-commit state and retry the exact sealed queue.
        *writer = workspace::unseal(&snapshot).unwrap();
        assert_eq!(writer.pending.len(), 2);
        writer.server(pg, false, true, tech).unwrap();
        peer.server(pg, false, false, tech).unwrap();
        assert_eq!(count(pg), before + 2);
        let expected = serde_json::to_string(&[id]).unwrap();
        let row=pg.query_one("SELECT count(DISTINCT batch_id),count(*),count(DISTINCT item_id) FROM public.gp_shared_changes WHERE batch_size=2 AND resolved_groups=$1 AND incoming_json IS NULL",&[&expected]).unwrap();
        assert_eq!(
            (
                row.get::<_, i64>(0),
                row.get::<_, i64>(1),
                row.get::<_, i64>(2)
            ),
            (1, 2, 2)
        );
        for side in [&*writer, &*peer] {
            let group = &side.clashes.groups[id];
            assert!(group.resolved && open(side).is_empty());
            assert!(side.pending.is_empty() && side.conflicts.is_empty());
            for m in &group.members {
                let item = &side.items[&m.item_id];
                assert_eq!(item.title, m.incoming.title);
                assert!(!item.deleted);
                assert!(item.central_revision > m.current.central_revision);
                assert_eq!(
                    item.central_revision,
                    peer.items[&m.item_id].central_revision
                );
            }
        }
        println!(
            "PG calendar batch PASS two peers, whole-group conflict, permission rollback, two acknowledgements and lost-receipt retry"
        );
    }

    #[test]
    fn postgres_roundtrip() {
        assert!(Endpoint::parse("localhost;0;base;user").is_err());
        assert!(Endpoint::parse("localhost;5432;base;user;extra").is_err());
        assert!(Endpoint::parse("localhost;5432;db sslmode=disable;user").is_err());
        let Some(port) = std::env::var("GLPI_TEST_PORT").ok() else {
            return;
        };
        let ep = Endpoint::parse(&format!("127.0.0.1;{port};postgres;pilot")).unwrap();
        let config =
            ep.config(&std::env::var("GLPI_TEST_SECRET").expect("test credentials unavailable"));
        let connect = || config.connect(postgres::NoTls).unwrap();
        let mut pg = connect();
        let actual: String = pg.query_one("SHOW data_directory", &[]).unwrap().get(0);
        let cluster = std::env::var("GLPI_TEST_CLUSTER").expect("no isolated cluster");
        assert_eq!(
            std::path::Path::new(&actual).canonicalize().unwrap(),
            std::path::Path::new(&cluster).canonicalize().unwrap()
        );
        assert!(
            cluster.contains("glpi-pg-") && cluster.contains("scratch") && cluster.contains("pg-")
        );
        let marker: String = pg.query_one("SHOW cluster_name", &[]).unwrap().get(0);
        assert_eq!(marker, "glpi-pilot-isolated-test");
        assert!(
            ep.connect(Zeroizing::new(std::env::var("GLPI_TEST_SECRET").unwrap()))
                .is_err()
        );
        let admin = || Role::Admin;
        let tech = || Role::Tech;
        assert!(inspect(&mut pg, true, tech).is_err());
        let temp = std::env::temp_dir().join(format!("glpi-psql-{}", team::guid().unwrap()));
        let left = temp.join("a");
        let right = temp.join("b");
        let mut a = Library::open(&left, SITE, Role::Admin).unwrap();
        assert!(Library::open(&left, SITE, Role::User).is_err());
        a.bind(&mut pg, ep.clone(), true, admin).unwrap();
        let identity = inspect(&mut pg, false, tech).unwrap().identity;
        assert!(Library::open(&left, SITE, Role::Admin).is_err());
        let bridge = std::env::var_os("GLPI_INTEROP_BRIDGE");
        if let Some(b) = &bridge {
            assert!(
                Command::new("dotnet")
                    .arg(b)
                    .arg("push")
                    .status()
                    .unwrap()
                    .success()
            );
        } else {
            let full = document::sample();
            publish(
                &mut pg,
                &identity,
                SITE,
                &Proposal {
                    id: team::guid().unwrap(),
                    raw: full.encode().unwrap(),
                },
                tech,
            )
            .unwrap();
        }
        a.sync(&mut pg, None, tech).unwrap();
        assert!(a.show("42", false).unwrap().contains("Redémarrer"));
        let doc = capture(75, "Réseau <VPN> + équipe");
        a.stage(&doc, tech).unwrap();
        let p = a.pending("75").unwrap();
        pg.batch_execute("CREATE ROLE gp_readonly NOLOGIN; GRANT USAGE ON SCHEMA public TO gp_readonly; GRANT SELECT ON ALL TABLES IN SCHEMA public TO gp_readonly; SET ROLE gp_readonly").unwrap();
        assert!(publish(&mut pg, &identity, SITE, &p, tech).is_err());
        pg.batch_execute("RESET ROLE").unwrap();
        assert_eq!(inspect(&mut pg, false, tech).unwrap().revision, 1);
        println!(
            "PG rejected plaintext in production connector and denied writes for read-only SQL role"
        );
        if let Some(b) = &bridge {
            let f = temp.join("synthetic.json");
            fs::write(&f, &p.raw).unwrap();
            assert!(
                Command::new("dotnet")
                    .arg(b)
                    .arg("check")
                    .arg(&f)
                    .status()
                    .unwrap()
                    .success()
            )
        }
        let calls = std::cell::Cell::new(0);
        assert!(
            publish(&mut pg, &identity, SITE, &p, || {
                calls.set(calls.get() + 1);
                if calls.get() == 1 {
                    Role::Tech
                } else {
                    Role::User
                }
            })
            .is_err()
        );
        assert_eq!(inspect(&mut pg, false, tech).unwrap().revision, 1);
        assert_eq!(
            publish(&mut pg, &identity, SITE, &p, tech)
                .unwrap()
                .revision,
            2
        );
        drop(a);
        drop(pg);
        // Loss of the return path after COMMIT. Reopen local storage and replay the identical request.
        let mut pg = connect();
        let mut a = Library::open(&left, SITE, Role::Tech).unwrap();
        assert_eq!(a.pending("75").unwrap().id, p.id);
        a.sync(&mut pg, Some("75"), tech).unwrap();
        assert_eq!(inspect(&mut pg, false, tech).unwrap().revision, 2);
        assert!(a.pending("75").is_err());
        let mut other = p.clone();
        other.raw = capture(75, "Changement").encode().unwrap();
        assert!(publish(&mut pg, &identity, SITE, &other, tech).is_err());
        other.id = team::guid().unwrap();
        let mut b = Library::open(&right, SITE, Role::Tech).unwrap();
        b.bind(&mut pg, ep.clone(), false, tech).unwrap();
        b.sync(&mut pg, None, tech).unwrap();
        assert!(b.show("75", false).unwrap().contains("Réseau <VPN>"));
        let mut group = team::Cache::default();
        let mut peer = team::Cache::default();
        assert!(group.server(&mut pg, true, false, tech).is_err());
        group.server(&mut pg, true, false, admin).unwrap();
        group.meeting(16,"Visite réseau\n2027-01-05T09:00;2027-01-05T10:00;Europe/Paris;tech;;;planned;weekly;1;3;2;\nNote publique").unwrap();
        let original = group.pending.values().next().unwrap().clone();
        let stopped = std::cell::Cell::new(0);
        assert!(
            group
                .server(&mut pg, false, true, || {
                    stopped.set(stopped.get() + 1);
                    if stopped.get() < 3 {
                        Role::Tech
                    } else {
                        Role::User
                    }
                })
                .is_err()
        );
        peer.server(&mut pg, false, false, tech).unwrap();
        assert!(peer.items.is_empty());
        assert_eq!(group.pending.len(), 1);
        group.server(&mut pg, false, true, tech).unwrap();
        let key = original.item.id.clone();
        let rev = group.items[&key].central_revision;
        group
            .meeting(
                22,
                &format!("{key};{rev}\n2027-01-12T09:00;2027-01-13T10:00;2027-01-13T11:00"),
            )
            .unwrap();
        let altered = group.pending[&key].clone();
        group.server(&mut pg, false, true, tech).unwrap();
        peer.server(&mut pg, false, false, tech).unwrap();
        assert!(
            peer.items[&key]
                .dates()
                .unwrap()
                .contains("déplacée au 2027-01-13")
        );
        let form = peer.items[&key].meeting_form().unwrap();
        if let Some(ref path) = bridge {
            let file = temp.join("meeting.json");
            fs::write(&file, serde_json::to_vec(&altered).unwrap()).unwrap();
            assert!(
                Command::new("dotnet")
                    .arg(path)
                    .arg("team")
                    .arg(&file)
                    .status()
                    .unwrap()
                    .success()
            );
            group.server(&mut pg, false, false, tech).unwrap();
            assert_eq!(group.items[&key].title, "Retour de C#");
        } else {
            group
                .meeting(17, &form.replace("Visite réseau", "Modification"))
                .unwrap();
            group.server(&mut pg, false, true, tech).unwrap();
        }
        assert!(
            group.items[&key]
                .dates()
                .unwrap()
                .contains("déplacée au 2027-01-13")
        );
        println!("PG recurring calendar exception survived remote edit");
        peer.meeting(18, &form).unwrap();
        peer.server(&mut pg, false, true, tech).unwrap();
        assert!(peer.conflicts.contains_key(&key));
        assert_ne!(peer.items[&key].status, "done");
        assert!(peer.resolve(&key, true).is_err());
        let review = peer
            .clashes
            .groups
            .values()
            .find(|g| !g.resolved && g.members.len() == 1 && g.members[0].item_id == key)
            .unwrap()
            .id
            .clone();
        queue_incoming(&mut peer, &review);
        peer.server(&mut pg, false, true, tech).unwrap();
        group.server(&mut pg, false, false, tech).unwrap();
        assert_eq!(group.items[&key].status, "done");
        println!(
            "PG calendar PASS permission rollback, atomic edit, stale cancellation and explicit resolution"
        );
        if let Some(bridge) = bridge {
            assert!(
                Command::new("dotnet")
                    .arg(bridge)
                    .arg("pull")
                    .status()
                    .unwrap()
                    .success()
            )
        }
        pg_calendar_batch(&mut pg, &mut group, &mut peer);
        let jobs = (0..2)
            .map(|_| {
                let mut client = connect();
                let identity = identity.clone();
                let proposal = other.clone();
                std::thread::spawn(move || {
                    publish(&mut client, &identity, SITE, &proposal, tech).map(|r| r.revision)
                })
            })
            .collect::<Vec<_>>();
        for j in jobs {
            assert_eq!(j.join().unwrap().unwrap(), 3)
        }
        b.sync(&mut pg, None, tech).unwrap();
        let log = b.show("75", true).unwrap();
        assert!(
            log.contains("Changement")
                && log.contains("Version concurrente")
                && log.contains("Réseau")
        );
        assert_eq!(inspect(&mut pg, false, tech).unwrap().revision, 3);
        assert!(publish(&mut pg, &team::guid().unwrap(), SITE, &p, tech).is_err());
        let path = temp.join("page");
        let mut c = Library::open(&path, SITE, Role::Tech).unwrap();
        c.bind(&mut pg, ep.clone(), false, tech).unwrap();
        pg.batch_execute(
            "UPDATE public.glpi_pilot_library_changes SET reason=repeat('x',1025) WHERE revision=3",
        )
        .unwrap();
        assert!(c.sync(&mut pg, None, tech).is_err());
        assert!(c.show("42", false).is_err());
        drop(c);
        pg.batch_execute("UPDATE public.glpi_pilot_library_changes SET reason='incomparable-source-version' WHERE revision=3").unwrap();
        let mut c = Library::open(&path, SITE, Role::Tech).unwrap();
        assert!(c.overview().unwrap().contains("révision 0"));
        c.sync(&mut pg, None, tech).unwrap();
        assert!(
            c.overview()
                .unwrap()
                .contains("2 tickets • 1 conflits archivés • révision 3")
        );
        assert!(c.show("42", false).unwrap().contains("Redémarrer"));
        println!(
            "PG rejected malformed third revision, rolled back whole page and successfully resumed after reopening"
        );
        // A foreign installation contributes to the common cursor, never to the local records.
        pg.batch_execute("INSERT INTO public.glpi_pilot_library_changes(revision,ticket_key,document_json,reason) SELECT n,'000000000000000000000000:ticket:42','{}','inserted' FROM generate_series(4,103) n; UPDATE public.glpi_pilot_library_schema SET last_revision=103").unwrap();
        let next = capture(91, "Deuxième page");
        publish(
            &mut pg,
            &identity,
            SITE,
            &Proposal {
                id: team::guid().unwrap(),
                raw: next.encode().unwrap(),
            },
            tech,
        )
        .unwrap();
        c.sync(&mut pg, None, tech).unwrap();
        assert!(
            c.overview()
                .unwrap()
                .contains("3 tickets • 1 conflits archivés • révision 104")
        );
        assert!(c.show("91", false).unwrap().contains("Deuxième page"));
        println!(
            "PG 104 revisions across installations: version of this site received after entirely foreign page"
        );
        drop(c);
        pg.batch_execute(
            "BEGIN; UPDATE public.glpi_pilot_library_schema SET last_revision=2; COMMIT",
        )
        .unwrap();
        assert!(b.sync(&mut pg, None, tech).is_err());
        assert!(b.show("75", true).unwrap().contains("Changement"));
        provision::check_existing_cluster(&mut pg);
        drop((a, b, pg));
        fs::remove_dir_all(&temp).unwrap();
        println!(
            "PG REAL PASS rollback at role change, reconnect after lost ACK, immutable UUID, two competing clients, historical conflicts and cursor rollback"
        );
    }
}
