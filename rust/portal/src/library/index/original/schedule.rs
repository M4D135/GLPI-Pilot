//! One encrypted schedule per source and Windows role. A scheduled refresh
//! only scans the received records. The GUI's idle loop is the only timer.
use super::*;

const LIMIT: &str = "Le rythme de l’index doit rester entre 5 minutes et 7 jours, avec au moins une seconde entre les lectures GLPI.";
const INIT: &str = "Lancez un premier index avec ses filtres avant de programmer les suivants.";

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(in crate::library::index) struct Schedule {
    pub automatic: bool,
    interval_minutes: u32,
    pub delay_milliseconds: u32,
    pub held: bool,
    pub next_at: Option<String>,
}
pub(in crate::library::index) fn clock() -> chrono::DateTime<chrono::Utc> {
    std::time::SystemTime::now().into()
}
impl Schedule {
    fn validate(&self) -> Result<()> {
        if !(5..=10080).contains(&self.interval_minutes)
            || !(1000..=60000).contains(&self.delay_milliseconds)
        {
            return Err(LIMIT);
        }
        if let Some(at) = &self.next_at
            && (!self.automatic || self.held || chrono::DateTime::parse_from_rfc3339(at).is_err())
        {
            return Err(IO);
        }
        Ok(())
    }
    fn key(prefix: &str) -> String {
        format!("lexical-settings/1/{}", hash(prefix))
    }
    pub(in crate::library::index) fn read(db: &Library, prefix: &str) -> Result<Self> {
        if let Some(old) = get::<Self>(&db.db, &Self::key(prefix))? {
            old.validate()?;
            return Ok(old);
        }
        let delay = db.pacing()?;
        Ok(Self {
            automatic: false,
            held: false,
            next_at: None,
            interval_minutes: 120,
            delay_milliseconds: if delay == 0 { 3000 } else { delay },
        })
    }
    pub(in crate::library::index) fn parse(v: &Value, known: bool) -> Result<Self> {
        if !v.is_object() {
            return Err(LIMIT);
        }
        let number = |k: &str, default: u32| {
            v.get(k).map_or(Ok(default), |x| {
                x.as_u64().and_then(|n| u32::try_from(n).ok()).ok_or(LIMIT)
            })
        };
        let automatic = v
            .get("automatic")
            .map_or(Ok(false), |x| x.as_bool().ok_or(LIMIT))?;
        let mut schedule = Self {
            automatic,
            interval_minutes: number("intervalMinutes", 120)?,
            delay_milliseconds: number("delayMilliseconds", 3000)?,
            held: false,
            next_at: None,
        };
        schedule.validate()?;
        if automatic && !known {
            return Err(INIT);
        }
        schedule.after(true);
        Ok(schedule)
    }
    pub(in crate::library::index) fn due(&self) -> Result<bool> {
        if !self.automatic || self.held {
            return Ok(false);
        }
        let Some(at) = self.next_at.as_ref() else {
            return Ok(false);
        };
        Ok(chrono::DateTime::parse_from_rfc3339(at).map_err(|_| IO)? <= clock())
    }
    pub(in crate::library::index) fn after(&mut self, complete: bool) {
        self.held = false;
        self.next_at = (self.automatic && complete).then(|| {
            (clock() + chrono::TimeDelta::minutes(i64::from(self.interval_minutes))).to_rfc3339()
        });
    }
    pub(in crate::library::index) fn row(&self, prefix: &str) -> Result<(String, Vec<u8>)> {
        self.validate()?;
        let key = Self::key(prefix);
        let raw = encoded(&key, self)?;
        Ok((key, raw))
    }
    pub(in crate::library::index) fn store(
        &self,
        db: &Library,
        prefix: &str,
        active: Role,
        role: &impl Fn() -> Role,
    ) -> Result<()> {
        check(active, role)?;
        db.commit(&[self.row(prefix)?], None, || {
            if role() == active { active } else { Role::User }
        })
    }
}
