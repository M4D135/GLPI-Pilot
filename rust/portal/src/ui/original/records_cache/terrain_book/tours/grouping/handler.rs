use super::*;
use crate::workspace;
const ORDERS: &str = "tour-order.v1";
const MAX: usize = 2 * 1024 * 1024;
const INVALID_ORDERS: &str = "Les préférences d’ordre de tournée sont invalides.";
const TOO_LARGE: &str = "Les ordres de tournée dépassent la taille autorisée.";
pub(super) fn read(root: &Path) -> Local<Value> {
    let path = root.join(ORDERS);
    if !path.try_exists().map_err(|_| team::IO)? {
        return validate_preferences(&Value::Null);
    }
    let (tag, data): (String, Value) = workspace::unseal(&team::read(&path, MAX * 2)?)?;
    if tag != ORDERS || data.is_null() {
        return Err(INVALID_ORDERS);
    }
    validate_preferences(&data)
}
impl Projection {
    fn preferences(&self, root: Option<&Path>) -> Local<Value> {
        match root {
            Some(p) => read(p),
            None => validate_preferences(&self.preferences),
        }
    }
    fn persist(
        &mut self,
        root: Option<&Path>,
        rev: u64,
        guard: &impl Fn() -> Local<()>,
    ) -> Local<Value> {
        if let Some(base) = root {
            team::make_local(base)?;
            team::directory(base)?;
            let _lock = team::exclusive(&base.join("tour-order.lock"))?;
            let saved = read(base)?;
            let (response, next) = self.save(rev, &saved)?;
            if serde_json::to_vec(&next).map_err(|_| INVALID_ORDERS)?.len() > MAX {
                return Err(TOO_LARGE);
            }
            let data = workspace::sealed(&(ORDERS, &next))?;
            if data.len() > MAX * 2 {
                return Err(TOO_LARGE);
            }
            let file = base.join(ORDERS);
            team::write_checked(
                &file,
                &data,
                file.try_exists().map_err(|_| team::IO)?,
                || {
                    if saved != read(base)? {
                        return Err(STALE);
                    }
                    guard()
                },
            )?;
            Ok(response)
        } else {
            let (response, next) = self.save(rev, &self.preferences)?;
            guard()?;
            self.preferences = next;
            Ok(response)
        }
    }
}

impl Book {
    pub(in crate::ui::original::records_cache::terrain_book) fn group(
        &mut self,
        ctx: &Context<'_>,
        access: Access<'_>,
        op: &str,
        a: &Value,
        guard: impl Fn() -> Local<()>,
        export: impl FnOnce(List) -> Local<Value>,
    ) -> Local<Value> {
        if ctx.role == Role::User {
            return Err(personal::DENIED);
        }
        guard()?;
        revision(ctx, a)?;
        let decisions = if let Some(root) = access.root {
            overrides::Snapshot::open(root)?.load()?
        } else {
            self.test_decisions.clone().unwrap_or_else(overrides::empty)
        };
        let view = &mut self.tours.grouping;
        let stamp = if let Some(file) = ctx.file {
            let bytes =
                serde_json::to_vec(&(access.source, &decisions, ctx.effective, ctx.historical))
                    .map_err(|_| INVALID)?;
            Some((file.observation_id, crate::hash(bytes)))
        } else {
            None
        };
        if stamp != view.source {
            view.current = None;
            view.source = stamp;
        }
        let rev = ctx.revision;
        if op != "terrain.tours.projection"
            && view.current.as_ref().is_none_or(|p| p.revision != rev)
        {
            return Err("Calculez d’abord le regroupement des villes sur le relevé courant.");
        }
        match op {
            "terrain.tours.projection" => {
                let src = Source::read(ctx, access.source, &decisions)?;
                let prefs = if matches!(text(a, "order", 20)?, "" | "saved") {
                    view.preferences(access.root)?
                } else {
                    Value::Null
                };
                let instant: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now().into();
                let today = crate::schedule::local_time(instant.timestamp())
                    .ok_or(INVALID)?
                    .date();
                guard()?;
                view.create(ctx, &src, a, &prefs, today)
            }
            "terrain.tours.projectionMove" => {
                guard()?;
                view.change(rev, a)
            }
            "terrain.tours.projectionSave" => view.persist(access.root, rev, &guard),
            "terrain.tours.projectionExport" => {
                let file = ctx.file.ok_or(source::MISSING)?;
                let places = projection::enrich(file, ctx.effective, access.source, &decisions)?;
                let table = projection::project(file, ctx.effective, &places.matches)?;
                let output = view.export(rev, &table)?;
                guard()?;
                export(output)
            }
            _ => Err(UNAVAILABLE),
        }
    }
}
