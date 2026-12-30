//! The WebView holds a review token, never a path or a replacement catalog.
use super::*;
use serde_json::{Value, json};

pub(crate) fn export(store: &Store, role: Role, folder: &Path) -> Result<Value> {
    require(role, true)?;
    let catalog = &store.atlas().catalog;
    let path = export_local(folder, catalog)?;
    let (sha, bytes) = load(&path)?;
    if bytes != catalog.patch_export()? {
        return Err(MISMATCH);
    }
    Ok(json!({"cancelled":false,"folder":path,"rows":catalog.0.len(),"sha256":sha}))
}

pub(crate) struct Review {
    draft: Draft,
    patch: Patch,
    token: String,
    context: (i64, u64),
}

fn displayed(row: &Row, index: usize) -> String {
    if [4, 12, 18].contains(&index)
        && FIELDS[kind(&row[0]).expect("validated catalog")].contains(&index)
    {
        json!(terms(&row[index]).collect::<Vec<_>>()).to_string()
    } else {
        row[index].clone()
    }
}
impl Review {
    pub(crate) fn open(store: &Store, role: Role, context: (i64, u64)) -> Result<Self> {
        require(role, true)?;
        let folder = store.distribution(role)?;
        if folder.as_os_str().is_empty() {
            return Err("Choisissez puis enregistrez le dossier de diffusion.");
        }
        let draft = Draft::open(store);
        let patch = Patch::compare(&folder, &draft.book)?;
        patch.book.project(&draft.base)?;
        Ok(Self {
            draft,
            patch,
            token: team::guid()?,
            context,
        })
    }
    pub(crate) fn validate(
        &self,
        store: &Store,
        role: Role,
        context: (i64, u64),
        args: &Value,
    ) -> Result<()> {
        require(role, true)?;
        if context != self.context || args["token"] != self.token {
            return Err(STALE);
        }
        self.draft.check(store)?;
        self.patch.valid(&store.distribution(role)?)
    }
    fn totals(&self) -> Value {
        let count = |label: &str| self.patch.changes.iter().filter(|c| c[0] == label).count();
        json!({"added":count("Ajout"),"modified":count("Modification"),"unchanged":count("Identique"),"sha256":self.patch.hash})
    }
    pub(crate) fn page(&self, args: &Value) -> Result<Value> {
        let offset = args["offset"].as_i64().unwrap_or(0).clamp(0, 1_000_000) as usize;
        let limit = args["limit"].as_i64().unwrap_or(50).clamp(1, 200) as usize;
        let before = self.draft.book.rows();
        let after = self.patch.book.rows();
        let mut items = Vec::new();
        for [action, category, id, name] in self.patch.changes.iter().skip(offset).take(limit) {
            let ident = format!("{}:{id}", PREFIX[kind(category)?]);
            let current = after.get(&ident).ok_or(BAD)?;
            let previous = before.get(&ident);
            let mut fields = Vec::new();
            for (index, label) in HEADERS.iter().enumerate() {
                let old = previous.map(|r| displayed(r, index)).unwrap_or_default();
                let new = displayed(current, index);
                if old != new {
                    fields.push(json!({"name":label,"before":old,"after":new}));
                }
            }
            items.push(json!({"kind":action,"type":category,"id":id,"name":name,
                "detail":format!("{} champ(s) modifié(s)",fields.len()),"fields":fields}));
        }
        let mut result = self.totals();
        result["token"] = json!(self.token);
        result["total"] = json!(self.patch.changes.len());
        result["offset"] = json!(offset);
        result["limit"] = json!(limit);
        result["items"] = Value::Array(items);
        Ok(result)
    }
    pub(crate) fn apply(
        self,
        store: &mut Store,
        role: Role,
        context: (i64, u64),
        args: &Value,
        check: impl Fn() -> Result<()>,
    ) -> Result<Value> {
        if args["confirmed"] != true {
            return Err("Confirmez les valeurs du comparatif avant d’appliquer le patch.");
        }
        check()?;
        self.validate(store, role, context, args)?;
        let mut result = self.totals();
        let (hash, _) = load(&self.patch.folder)?;
        if hash != self.patch.hash {
            return Err(MISMATCH);
        }
        self.patch.valid(&self.patch.folder)?;
        check()?;
        result["backupPath"] = json!("");
        if self.patch.changes.iter().any(|c| c[0] != "Identique") {
            let next = self.patch.book.project(&self.draft.base)?;
            let backup = store.verified_backup_path(role)?;
            check()?;
            *store.edit() = next;
            if let Err(e) = store.save(role, true) {
                *store.edit() = self.draft.base;
                return Err(e);
            }
            result["backupPath"] = json!(backup);
        }
        Ok(result)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    const ADMIN: Role = Role::Admin;
    const CTX: (i64, u64) = (13, 9);
    fn fixture() -> (PathBuf, Store, Value) {
        let data = super::super::tests::fixture();
        let root = super::super::tests::directory();
        fs::write(root.join(FILE), super::super::tests::body(&data)).unwrap();
        fs::write(root.join(SUM), data["manifest"].as_str().unwrap()).unwrap();
        let store = Store::open(&root, "fixture", ADMIN).unwrap();
        store.set_distribution(ADMIN, &root).unwrap();
        (root, store, data)
    }
    fn args(r: &Review) -> Value {
        json!({"token":r.token,"confirmed":true})
    }

    #[test]
    fn site_patch_preview_page_apply_enforces_guid_token_and_revision() {
        let (root, mut store, data) = fixture();
        for role in [Role::Tech, Role::User] {
            assert!(Review::open(&store, role, CTX).is_err());
            assert!(export(&store, role, &root).is_err());
        }
        let r = Review::open(&store, ADMIN, CTX).unwrap();
        let page = r.page(&json!({"limit":1,"offset":1})).unwrap();
        assert_eq!(page["items"].as_array().unwrap().len(), 1);
        assert_eq!(page["added"], 3);
        assert_eq!(page["modified"], 0);
        assert_eq!(page["unchanged"], 0);
        assert_eq!(page["total"], 3);
        assert_eq!(page["sha256"], data["Sha256"]);
        assert_eq!(page["items"][0]["name"], "@Atelier");
        assert!(
            page["items"][0]["fields"]
                .as_array()
                .unwrap()
                .iter()
                .any(|v| v["name"] == "Contact" && v["before"] == "" && v["after"] == "=FICTIF")
        );
        let a = args(&r);
        assert!(r.validate(&store, ADMIN, (13, 10), &a).is_err());
        assert!(r.validate(&store, ADMIN, (14, 9), &a).is_err());
        assert!(r.validate(&store, Role::Tech, CTX, &a).is_err());
        assert!(
            r.validate(&store, ADMIN, CTX, &json!({"token":"wrong"}))
                .is_err()
        );
        assert!(r.apply(&mut store, ADMIN, CTX, &page, || Ok(())).is_err());
        assert_eq!(store.revision(), 0);
        assert!(store.backups(ADMIN).unwrap().is_empty());
        let next = Review::open(&store, ADMIN, CTX).unwrap();
        let a2 = args(&next);
        assert!(next.validate(&store, ADMIN, CTX, &a).is_err());
        let saved = next.apply(&mut store, ADMIN, CTX, &a2, || Ok(())).unwrap();
        assert!(Path::new(saved["backupPath"].as_str().unwrap()).is_file());
        assert_eq!(saved["added"], 3);
        drop(store);
        let mut store = Store::open(&root, "fixture", ADMIN).unwrap();
        let report = export(&store, ADMIN, &root).unwrap();
        assert_eq!(report["rows"], 3);
        let path = Path::new(report["folder"].as_str().unwrap());
        assert_ne!(path, root);
        let (sum, bytes) = load(path).unwrap();
        assert_eq!(report["sha256"], sum);
        assert_eq!(
            json!(Catalog::default().patch_read(&bytes).unwrap().0.0),
            data["rows"]
        );
        let same = Review::open(&store, ADMIN, CTX).unwrap();
        let yep = args(&same);
        let same = same.apply(&mut store, ADMIN, CTX, &yep, || Ok(())).unwrap();
        assert_eq!(same["unchanged"], 3);
        assert_eq!(same["backupPath"], "");
        assert_eq!(store.revision(), 1);
        assert_eq!(store.backups(ADMIN).unwrap().len(), 1);
        drop(store);
        fs::remove_dir_all(root).unwrap();
    }
    #[test]
    fn modified_csv_expired_preview_and_changed_workspace_cannot_commit() {
        let (root, mut store, _) = fixture();
        let open = |store: &Store| Review::open(store, ADMIN, CTX).unwrap();
        let mut r = open(&store);
        r.patch.created -= Duration::from_secs(1801);
        assert!(r.validate(&store, ADMIN, CTX, &args(&r)).is_err());
        let r = open(&store);
        let a = args(&r);
        store.save(ADMIN, true).unwrap();
        assert!(r.apply(&mut store, ADMIN, CTX, &a, || Ok(())).is_err());
        let r = open(&store);
        let a = args(&r);
        fs::write(
            root.join(FILE),
            b"Type;Id;Nom;Parent;Alias\r\nVille;not-a-guid;Nantes;;[]\r\n",
        )
        .unwrap();
        assert!(r.apply(&mut store, ADMIN, CTX, &a, || Ok(())).is_err());
        assert!(Review::open(&store, ADMIN, CTX).is_err());
        assert_eq!(store.revision(), 1);
        assert!(store.backups(ADMIN).unwrap().is_empty());
        assert!(!store.atlas().has_catalog());
        drop(store);
        fs::remove_dir_all(root).unwrap();
    }
}
